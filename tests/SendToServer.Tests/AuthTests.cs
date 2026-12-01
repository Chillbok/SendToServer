using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace SendToServer.Tests;

public sealed class AuthTests
{
    private static ViewerFactory AuthFactory() => new(new Dictionary<string, string?>
    {
        ["Viewer:Password"] = "s3cret",
    });

    [Fact]
    public async Task List_WithoutCookie_Returns401()
    {
        using var factory = AuthFactory();
        factory.Remote.SetEntries("/srv");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/list?path=/srv");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RootRequest_WithoutCookie_RedirectsToLogin()
    {
        using var factory = AuthFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/login.html", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        using var factory = AuthFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/login", new { password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithCorrectPassword_AllowsApiAccess()
    {
        using var factory = AuthFactory();
        factory.Remote.SetEntries("/srv", FakeRemoteFileService.File("secret.txt", "/srv"));
        using var client = factory.CreateClient();

        var login = await client.PostAsJsonAsync("/api/login", new { password = "s3cret" });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var list = await client.GetAsync("/api/list?path=/srv");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        using var config = JsonDocument.Parse(await client.GetStringAsync("/api/config"));
        Assert.True(config.RootElement.GetProperty("authRequired").GetBoolean());
    }

    [Fact]
    public async Task Login_WhenAuthDisabled_ReturnsNoContent()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/login", new { password = "anything" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public void InvalidPasswordHash_FailsStartup()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:PasswordHash"] = "not-base64!",
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Login_WithPasswordHash_Works()
    {
        var hash = Convert.ToBase64String(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("hashed-pass")));
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:PasswordHash"] = hash,
        });
        using var client = factory.CreateClient();

        var wrong = await client.PostAsJsonAsync("/api/login", new { password = "hashed" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var correct = await client.PostAsJsonAsync("/api/login", new { password = "hashed-pass" });
        Assert.Equal(HttpStatusCode.NoContent, correct.StatusCode);
    }
}
