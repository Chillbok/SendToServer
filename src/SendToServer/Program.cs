using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SendToServer.Auth;
using SendToServer.Options;
using SendToServer.Ssh;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SshOptions>(builder.Configuration.GetSection("Ssh"));
builder.Services.Configure<ViewerOptions>(builder.Configuration.GetSection("Viewer"));
builder.Services.AddSingleton<IRemoteFileService, SftpRemoteFileService>();
builder.Services.AddSingleton<ListingService>();
builder.Services.AddSingleton<ViewerAuth>();

var app = builder.Build();

var auth = app.Services.GetRequiredService<ViewerAuth>();
var sshOptions = app.Services.GetRequiredService<IOptions<SshOptions>>().Value;
var viewerOptions = app.Services.GetRequiredService<IOptions<ViewerOptions>>().Value;

if (!sshOptions.IsConfigured)
{
    app.Logger.LogWarning("SSH 연결 설정이 없습니다. SSH__HOST, SSH__USERNAME 과 SSH__PASSWORD 또는 SSH__PRIVATEKEYPATH 를 설정하세요.");
}
if (!auth.Enabled)
{
    app.Logger.LogWarning("웹 비밀번호가 설정되지 않았습니다. 신뢰할 수 있는 네트워크에서만 실행하세요. (VIEWER__PASSWORD)");
}

app.Use(async (context, next) =>
{
    if (!auth.Enabled) { await next(); return; }

    var path = context.Request.Path;
    if (path == "/login.html" || path == "/login.js" || path == "/style.css" ||
        path.StartsWithSegments("/api/login") || path.StartsWithSegments("/api/logout") ||
        path.StartsWithSegments("/health"))
    {
        await next();
        return;
    }

    if (auth.ValidateToken(context.Request.Cookies[ViewerAuth.CookieName]))
    {
        await next();
        return;
    }

    if (path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "로그인이 필요합니다." });
        return;
    }

    if (path == "/" || path == "/index.html")
    {
        var nextPath = context.Request.Path + context.Request.QueryString;
        context.Response.Redirect("/login.html?next=" + Uri.EscapeDataString(nextPath));
        return;
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/api/config", (IOptions<SshOptions> ssh, IOptions<ViewerOptions> viewer, ViewerAuth viewerAuth) =>
{
    try
    {
        return Results.Ok(new
        {
            root = RemotePath.NormalizeRoot(ssh.Value.RootPath),
            host = ssh.Value.Host,
            authRequired = viewerAuth.Enabled,
            pollIntervalMs = Math.Clamp(viewer.Value.PollIntervalMs, 500, 60_000),
        });
    }
    catch (Exception ex)
    {
        return ApiErrors.From(ex);
    }
});

app.MapGet("/api/list", async (string? path, ListingService listing, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await listing.GetAsync(path, cancellationToken));
    }
    catch (Exception ex)
    {
        return ApiErrors.From(ex);
    }
});

app.MapPost("/api/login", async (HttpContext context, LoginRequest request, ViewerAuth viewerAuth) =>
{
    if (!viewerAuth.Enabled) return Results.NoContent();

    if (!viewerAuth.CheckPassword(request.Password))
    {
        await Task.Delay(250);
        return Results.Json(new { error = "비밀번호가 올바르지 않습니다." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    context.Response.Cookies.Append(ViewerAuth.CookieName, viewerAuth.IssueToken()!, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = context.Request.IsHttps,
        Path = "/",
        MaxAge = TimeSpan.FromDays(7),
        IsEssential = true,
    });

    return Results.NoContent();
});

app.MapPost("/api/logout", (HttpContext context) =>
{
    context.Response.Cookies.Delete(ViewerAuth.CookieName, new CookieOptions { Path = "/" });
    return Results.NoContent();
});

app.MapGet("/api/events", async (
    HttpContext context,
    string? path,
    ListingService listing,
    IOptions<ViewerOptions> viewer,
    ILoggerFactory loggerFactory) =>
{
    var cancellationToken = context.RequestAborted;
    var logger = loggerFactory.CreateLogger("Sse");
    var interval = TimeSpan.FromMilliseconds(Math.Clamp(viewer.Value.PollIntervalMs, 500, 60_000));
    var lastPayload = (string?)null;
    var lastError = (string?)null;
    var lastWrite = DateTime.UtcNow;

    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "text/event-stream; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    context.Response.Headers["X-Accel-Buffering"] = "no";
    await context.Response.WriteAsync("retry: 2000\n\n", cancellationToken);
    await context.Response.Body.FlushAsync(cancellationToken);

    try
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var payload = await listing.GetAsync(path, cancellationToken);
                var json = JsonSerializer.Serialize(payload, SseJson.Options);
                var recovered = lastError is not null;
                lastError = null;

                if (json != lastPayload || recovered)
                {
                    await context.Response.WriteAsync($"event: listing\ndata: {json}\n\n", cancellationToken);
                    lastPayload = json;
                    lastWrite = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - lastWrite >= TimeSpan.FromSeconds(15))
                {
                    await context.Response.WriteAsync(": ping\n\n", cancellationToken);
                    lastWrite = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "SSE listing poll failed");
                var message = ApiErrors.MessageFor(ex);
                if (message != lastError)
                {
                    var json = JsonSerializer.Serialize(new { error = message }, SseJson.Options);
                    await context.Response.WriteAsync($"event: stream-error\ndata: {json}\n\n", cancellationToken);
                    lastError = message;
                    lastWrite = DateTime.UtcNow;
                }
            }

            await context.Response.Body.FlushAsync(cancellationToken);
            try
            {
                await Task.Delay(interval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
    catch (OperationCanceledException)
    {
        // Browser closed the stream.
    }
});

app.Run();

public sealed record LoginRequest(string? Password);

internal static class SseJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

internal static class ApiErrors
{
    public static IResult From(Exception exception) => exception switch
    {
        PathEscapeException or ArgumentException =>
            Results.BadRequest(new { error = "허용되지 않은 경로입니다." }),
        SshNotConfiguredException notConfigured =>
            Results.Json(new { error = notConfigured.Message }, statusCode: StatusCodes.Status503ServiceUnavailable),
        RemoteFileException remote =>
            Results.Json(new { error = remote.Message }, statusCode: StatusCodes.Status502BadGateway),
        _ => Results.Json(new { error = "서버에서 요청을 처리하지 못했습니다." }, statusCode: StatusCodes.Status500InternalServerError),
    };

    public static string MessageFor(Exception exception) => exception switch
    {
        PathEscapeException or ArgumentException => "허용되지 않은 경로입니다.",
        SshNotConfiguredException notConfigured => notConfigured.Message,
        RemoteFileException remote => remote.Message,
        _ => "서버에서 요청을 처리하지 못했습니다.",
    };
}

public partial class Program;
