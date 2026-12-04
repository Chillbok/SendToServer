using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace SendToServer.Tests;

public sealed class UploadTests
{
    private sealed record UploadResponse(string Name, long Size);

    private static MultipartFormDataContent Form(string fileName, byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", fileName);
        return content;
    }

    [Fact]
    public async Task Upload_WritesFileAtRequestedPath()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        Assert.Equal("a.txt", body?.Name);
        Assert.Equal(5, body?.Size);
        Assert.Equal("hello", Encoding.UTF8.GetString(factory.Upload.Files["/srv/a.txt"]));
        Assert.Empty(factory.Upload.TempFiles);
    }

    [Fact]
    public async Task Upload_ClientSidePath_KeepsOnlyTheLeafName()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();
        using var form = Form(@"C:\work\a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(factory.Upload.Files.ContainsKey("/srv/a.txt"));
    }

    [Fact]
    public async Task Upload_WhenNameExists_Returns409AndKeepsOriginal()
    {
        using var factory = new ViewerFactory();
        factory.Upload.AddFile("/srv/a.txt", "old");
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("new"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("old", Encoding.UTF8.GetString(factory.Upload.Files["/srv/a.txt"]));
        Assert.Empty(factory.Upload.TempFiles);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("a.txt", json.RootElement.GetProperty("conflict").GetString());
    }

    [Fact]
    public async Task Upload_Overwrite_ReplacesTheFile()
    {
        using var factory = new ViewerFactory();
        factory.Upload.AddFile("/srv/a.txt", "old");
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("new"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv&onConflict=overwrite", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("new", Encoding.UTF8.GetString(factory.Upload.Files["/srv/a.txt"]));
    }

    [Fact]
    public async Task Upload_AutoRename_FindsNextFreeName()
    {
        using var factory = new ViewerFactory();
        factory.Upload.AddFile("/srv/a.txt", "one");
        factory.Upload.AddFile("/srv/a (1).txt", "two");
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("three"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv&onConflict=autoRename", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        Assert.Equal("a (2).txt", body?.Name);
        Assert.Equal("three", Encoding.UTF8.GetString(factory.Upload.Files["/srv/a (2).txt"]));
    }

    [Fact]
    public async Task Upload_WithTargetName_SavesUnderThatName()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv&targetName=b.txt", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        Assert.Equal("b.txt", body?.Name);
        Assert.True(factory.Upload.Files.ContainsKey("/srv/b.txt"));
        Assert.False(factory.Upload.Files.ContainsKey("/srv/a.txt"));
    }

    [Fact]
    public async Task Upload_WithTakenTargetName_Returns409()
    {
        using var factory = new ViewerFactory();
        factory.Upload.AddFile("/srv/b.txt", "old");
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv&targetName=b.txt", form);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("old", Encoding.UTF8.GetString(factory.Upload.Files["/srv/b.txt"]));
    }

    [Fact]
    public async Task Upload_PathOutsideRoot_Returns400()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fetc", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(factory.Upload.Files);
    }

    [Fact]
    public async Task Upload_InvalidFileName_Returns400()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();
        using var form = Form(".", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(factory.Upload.Files);
    }

    [Fact]
    public async Task Upload_TooLarge_Returns413AndLeavesNoTemporaryFile()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:MaxUploadBytes"] = (1024 * 1024).ToString(),
        });
        using var client = factory.CreateClient();
        using var form = Form("big.bin", new byte[1024 * 1024 + 1]);

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(factory.Upload.Files);
        Assert.Empty(factory.Upload.TempFiles);
    }

    [Fact]
    public async Task Upload_Failure_Returns502AndCleansTemporaryFile()
    {
        using var factory = new ViewerFactory();
        factory.Upload.UploadFailure = new SendToServer.Ssh.RemoteFileException("boom");
        using var client = factory.CreateClient();
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(factory.Upload.TempFiles);
    }

    [Fact]
    public async Task UploadCheck_ReturnsOnlyExistingNames()
    {
        using var factory = new ViewerFactory();
        factory.Upload.AddFile("/srv/a.txt", "old");
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/upload/check", new
        {
            path = "/srv",
            names = new[] { "a.txt", "b.txt" },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var conflicts = json.RootElement.GetProperty("conflicts")
            .EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Equal(new[] { "a.txt" }, conflicts);
    }

    [Fact]
    public async Task Upload_WithoutAuthCookie_Returns401()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:Password"] = "s3cret",
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        using var form = Form("a.txt", Encoding.UTF8.GetBytes("hello"));

        var response = await client.PostAsync("/api/upload?path=%2Fsrv", form);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Listing_HidesTemporaryUploadFiles()
    {
        using var factory = new ViewerFactory();
        factory.Remote.SetEntries(
            "/srv",
            FakeRemoteFileService.File(".upload-abc.part", "/srv"),
            FakeRemoteFileService.File("a.txt", "/srv"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/list?path=%2Fsrv");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var names = json.RootElement.GetProperty("entries")
            .EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray();
        Assert.Equal(new[] { "a.txt" }, names);
    }
}
