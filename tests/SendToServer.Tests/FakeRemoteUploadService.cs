using System.Collections.Concurrent;
using SendToServer.Ssh;

namespace SendToServer.Tests;

public sealed class FakeRemoteUploadService : IRemoteUploadService
{
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public ConcurrentBag<string> Deleted { get; } = new();

    public Exception? ExistsFailure { get; set; }
    public Exception? UploadFailure { get; set; }
    public Exception? RenameFailure { get; set; }

    public void AddFile(string path, string content)
        => Files[path] = System.Text.Encoding.UTF8.GetBytes(content);

    public Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken)
    {
        if (ExistsFailure is not null) throw ExistsFailure;
        return Task.FromResult(Files.ContainsKey(absolutePath));
    }

    public async Task<long> UploadAsync(string absolutePath, Stream content, CancellationToken cancellationToken)
    {
        if (UploadFailure is not null) throw UploadFailure;

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        Files[absolutePath] = bytes;
        return bytes.Length;
    }

    public Task RenameAsync(string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken)
    {
        if (RenameFailure is not null) throw RenameFailure;
        if (!Files.TryRemove(sourcePath, out var bytes))
        {
            throw new RemoteFileException($"테스트에 없는 임시 파일: {sourcePath}");
        }

        if (!overwrite && Files.ContainsKey(targetPath))
        {
            Files[sourcePath] = bytes;
            throw new RemoteFileException($"이미 존재하는 대상: {targetPath}");
        }

        Files[targetPath] = bytes;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string absolutePath, CancellationToken cancellationToken)
    {
        Deleted.Add(absolutePath);
        Files.TryRemove(absolutePath, out _);
        return Task.CompletedTask;
    }

    public string[] TempFiles => Files.Keys
        .Where(path => path.Contains("/.upload-", StringComparison.Ordinal))
        .ToArray();
}
