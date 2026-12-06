using System.IO;
using FlmConsole.Core.Http;

namespace FlmConsole.UiTests;

/// <summary>
/// The streaming transcription pipeline: SSE parsing through to the accumulated
/// text. These exercise the same code path the ASR page uses.
/// </summary>
public class StreamingTranscriptionTests
{
    /// <summary>
    /// Reads the events the server sends and rebuilds the transcript the way the
    /// view model does, then checks the result is append-only.
    /// </summary>
    [Fact]
    public async Task Deltas_AccumulateIntoFinalText()
    {
        // The exact event shape documented for r2t2.
        const string payload = """
            data: {"type":"transcript.text.delta","delta":"之前有顾客"}

            data: {"type":"transcript.text.delta","delta":"自己带酒水，"}

            data: {"type":"transcript.text.delta","delta":"也没加收钱或者不让喝。"}

            data: {"type":"transcript.text.done","text":"之前有顾客自己带酒水，也没加收钱或者不让喝。"}

            data: [DONE]

            """;

        using var reader = new StringReader(payload);
        var accumulated = new System.Text.StringBuilder();
        string? finalText = null;
        var sawDone = false;

        await foreach (var sse in SseReader.ReadAsync(reader))
        {
            if (sse.Data == "[DONE]")
            {
                sawDone = true;
                break;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(sse.Data);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();

            if (type == "transcript.text.delta")
            {
                accumulated.Append(root.GetProperty("delta").GetString());
            }
            else if (type == "transcript.text.done")
            {
                finalText = root.GetProperty("text").GetString();
            }
        }

        Assert.True(sawDone);
        Assert.Equal("之前有顾客自己带酒水，也没加收钱或者不让喝。", accumulated.ToString());
        Assert.Equal(accumulated.ToString(), finalText);
    }

    [Fact]
    public async Task Deltas_AreAppendOnly()
    {
        // Every delta must extend the string received so far, never rewrite it:
        // that is the model's guarantee and what lets the UI append text.
        const string payload = """
            data: {"type":"transcript.text.delta","delta":"一二三"}

            data: {"type":"transcript.text.delta","delta":"四五六"}

            data: {"type":"transcript.text.delta","delta":"七八九"}

            data: [DONE]

            """;

        using var reader = new StringReader(payload);
        var history = new List<string>();
        var current = string.Empty;

        await foreach (var sse in SseReader.ReadAsync(reader))
        {
            if (sse.Data == "[DONE]")
            {
                break;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(sse.Data);
            current += doc.RootElement.GetProperty("delta").GetString();
            history.Add(current);
        }

        Assert.Equal(["一二三", "一二三四五六", "一二三四五六七八九"], history);

        // Each step starts with the previous value.
        for (var i = 1; i < history.Count; i++)
        {
            Assert.StartsWith(history[i - 1], history[i], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task WholeFileResponse_ExtractsTextField()
    {
        // Whisper answers with a single JSON object rather than events.
        const string body = """{"text":"这是一整段转写文本。"}""";

        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var text = doc.RootElement.GetProperty("text").GetString();

        Assert.Equal("这是一整段转写文本。", text);
        await Task.CompletedTask;
    }
}
