using Microsoft.Extensions.Options;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using SendToServer.Options;

namespace SendToServer.Ssh;

/// <summary>
/// SFTP implementation of <see cref="IRemoteFileService"/>. One connection is
/// kept alive and shared, serialized with a semaphore because SftpClient is not
/// thread safe.
/// </summary>
public sealed class SftpRemoteFileService : IRemoteFileService, IAsyncDisposable
{
    private readonly SshOptions _options;
    private readonly ILogger<SftpRemoteFileService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SftpClient? _client;
    private bool _disposed;

    public SftpRemoteFileService(IOptions<SshOptions> options, ILogger<SftpRemoteFileService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string absolutePath, CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured) throw new SshNotConfiguredException();

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var client = await EnsureConnectedAsync(cancellationToken);
            return await Task.Run(() =>
            {
                var entries = new List<RemoteEntry>();
                foreach (var file in client.ListDirectory(absolutePath))
                {
                    if (file.Name is "." or "..") continue;
                    entries.Add(new RemoteEntry(
                        file.Name,
                        RemotePath.Combine(absolutePath, file.Name),
                        file.IsDirectory,
                        file.IsSymbolicLink,
                        file.Length,
                        new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc)),
                        FormatPermissions(file)));
                }
                return (IReadOnlyList<RemoteEntry>)entries;
            }, cancellationToken);
        }
        catch (SshNotConfiguredException) { throw; }
        catch (SftpPathNotFoundException ex)
        {
            throw new RemoteFileException($"원격 경로를 찾을 수 없습니다: {RemotePath.SanitizeForLog(absolutePath)}", ex);
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new RemoteFileException($"원격 경로에 접근 권한이 없습니다: {RemotePath.SanitizeForLog(absolutePath)}", ex);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Disconnect();
            _logger.LogWarning(ex, "SFTP listing failed for {Host}:{Path}", _options.Host, RemotePath.SanitizeForLog(absolutePath));
            throw new RemoteFileException("SSH/SFTP 연결 또는 디렉터리 조회에 실패했습니다.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SftpClient> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client is { IsConnected: true }) return _client;
        Disconnect();

        var info = BuildConnectionInfo();
        var client = new SftpClient(info)
        {
            OperationTimeout = TimeSpan.FromSeconds(Math.Max(1, _options.OperationTimeoutSeconds)),
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        };

        try
        {
            await Task.Run(client.Connect, cancellationToken);
        }
        catch (Exception ex)
        {
            client.Dispose();
            _logger.LogWarning(ex, "SSH connection failed for {User}@{Host}:{Port}", _options.Username, _options.Host, _options.Port);
            throw new RemoteFileException($"SSH 서버에 연결하지 못했습니다 ({_options.Host}:{_options.Port}).", ex);
        }

        _client = client;
        _logger.LogInformation("SSH connection established to {User}@{Host}:{Port}", _options.Username, _options.Host, _options.Port);
        return client;
    }

    private Renci.SshNet.ConnectionInfo BuildConnectionInfo()
    {
        var methods = new List<AuthenticationMethod>();

        if (!string.IsNullOrWhiteSpace(_options.PrivateKeyPath))
        {
            try
            {
                var key = string.IsNullOrEmpty(_options.PrivateKeyPassphrase)
                    ? new PrivateKeyFile(_options.PrivateKeyPath)
                    : new PrivateKeyFile(_options.PrivateKeyPath, _options.PrivateKeyPassphrase);
                methods.Add(new PrivateKeyAuthenticationMethod(_options.Username, key));
            }
            catch (Exception ex)
            {
                throw new RemoteFileException("SSH 개인 키를 읽지 못했습니다. SSH__PRIVATEKEYPATH 경로를 확인하세요.", ex);
            }
        }

        if (!string.IsNullOrEmpty(_options.Password))
        {
            methods.Add(new PasswordAuthenticationMethod(_options.Username, _options.Password));
        }

        if (methods.Count == 0) throw new SshNotConfiguredException();

        return new Renci.SshNet.ConnectionInfo(
            _options.Host,
            _options.Port <= 0 ? 22 : _options.Port,
            _options.Username,
            methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.ConnectTimeoutSeconds)),
        };
    }

    private static string FormatPermissions(ISftpFile file)
    {
        var builder = new System.Text.StringBuilder(10);
        builder.Append(file.IsDirectory ? 'd' : file.IsSymbolicLink ? 'l' : '-');
        builder.Append(file.OwnerCanRead ? 'r' : '-');
        builder.Append(file.OwnerCanWrite ? 'w' : '-');
        builder.Append(file.OwnerCanExecute ? 'x' : '-');
        builder.Append(file.GroupCanRead ? 'r' : '-');
        builder.Append(file.GroupCanWrite ? 'w' : '-');
        builder.Append(file.GroupCanExecute ? 'x' : '-');
        builder.Append(file.OthersCanRead ? 'r' : '-');
        builder.Append(file.OthersCanWrite ? 'w' : '-');
        builder.Append(file.OthersCanExecute ? 'x' : '-');
        return builder.ToString();
    }

    private void Disconnect()
    {
        if (_client is null) return;
        try { _client.Dispose(); } catch { /* best effort */ }
        _client = null;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        Disconnect();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
