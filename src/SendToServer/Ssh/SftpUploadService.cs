using Microsoft.Extensions.Options;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using SendToServer.Options;

namespace SendToServer.Ssh;

/// <summary>
/// Dedicated SFTP connection for uploads. The listing client and this client are
/// independent so a multi-second upload cannot stall the live directory poller.
/// </summary>
public sealed class SftpUploadService : IRemoteUploadService, IAsyncDisposable
{
    private readonly SshOptions _options;
    private readonly ILogger<SftpUploadService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SftpClient? _client;
    private bool _disposed;

    public SftpUploadService(IOptions<SshOptions> options, ILogger<SftpUploadService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var client = await EnsureConnectedAsync(cancellationToken);
            return await Task.Run(() => client.Exists(absolutePath), cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Disconnect();
            _logger.LogWarning(ex, "SFTP existence check failed for {Path}", RemotePath.SanitizeForLog(absolutePath));
            throw new RemoteFileException("원격 파일 존재 여부를 확인하지 못했습니다.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> UploadAsync(string absolutePath, Stream content, CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured) throw new SshNotConfiguredException();

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var client = await EnsureConnectedAsync(cancellationToken);
            var counting = new CountingStream(content);
            await client.UploadFileAsync(counting, absolutePath, cancellationToken);
            return counting.BytesRead;
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new RemoteFileException($"원격 경로에 쓸 권한이 없습니다: {RemotePath.SanitizeForLog(absolutePath)}", ex);
        }
        catch (SftpPathNotFoundException ex)
        {
            throw new RemoteFileException($"원격 경로를 찾을 수 없습니다: {RemotePath.SanitizeForLog(absolutePath)}", ex);
        }
        catch (OperationCanceledException)
        {
            Disconnect();
            throw;
        }
        catch (UploadTooLargeException) { throw; }
        catch (RemoteFileException) { throw; }
        catch (Exception ex)
        {
            Disconnect();
            _logger.LogWarning(ex, "SFTP upload failed for {Path}", RemotePath.SanitizeForLog(absolutePath));
            throw new RemoteFileException("원격 서버로 파일을 전송하지 못했습니다.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RenameAsync(string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var client = await EnsureConnectedAsync(cancellationToken);
            await Task.Run(() =>
            {
                if (overwrite)
                {
                    try
                    {
                        client.RenameFile(sourcePath, targetPath, isPosix: true);
                        return;
                    }
                    catch (SshException ex) when (IsPosixRenameUnsupported(ex))
                    {
                        _logger.LogWarning("POSIX rename is unavailable; falling back to delete and rename for {Path}",
                            RemotePath.SanitizeForLog(targetPath));
                    }

                    if (client.Exists(targetPath)) client.DeleteFile(targetPath);
                }

                client.RenameFile(sourcePath, targetPath);
            }, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Disconnect();
            _logger.LogWarning(ex, "SFTP rename failed from {Source} to {Target}",
                RemotePath.SanitizeForLog(sourcePath), RemotePath.SanitizeForLog(targetPath));
            throw new RemoteFileException("원격 파일 이름을 변경하지 못했습니다.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string absolutePath, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var client = await EnsureConnectedAsync(cancellationToken);
            await Task.Run(() =>
            {
                if (client.Exists(absolutePath)) client.DeleteFile(absolutePath);
            }, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Disconnect();
            _logger.LogWarning(ex, "SFTP delete failed for {Path}", RemotePath.SanitizeForLog(absolutePath));
            throw new RemoteFileException("원격 임시 파일을 삭제하지 못했습니다.", ex);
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

        var info = SshConnectionFactory.Create(_options);
        var client = new SftpClient(info)
        {
            OperationTimeout = TimeSpan.FromSeconds(Math.Max(1, _options.OperationTimeoutSeconds)),
            KeepAliveInterval = TimeSpan.FromSeconds(30),
            BufferSize = 64 * 1024,
        };

        try
        {
            await Task.Run(client.Connect, cancellationToken);
        }
        catch (Exception ex)
        {
            client.Dispose();
            _logger.LogWarning(ex, "SSH upload connection failed for {User}@{Host}:{Port}",
                _options.Username, _options.Host, _options.Port);
            throw new RemoteFileException($"SSH 서버에 연결하지 못했습니다 ({_options.Host}:{_options.Port}).", ex);
        }

        _client = client;
        return client;
    }

    private static bool IsPosixRenameUnsupported(SshException exception) =>
        exception.Message.Contains("posix-rename", StringComparison.OrdinalIgnoreCase) ||
        exception.Message.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
        exception.Message.Contains("not supported", StringComparison.OrdinalIgnoreCase);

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

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
