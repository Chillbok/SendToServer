using System.Collections.Concurrent;
using SendToServer.Ssh;

namespace SendToServer.Tests;

public sealed class FakeRemoteFileService : IRemoteFileService
{
    public ConcurrentDictionary<string, List<RemoteEntry>> Directories { get; } = new(StringComparer.Ordinal);

    public ConcurrentBag<string> ListedPaths { get; } = new();

    public Exception? Failure { get; set; }

    public void SetEntries(string directory, params RemoteEntry[] entries)
    {
        Directories[directory] = entries.ToList();
    }

    public void AddEntry(string directory, RemoteEntry entry)
    {
        Directories.AddOrUpdate(
            directory,
            _ => new List<RemoteEntry> { entry },
            (_, existing) =>
            {
                lock (existing) { existing.Add(entry); }
                return existing;
            });
    }

    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string absolutePath, CancellationToken cancellationToken)
    {
        ListedPaths.Add(absolutePath);
        if (Failure is not null) throw Failure;
        if (!Directories.TryGetValue(absolutePath, out var entries))
        {
            throw new RemoteFileException($"테스트에 없는 경로: {absolutePath}");
        }

        lock (entries)
        {
            return Task.FromResult<IReadOnlyList<RemoteEntry>>(entries.ToList());
        }
    }

    public static RemoteEntry Directory(string name, string parent, DateTimeOffset? modified = null)
        => new(name, parent == "/" ? "/" + name : parent + "/" + name, true, false, 0,
            modified ?? new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "0755");

    public static RemoteEntry File(string name, string parent, long size = 10, DateTimeOffset? modified = null)
        => new(name, parent == "/" ? "/" + name : parent + "/" + name, false, false, size,
            modified ?? new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "0644");
}
