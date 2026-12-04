using Microsoft.Extensions.Options;
using SendToServer.Options;

namespace SendToServer.Ssh;

public sealed record EntryDto(
    string Name,
    string Path,
    bool IsDirectory,
    bool IsSymlink,
    long Size,
    DateTimeOffset ModifiedUtc,
    string Permissions);

public sealed record ListingDto(
    string Root,
    string Path,
    string DisplayPath,
    string? ParentPath,
    IReadOnlyList<EntryDto> Entries);

/// <summary>Builds the JSON listing shared by the REST endpoint and the SSE stream.</summary>
public sealed class ListingService
{
    private readonly IRemoteFileService _remote;
    private readonly SshOptions _ssh;

    public ListingService(IRemoteFileService remote, IOptions<SshOptions> ssh)
    {
        _remote = remote;
        _ssh = ssh.Value;
    }

    public async Task<ListingDto> GetAsync(string? requestedPath, CancellationToken cancellationToken)
    {
        var root = RemotePath.NormalizeRoot(_ssh.RootPath);
        var path = RemotePath.Resolve(root, requestedPath);
        var remoteEntries = await _remote.ListAsync(path, cancellationToken);

        var entries = remoteEntries
            .Where(entry => !UploadService.IsTempName(entry.Name))
            .Select(entry => new EntryDto(
                entry.Name,
                RemotePath.Resolve(root, entry.FullPath),
                entry.IsDirectory,
                entry.IsSymlink,
                entry.Length,
                entry.ModifiedUtc,
                entry.Permissions))
            .OrderBy(entry => entry.IsDirectory ? 0 : 1)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToList();

        return new ListingDto(root, path, RemotePath.ToDisplay(root, path), RemotePath.TryParent(root, path), entries);
    }
}
