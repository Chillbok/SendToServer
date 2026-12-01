namespace SendToServer.Ssh;

public sealed record RemoteEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsSymlink,
    long Length,
    DateTimeOffset ModifiedUtc,
    string Permissions);

public interface IRemoteFileService
{
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string absolutePath, CancellationToken cancellationToken);
}

public sealed class SshNotConfiguredException : Exception
{
    public SshNotConfiguredException()
        : base("SSH 연결 설정이 없습니다. SSH__HOST, SSH__USERNAME 과 비밀번호 또는 개인 키 경로를 설정하세요.") { }
}

public sealed class RemoteFileException : Exception
{
    public RemoteFileException(string message, Exception? inner = null) : base(message, inner) { }
}
