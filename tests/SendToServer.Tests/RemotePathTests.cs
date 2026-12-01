using SendToServer.Ssh;
using Xunit;

namespace SendToServer.Tests;

public sealed class RemotePathTests
{
    [Theory]
    [InlineData("/srv/data", null, "/srv/data")]
    [InlineData("/srv/data", "", "/srv/data")]
    [InlineData("/srv/data", "/", "/srv/data")]
    [InlineData("/srv/data", "sub/dir", "/srv/data/sub/dir")]
    [InlineData("/srv/data", "/srv/data/sub/./dir/..", "/srv/data/sub")]
    [InlineData("/", "/etc", "/etc")]
    public void Resolve_ReturnsPathInsideRoot(string root, string? requested, string expected)
    {
        Assert.Equal(expected, RemotePath.Resolve(root, requested));
    }

    [Theory]
    [InlineData("/srv/data", "/etc")]
    [InlineData("/srv/data", "/sub")]
    [InlineData("/srv/data", "/srv/data2")]
    [InlineData("/srv/data", "../etc")]
    [InlineData("/srv/data", "/srv/data/../../etc")]
    [InlineData("/srv/data", "/srv/data/sub/../../../etc")]
    public void Resolve_RejectsPathsOutsideRoot(string root, string requested)
    {
        Assert.Throws<PathEscapeException>(() => RemotePath.Resolve(root, requested));
    }

    [Fact]
    public void Resolve_RejectsNullCharacter()
    {
        Assert.Throws<PathEscapeException>(() => RemotePath.Resolve("/srv", "/srv/a\0b"));
    }

    [Fact]
    public void NormalizeRoot_RejectsRelativePath()
    {
        Assert.Throws<ArgumentException>(() => RemotePath.NormalizeRoot("srv/data"));
    }

    [Fact]
    public void NormalizeRoot_ClampsParentTraversalAtSlash()
    {
        Assert.Equal("/etc", RemotePath.NormalizeRoot("/../../etc"));
    }

    [Theory]
    [InlineData("/srv/data", "/srv/data", null)]
    [InlineData("/srv/data", "/srv/data/sub", "/srv/data")]
    [InlineData("/srv/data", "/srv/data/sub/dir", "/srv/data/sub")]
    [InlineData("/", "/etc", "/")]
    [InlineData("/", "/", null)]
    public void TryParent_ReturnsParentOrNullAtRoot(string root, string path, string? expected)
    {
        Assert.Equal(expected, RemotePath.TryParent(root, path));
    }

    [Theory]
    [InlineData("/srv/data", "/srv/data", "/")]
    [InlineData("/srv/data", "/srv/data/sub", "/sub")]
    [InlineData("/", "/etc/ssh", "/etc/ssh")]
    public void ToDisplay_IsRelativeToRoot(string root, string path, string expected)
    {
        Assert.Equal(expected, RemotePath.ToDisplay(root, path));
    }

    [Fact]
    public void Combine_RejectsSlashInName()
    {
        Assert.Throws<ArgumentException>(() => RemotePath.Combine("/srv", "a/b"));
    }
}
