using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using SendToServer.Auth;
using SendToServer.Options;
using SendToServer.Ssh;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SshOptions>(builder.Configuration.GetSection("Ssh"));
builder.Services.Configure<ViewerOptions>(builder.Configuration.GetSection("Viewer"));
builder.Services.AddSingleton<IRemoteFileService, SftpRemoteFileService>();
builder.Services.AddSingleton<IRemoteUploadService, SftpUploadService>();
builder.Services.AddSingleton<ListingService>();
builder.Services.AddSingleton<UploadService>();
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

app.MapGet("/api/config", (IOptions<SshOptions> ssh, IOptions<ViewerOptions> viewer, ViewerAuth viewerAuth, UploadService uploads) =>
{
    try
    {
        return Results.Ok(new
        {
            root = RemotePath.NormalizeRoot(ssh.Value.RootPath),
            host = ssh.Value.Host,
            authRequired = viewerAuth.Enabled,
            pollIntervalMs = Math.Clamp(viewer.Value.PollIntervalMs, 500, 60_000),
            maxUploadBytes = uploads.MaxUploadBytes,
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

app.MapPost("/api/upload/check", async (UploadCheckRequest request, UploadService uploads, CancellationToken cancellationToken) =>
{
    try
    {
        var conflicts = await uploads.CheckAsync(request.Path, request.Names, cancellationToken);
        return Results.Ok(new { conflicts });
    }
    catch (Exception ex)
    {
        return ApiErrors.From(ex);
    }
});

app.MapPost("/api/upload", async (
    HttpContext context,
    string? path,
    string? onConflict,
    string? targetName,
    UploadService uploads,
    CancellationToken cancellationToken) =>
{
    try
    {
        var policy = UploadService.ParsePolicy(onConflict, targetName);
        var maxBytes = uploads.MaxUploadBytes;

        var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize = maxBytes + 1024 * 1024;
        }

        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary))
        {
            return Results.BadRequest(new { error = "multipart 경계(boundary)를 찾지 못했습니다." });
        }

        var reader = new MultipartReader(boundary, context.Request.Body)
        {
            BodyLengthLimit = maxBytes,
            HeadersCountLimit = 8,
            HeadersLengthLimit = 16 * 1024,
        };

        MultipartSection? section;
        while ((section = await reader.ReadNextSectionAsync(cancellationToken)) is not null)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                !disposition.IsFileDisposition())
            {
                continue;
            }

            var fileName = disposition.FileNameStar.HasValue
                ? disposition.FileNameStar.Value
                : disposition.FileName.Value;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Results.BadRequest(new { error = "파일 이름이 없습니다." });
            }

            var result = await uploads.SaveAsync(path, fileName, policy, targetName, section.Body, cancellationToken);
            return Results.Json(new { name = result.Name, size = result.Size }, statusCode: StatusCodes.Status201Created);
        }

        return Results.BadRequest(new { error = "업로드할 파일이 없습니다." });
    }
    catch (UploadConflictException conflict)
    {
        return Results.Json(
            new { error = "같은 이름의 파일이 이미 있습니다.", conflict = conflict.Name },
            statusCode: StatusCodes.Status409Conflict);
    }
    catch (UploadTooLargeException)
    {
        return Results.Json(
            new { error = "파일이 최대 업로드 크기를 초과했습니다." },
            statusCode: StatusCodes.Status413PayloadTooLarge);
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Json(
            new { error = "파일이 최대 업로드 크기를 초과했습니다." },
            statusCode: StatusCodes.Status413PayloadTooLarge);
    }
    catch (InvalidDataException)
    {
        return Results.BadRequest(new { error = "multipart 요청을 해석하지 못했습니다." });
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        return Results.Empty;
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
        SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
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
        UploadConflictException conflict =>
            Results.Json(new { error = "같은 이름의 파일이 이미 있습니다.", conflict = conflict.Name }, statusCode: StatusCodes.Status409Conflict),
        UploadTooLargeException or InvalidDataException =>
            Results.Json(new { error = "파일이 최대 업로드 크기를 초과했습니다." }, statusCode: StatusCodes.Status413PayloadTooLarge),
        SshNotConfiguredException notConfigured =>
            Results.Json(new { error = notConfigured.Message }, statusCode: StatusCodes.Status503ServiceUnavailable),
        RemoteFileException remote =>
            Results.Json(new { error = remote.Message }, statusCode: StatusCodes.Status502BadGateway),
        _ => Results.Json(new { error = "서버에서 요청을 처리하지 못했습니다." }, statusCode: StatusCodes.Status500InternalServerError),
    };

    public static string MessageFor(Exception exception) => exception switch
    {
        PathEscapeException or ArgumentException => "허용되지 않은 경로입니다.",
        UploadConflictException conflict => $"같은 이름의 파일이 이미 있습니다: {conflict.Name}",
        UploadTooLargeException => "파일이 최대 업로드 크기를 초과했습니다.",
        SshNotConfiguredException notConfigured => notConfigured.Message,
        RemoteFileException remote => remote.Message,
        _ => "서버에서 요청을 처리하지 못했습니다.",
    };
}

public partial class Program;
