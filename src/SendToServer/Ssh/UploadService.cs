using System.Text;
using Microsoft.Extensions.Options;
using SendToServer.Options;

namespace SendToServer.Ssh;

public sealed class UploadConflictException(string name)
    : Exception($"원격 디렉터리에 같은 이름의 파일이 이미 있습니다: {name}")
{
    public string Name { get; } = name;
}

public sealed class UploadTooLargeException(long limit)
    : Exception($"파일이 최대 업로드 크기({limit} bytes)를 초과했습니다.");

public enum UploadConflictPolicy
{
    Reject,
    Overwrite,
    AutoRename,
}

public sealed record UploadCheckRequest(string? Path, string[]? Names);

public sealed record UploadResult(string Name, long Size);

/// <summary>
/// Coordinates a single browser upload: validates names, streams the request to
/// a remote temporary file, then renames it into place with the requested
/// conflict policy.
/// </summary>
public sealed class UploadService
{
    private const string TempPrefix = ".upload-";
    private const string TempSuffix = ".part";

    private readonly IRemoteUploadService _remote;
    private readonly SshOptions _ssh;
    private readonly ViewerOptions _viewer;
    private readonly ILogger<UploadService> _logger;

    public UploadService(
        IRemoteUploadService remote,
        IOptions<SshOptions> ssh,
        IOptions<ViewerOptions> viewer,
        ILogger<UploadService> logger)
    {
        _remote = remote;
        _ssh = ssh.Value;
        _viewer = viewer.Value;
        _logger = logger;
    }

    public long MaxUploadBytes => Math.Clamp(_viewer.MaxUploadBytes, 1024 * 1024, long.MaxValue - 1024 * 1024);

    public static bool IsTempName(string name) =>
        name.StartsWith(TempPrefix, StringComparison.Ordinal) &&
        name.EndsWith(TempSuffix, StringComparison.Ordinal);

    public static UploadConflictPolicy ParsePolicy(string? value, string? targetName)
    {
        if (!string.IsNullOrWhiteSpace(targetName)) return UploadConflictPolicy.Reject;

        return value?.ToLowerInvariant() switch
        {
            null or "" or "reject" => UploadConflictPolicy.Reject,
            "overwrite" => UploadConflictPolicy.Overwrite,
            "autorename" => UploadConflictPolicy.AutoRename,
            _ => throw new ArgumentException("invalid conflict policy", nameof(value)),
        };
    }

    public async Task<IReadOnlyList<string>> CheckAsync(
        string? requestedPath,
        IEnumerable<string>? names,
        CancellationToken cancellationToken)
    {
        var directory = ResolveDirectory(requestedPath);
        var conflicts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawName in names ?? [])
        {
            var name = RemotePath.ValidateFileName(rawName);
            if (!seen.Add(name)) continue;

            var path = RemotePath.Resolve(RemotePath.NormalizeRoot(_ssh.RootPath), RemotePath.Combine(directory, name));
            if (await _remote.ExistsAsync(path, cancellationToken))
            {
                conflicts.Add(name);
            }
        }

        return conflicts;
    }

    public async Task<UploadResult> SaveAsync(
        string? requestedPath,
        string rawFileName,
        UploadConflictPolicy policy,
        string? targetName,
        Stream content,
        CancellationToken cancellationToken)
    {
        var directory = ResolveDirectory(requestedPath);
        var requestedName = policy == UploadConflictPolicy.Reject && !string.IsNullOrWhiteSpace(targetName)
            ? RemotePath.ValidateFileName(targetName)
            : RemotePath.ValidateFileName(rawFileName);

        var maxBytes = MaxUploadBytes;
        var finalPath = PathInRoot(directory, requestedName);

        if (policy == UploadConflictPolicy.Reject && await _remote.ExistsAsync(finalPath, cancellationToken))
        {
            throw new UploadConflictException(requestedName);
        }

        var tempPath = PathInRoot(directory, $"{TempPrefix}{Guid.NewGuid():N}{TempSuffix}");
        var renamed = false;
        long written;

        try
        {
            written = await _remote.UploadAsync(
                tempPath,
                new SizeLimitedStream(content, maxBytes),
                cancellationToken);

            for (var attempt = 0; ; attempt++)
            {
                var name = policy == UploadConflictPolicy.AutoRename
                    ? await FindFreeNameAsync(directory, requestedName, cancellationToken)
                    : requestedName;

                var target = PathInRoot(directory, name);

                if (policy != UploadConflictPolicy.Overwrite && await _remote.ExistsAsync(target, cancellationToken))
                {
                    if (policy == UploadConflictPolicy.AutoRename && attempt < 5) continue;
                    throw new UploadConflictException(name);
                }

                try
                {
                    await _remote.RenameAsync(tempPath, target, policy == UploadConflictPolicy.Overwrite, cancellationToken);
                    renamed = true;
                    _logger.LogInformation("Uploaded {Name} ({Bytes} bytes) to {Path}",
                        name, written, RemotePath.SanitizeForLog(directory));
                    return new UploadResult(name, written);
                }
                catch (RemoteFileException) when (policy == UploadConflictPolicy.AutoRename && attempt < 5)
                {
                    // Another client won the name between the check and the rename.
                }
            }
        }
        catch (UploadTooLargeException)
        {
            throw;
        }
        finally
        {
            if (!renamed)
            {
                try
                {
                    await _remote.DeleteAsync(tempPath, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete temporary upload file {Path}", RemotePath.SanitizeForLog(tempPath));
                }
            }
        }
    }

    private string ResolveDirectory(string? requestedPath)
    {
        var root = RemotePath.NormalizeRoot(_ssh.RootPath);
        return RemotePath.Resolve(root, requestedPath);
    }

    private string PathInRoot(string directory, string name)
    {
        var root = RemotePath.NormalizeRoot(_ssh.RootPath);
        return RemotePath.Resolve(root, RemotePath.Combine(directory, name));
    }

    private async Task<string> FindFreeNameAsync(string directory, string name, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(name);
        var stem = extension.Length == 0 ? name : name[..^extension.Length];

        for (var index = 1; index < 10_000; index++)
        {
            var candidate = $"{stem} ({index}){extension}";
            if (!await _remote.ExistsAsync(PathInRoot(directory, candidate), cancellationToken))
            {
                return candidate;
            }
        }

        throw new RemoteFileException("사용 가능한 파일 이름을 찾지 못했습니다.");
    }

    /// <summary>Fails the transfer once more than <paramref name="limit"/> bytes have been read.</summary>
    private sealed class SizeLimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;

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
            Count(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            Count(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Count(int read)
        {
            _read += read;
            if (_read > limit) throw new UploadTooLargeException(limit);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
