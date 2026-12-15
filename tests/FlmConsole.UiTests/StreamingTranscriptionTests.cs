using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using FlmConsole.Core.Http;

namespace FlmConsole.UiTests;

/// <summary>
/// The streaming transcription pipeline driven through the real
/// <see cref="FlmServerClient"/> mapping and a canned HTTP response. The
/// previous version re-implemented the SSE parsing inside the test, so it
/// passed even when the production mapping was broken.
/// </summary>
public class StreamingTranscriptionTests
{
    [Fact]
    public async Task Streaming_Response_MapsDeltasDoneAndCompletion()
    {
        const string payload = """
            data: {"type":"transcript.text.delta","delta":"之前有顾客"}

            data: {"type":"transcript.text.delta","delta":"自己带酒水，"}

            data: {"type":"transcript.text.delta","delta":"也没加收钱或者不让喝。"}

            data: {"type":"transcript.text.done","text":"之前有顾客自己带酒水，也没加收钱或者不让喝。"}

            data: [DONE]

            """;

        var handler = new StubHttpHandler(HttpStatusCode.OK, payload, "text/event-stream");
        var client = new FlmServerClient(new HttpClient(handler));
        var chunks = new List<TranscriptionChunk>();

        await WithTempAudioAsync(async file =>
        {
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = file,
                Model = "r2t2:1.7b",
                ResponseFormat = "json",
                Stream = true,
            }))
            {
                chunks.Add(chunk);
            }
        });

        var deltas = chunks.Where(c => c.Kind == TranscriptionChunkKind.Delta)
            .Select(c => c.Text)
            .ToList();
        Assert.Equal(["之前有顾客", "自己带酒水，", "也没加收钱或者不让喝。"], deltas);

        var final = Assert.Single(chunks, c => c.Kind == TranscriptionChunkKind.Final);
        Assert.Equal("之前有顾客自己带酒水，也没加收钱或者不让喝。", final.Text);
        Assert.Null(final.RawText);
        Assert.Contains(chunks, c => c.Kind == TranscriptionChunkKind.Completed);
        Assert.DoesNotContain(chunks, c => c.Kind == TranscriptionChunkKind.Error);
    }

    [Fact]
    public async Task WholeFileJson_ExtractsDisplayTextAndKeepsRawResponse()
    {
        const string body = """{"text":"这是一整段转写文本。","segments":[{"id":0,"start":0.0,"end":1.5}]}""";
        var handler = new StubHttpHandler(HttpStatusCode.OK, body, "application/json");
        var client = new FlmServerClient(new HttpClient(handler));
        var chunks = new List<TranscriptionChunk>();

        await WithTempAudioAsync(async file =>
        {
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = file,
                Model = "whisper-v3:turbo",
                ResponseFormat = "json",
                Stream = false,
            }))
            {
                chunks.Add(chunk);
            }
        });

        var final = Assert.Single(chunks);
        Assert.Equal(TranscriptionChunkKind.Final, final.Kind);
        Assert.Equal("这是一整段转写文本。", final.Text);
        Assert.Equal(body, final.RawText);
    }

    [Fact]
    public async Task WholeFileText_ReturnsRawBodyWithoutJsonParsing()
    {
        const string body = "这是纯文本转写结果。";
        var handler = new StubHttpHandler(HttpStatusCode.OK, body, "text/plain");
        var client = new FlmServerClient(new HttpClient(handler));
        var chunks = new List<TranscriptionChunk>();

        await WithTempAudioAsync(async file =>
        {
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = file,
                Model = "whisper-v3:turbo",
                ResponseFormat = "text",
                Stream = false,
            }))
            {
                chunks.Add(chunk);
            }
        });

        var final = Assert.Single(chunks);
        Assert.Equal(TranscriptionChunkKind.Final, final.Kind);
        Assert.Equal(body, final.Text);
        Assert.Null(final.RawText);
    }

    [Fact]
    public async Task ErrorResponse_YieldsErrorChunkWithServerMessage()
    {
        const string body = """{"error":{"message":"model not loaded","param":"model"}}""";
        var handler = new StubHttpHandler(HttpStatusCode.BadRequest, body, "application/json");
        var client = new FlmServerClient(new HttpClient(handler));
        var chunks = new List<TranscriptionChunk>();

        await WithTempAudioAsync(async file =>
        {
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = file,
                Model = "missing:1b",
                ResponseFormat = "json",
                Stream = false,
            }))
            {
                chunks.Add(chunk);
            }
        });

        var error = Assert.Single(chunks);
        Assert.Equal(TranscriptionChunkKind.Error, error.Kind);
        Assert.Contains("model not loaded", error.Text);
        Assert.Contains("model", error.Text);
    }

    private static async Task WithTempAudioAsync(Func<string, Task> action)
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-sse-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(path, new byte[64]);
        try
        {
            await action(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class StubHttpHandler(HttpStatusCode status, string body, string mediaType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType),
            });
    }
}
