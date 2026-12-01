using System.Text;
using System.Text.Json;
using Xunit;

namespace SendToServer.Tests;

public sealed class SseTests
{
    [Fact]
    public async Task Events_PushListingAndLaterChangesWithoutNewRequest()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:PollIntervalMs"] = "500",
        });
        factory.Remote.SetEntries("/srv", FakeRemoteFileService.File("first.txt", "/srv"));
        using var client = factory.CreateClient();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var response = await client.GetAsync(
            "/api/events?path=/srv",
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);

        var first = await ReadEventDataAsync(reader, "listing", timeout.Token);
        Assert.Contains("first.txt", first);
        Assert.DoesNotContain("second.txt", first);

        factory.Remote.AddEntry("/srv", FakeRemoteFileService.File("second.txt", "/srv"));

        var second = await ReadEventDataAsync(reader, "listing", timeout.Token);
        Assert.Contains("second.txt", second);

        using var document = JsonDocument.Parse(second);
        Assert.Equal("/srv", document.RootElement.GetProperty("path").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task Events_ResendsListingAfterRecovery()
    {
        using var factory = new ViewerFactory(new Dictionary<string, string?>
        {
            ["Viewer:PollIntervalMs"] = "500",
        });
        factory.Remote.SetEntries("/srv", FakeRemoteFileService.File("first.txt", "/srv"));
        using var client = factory.CreateClient();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var response = await client.GetAsync(
            "/api/events?path=/srv",
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);

        var initial = await ReadEventDataAsync(reader, "listing", timeout.Token);
        Assert.Contains("first.txt", initial);

        factory.Remote.Failure = new SendToServer.Ssh.RemoteFileException("연결 실패");
        var error = await ReadEventDataAsync(reader, "stream-error", timeout.Token);
        Assert.Contains("연결 실패", error);

        factory.Remote.Failure = null;
        var recovered = await ReadEventDataAsync(reader, "listing", timeout.Token);
        Assert.Contains("first.txt", recovered);
    }

    [Fact]
    public async Task Events_InvalidPath_EmitsStreamError()
    {
        using var factory = new ViewerFactory();
        using var client = factory.CreateClient();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await client.GetAsync(
            "/api/events?path=/etc",
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);

        var data = await ReadEventDataAsync(reader, "stream-error", timeout.Token);
        using var document = JsonDocument.Parse(data);
        Assert.Contains("경로", document.RootElement.GetProperty("error").GetString());
    }

    private static async Task<string> ReadEventDataAsync(StreamReader reader, string eventName, CancellationToken cancellationToken)
    {
        var currentEvent = string.Empty;
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                throw new InvalidOperationException("SSE 스트림이 예상보다 먼저 끝났습니다.");
            }
            if (line.Length == 0)
            {
                currentEvent = string.Empty;
                continue;
            }
            if (line[0] == ':') continue;

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                currentEvent = line["event: ".Length..];
                continue;
            }

            if (line.StartsWith("data: ", StringComparison.Ordinal) && currentEvent == eventName)
            {
                return line["data: ".Length..];
            }
        }
    }
}
