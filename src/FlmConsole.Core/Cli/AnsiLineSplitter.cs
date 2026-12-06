using System.Text;

namespace FlmConsole.Core.Cli;

/// <summary>
/// Turns FLM's console output into clean lines.
/// </summary>
/// <remarks>
/// <para>
/// <c>flm pull</c> redraws its progress on one console line with
/// <c>\r\033[K</c> roughly once a second:
/// </para>
/// <code>
/// [FLM]  Downloading: 42.3% (1298.4MB / 3072.0MB)
/// </code>
/// <para>
/// .NET's <c>OutputDataReceived</c> splits on '\n' only, so a redraw arrives as
/// one long line containing several <c>\r</c> segments. This splitter keeps only
/// the last segment of such a line (the newest progress reading) and flags it as
/// progress so the UI can replace rather than append.
/// </para>
/// <para>
/// ANSI escape sequences (colours and the <c>erase line</c> code) are stripped
/// because they would otherwise render as garbage in a WPF text control.
/// </para>
/// </remarks>
public static class AnsiLineSplitter
{
    private const char Escape = '\u001b';
    private const char CarriageReturn = '\r';

    /// <summary>
    /// Splits one raw output chunk into displayable lines.
    /// </summary>
    public static IReadOnlyList<FlmOutputLine> Split(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        var segments = raw.Split(CarriageReturn);
        var results = new List<FlmOutputLine>(segments.Length);

        for (var i = 0; i < segments.Length; i++)
        {
            var text = StripAnsi(segments[i]).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            // A segment from a carriage-return redraw is a progress update when it
            // is not the last segment (it was overwritten) or it looks like one.
            var isRedrawSegment = i < segments.Length - 1;
            results.Add(new FlmOutputLine(text, isRedrawSegment || LooksLikeProgress(text)));
        }

        return results;
    }

    /// <summary>
    /// Removes escape sequences such as <c>\x1b[K</c>, <c>\x1b[32;1m</c> and
    /// <c>\x1b[?25l</c>.
    /// </summary>
    public static string StripAnsi(string input)
    {
        if (input.IndexOf(Escape) < 0)
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c != Escape)
            {
                sb.Append(c);
                continue;
            }

            i++;
            if (i >= input.Length)
            {
                break;
            }

            // CSI: ESC '[' then parameter bytes (0x30-0x3F), intermediate bytes
            // (0x20-0x2F), and a final byte (0x40-0x7E), which is consumed too.
            if (input[i] == '[')
            {
                i++;
                while (i < input.Length && input[i] is >= '\u0030' and <= '\u003F')
                {
                    i++;
                }

                while (i < input.Length && input[i] is >= '\u0020' and <= '\u002F')
                {
                    i++;
                }

                if (i < input.Length && input[i] is >= '\u0040' and <= '\u007E')
                {
                    // Final byte consumed by the loop increment.
                    continue;
                }

                // Malformed or truncated sequence: stop at the last consumed byte.
                i--;
                continue;
            }

            // Any other two-byte escape (e.g. ESC 'c' reset): drop the next char.
        }

        return sb.ToString();
    }

    private static bool LooksLikeProgress(string text) =>
        text.Contains("Downloading:", StringComparison.Ordinal);
}
