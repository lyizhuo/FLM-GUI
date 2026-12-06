using FlmConsole.Core.Http;

namespace FlmConsole.Tests.Http;

public class SseReaderTests
{
    private static async Task<List<SseEvent>> ReadAllAsync(string payload)
    {
        using var reader = new StringReader(payload);
        var events = new List<SseEvent>();

        await foreach (var evt in SseReader.ReadAsync(reader))
        {
            events.Add(evt);
        }

        return events;
    }

    [Fact]
    public async Task ReadAsync_SingleEvent_ReturnsData()
    {
        var events = await ReadAllAsync("data: hello\n\n");

        var evt = Assert.Single(events);
        Assert.Equal("hello", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_OpenAiStyleDeltas_ParsesEachEvent()
    {
        const string payload = """
            data: {"type":"transcript.text.delta","delta":"你好"}

            data: {"type":"transcript.text.delta","delta":"世界"}

            data: [DONE]

            """;

        var events = await ReadAllAsync(payload);

        Assert.Equal(3, events.Count);
        Assert.Equal("""{"type":"transcript.text.delta","delta":"你好"}""", events[0].Data);
        Assert.Equal("[DONE]", events[2].Data);
    }

    [Fact]
    public async Task ReadAsync_MultiLineData_JoinsWithNewline()
    {
        // The SSE spec joins consecutive data lines with '\n'.
        const string payload = "data: line one\ndata: line two\n\n";

        var events = await ReadAllAsync(payload);

        var evt = Assert.Single(events);
        Assert.Equal("line one\nline two", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_IgnoresCommentsAndOtherFields()
    {
        const string payload = """
            : this is a comment
            id: 42
            retry: 1000
            data: actual payload

            """;

        var events = await ReadAllAsync(payload);

        var evt = Assert.Single(events);
        Assert.Equal("actual payload", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_ReadsEventName()
    {
        const string payload = "event: delta\ndata: x\n\n";

        var events = await ReadAllAsync(payload);

        var evt = Assert.Single(events);
        Assert.Equal("delta", evt.Event);
        Assert.Equal("x", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_TrailingEventWithoutBlankLine_IsFlushed()
    {
        var events = await ReadAllAsync("data: last");

        var evt = Assert.Single(events);
        Assert.Equal("last", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_HandlesCrLfLineEndings()
    {
        var events = await ReadAllAsync("data: value\r\n\r\n");

        var evt = Assert.Single(events);
        Assert.Equal("value", evt.Data);
    }

    [Fact]
    public async Task ReadAsync_EmptyStream_ReturnsNothing()
    {
        Assert.Empty(await ReadAllAsync(""));
    }

    [Fact]
    public async Task ReadAsync_DataWithoutValue_ProducesEmptyString()
    {
        var events = await ReadAllAsync("data:\n\n");

        var evt = Assert.Single(events);
        Assert.Equal(string.Empty, evt.Data);
    }
}
