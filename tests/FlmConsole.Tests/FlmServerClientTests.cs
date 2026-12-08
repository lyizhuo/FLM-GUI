using System.Net;
using System.Net.Http;
using FlmConsole.Core.Http;

namespace FlmConsole.Tests;

/// <summary>
/// The server client is reconfigured when the user picks a different port.
/// HttpClient's BaseAddress/Timeout cannot be changed after the first request,
/// so the client must use absolute request URIs instead.
/// </summary>
public class FlmServerClientTests
{
    [Fact]
    public async Task Reconfigure_SwitchesPortAfterARequest()
    {
        var handler = new RecordingHandler("""{"version":"1.0.14"}""");
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        Assert.Equal("1.0.14", await client.GetVersionAsync());

        client.Reconfigure(new FlmServerOptions { Host = "127.0.0.1", Port = 52626 });
        Assert.Equal("1.0.14", await client.GetVersionAsync());

        Assert.Equal(2, handler.Uris.Count);
        Assert.Equal(52625, handler.Uris[0].Port);
        Assert.Equal(52626, handler.Uris[1].Port);
    }

    [Fact]
    public async Task Transcription_UsesTheUnboundedClient()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-client-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(path, new byte[] { 0x52, 0x49, 0x46, 0x46 });

        var regular = new CountingHandler("""{"text":"regular"}""");
        var unlimited = new CountingHandler("""{"text":"unlimited"}""", delay: TimeSpan.FromMilliseconds(250));
        // The regular client would abort this delay; the transcription client
        // must not, or a long Whisper job would look like a user cancel.
        using var regularHttp = new HttpClient(regular) { Timeout = TimeSpan.FromMilliseconds(50) };
        using var unlimitedHttp = new HttpClient(unlimited) { Timeout = Timeout.InfiniteTimeSpan };

        try
        {
            var client = new FlmServerClient(regularHttp, unlimitedHttp);
            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "whisper:1.5b",
            }))
            {
                chunks.Add(chunk);
            }

            Assert.Equal(0, regular.Calls);
            Assert.Equal(1, unlimited.Calls);
            Assert.Contains(chunks, c => c.Kind == TranscriptionChunkKind.Final && c.Text == "unlimited");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class CountingHandler(string responseBody, TimeSpan? delay = null) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (delay is { } wait)
            {
                await Task.Delay(wait, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class RecordingHandler(string responseBody) : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
