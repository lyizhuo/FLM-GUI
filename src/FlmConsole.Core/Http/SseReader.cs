using System.Runtime.CompilerServices;

namespace FlmConsole.Core.Http;

/// <summary>
/// Reads <c>text/event-stream</c> bodies, one event at a time.
/// </summary>
/// <remarks>
/// FLM sends OpenAI-style events: a <c>data:</c> line per event, separated by
/// blank lines, ending with <c>data: [DONE]</c>. Multi-line <c>data</c> payloads
/// are joined with newlines as the SSE specification requires.
/// </remarks>
public static class SseReader
{
    public static async IAsyncEnumerable<SseEvent> ReadAsync(
        TextReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var eventName = string.Empty;
        var data = new System.Text.StringBuilder();
        var hasData = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            // A blank line terminates the current event.
            if (line.Length == 0)
            {
                if (hasData)
                {
                    yield return new SseEvent(eventName, data.ToString());
                    data.Clear();
                    hasData = false;
                    eventName = string.Empty;
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var payload = line.Length > 5 ? line[5..] : string.Empty;
                if (payload.StartsWith(' '))
                {
                    payload = payload[1..];
                }

                if (hasData)
                {
                    data.Append('\n');
                }

                data.Append(payload);
                hasData = true;
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line.Length > 6 ? line[6..].Trim() : string.Empty;
            }

            // Ignore comments (":" prefixed) and other fields such as id/retry.
        }

        // Flush a trailing event when the stream ends without a blank line.
        if (hasData)
        {
            yield return new SseEvent(eventName, data.ToString());
        }
    }
}
