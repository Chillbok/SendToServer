using System.Text.Json;
using Xunit;

namespace SendToServer.Tests;

public sealed class ListingApiTests
{
    [Fact]
    public async Task List_ReturnsDirectoriesFirstThenNames()
    {
        using var factory = new ViewerFactory();
        factory.Remote.SetEntries("/srv",
            FakeRemoteFileService.File("b.txt", "/srv"),
            FakeRemoteFileService.Directory("zeta", "/srv"),
            FakeRemoteFileService.File("A.txt", "/srv"),
            FakeRemoteFileService.Directory("alpha", "/srv"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/list?path=/srv");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal("/srv", root.GetProperty("root").GetString());
        Assert.Equal("/srv", root.GetProperty("path").GetString());
        Assert.Equal("/", root.GetProperty("displayPath").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("parentPath").ValueKind);

        var names = root.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("name").GetString())
            .ToArray();
        Assert.Equal(new[] { "alpha", "zeta", "A.txt", "b.txt" }, names);
    }

    [Fact]
    public async Task List_RelativePathResolvesInsideRoot()
    {
        using var factory = new ViewerFactory();
        factory.Remote.SetEntries("/srv/sub", FakeRemoteFileService.File("inside.txt", "/srv/sub"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/list?path=sub");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal("/srv/sub", root.GetProperty("path").GetString());
        Assert.Equal("/srv", root.GetProperty("parentPath").GetString());
        Assert.Equal("inside.txt", root.GetProperty("entries")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task List_OutsideRoot_Returns400()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/list?path=/etc");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task List_WhenSshNotConfigured_Returns503()
    {
        using var factory = new ViewerFactory();
        factory.Remote.Failure = new SendToServer.Ssh.SshNotConfiguredException();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/list?path=/srv");
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Config_ReportsRootAndPollInterval()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Ssh:RootPath"] = "/srv/data",
            ["Ssh:Host"] = "example.test",
            ["Viewer:PollIntervalMs"] = "1000",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/config");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal("/srv/data", root.GetProperty("root").GetString());
        Assert.Equal("example.test", root.GetProperty("host").GetString());
        Assert.False(root.GetProperty("authRequired").GetBoolean());
        Assert.Equal(1000, root.GetProperty("pollIntervalMs").GetInt32());
    }
}
