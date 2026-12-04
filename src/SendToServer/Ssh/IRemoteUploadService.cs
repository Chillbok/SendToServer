namespace SendToServer.Ssh;

/// <summary>
/// Write operations against the remote SFTP server. Kept separate from
/// <see cref="IRemoteFileService"/> so a long upload never blocks listing or the
/// live SSE stream.
/// </summary>
public interface IRemoteUploadService
{
    Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken);

    /// <summary>Writes the stream to the exact path, truncating any existing file. Returns bytes written.</summary>
    Task<long> UploadAsync(string absolutePath, Stream content, CancellationToken cancellationToken);

    /// <summary>Renames a completed temporary file. When overwrite is true the target is replaced.</summary>
    Task RenameAsync(string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken);

    Task DeleteAsync(string absolutePath, CancellationToken cancellationToken);
}
