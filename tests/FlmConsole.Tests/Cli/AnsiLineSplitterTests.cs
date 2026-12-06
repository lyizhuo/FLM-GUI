using FlmConsole.Core.Cli;

namespace FlmConsole.Tests.Cli;

public class AnsiLineSplitterTests
{
    [Fact]
    public void Split_PlainText_ReturnsSingleLine()
    {
        var lines = AnsiLineSplitter.Split("[FLM] WebServer started on port 52625");

        var line = Assert.Single(lines);
        Assert.Equal("[FLM] WebServer started on port 52625", line.Text);
        Assert.False(line.IsProgress);
    }

    [Fact]
    public void Split_EmptyOrNull_ReturnsEmpty()
    {
        Assert.Empty(AnsiLineSplitter.Split(null));
        Assert.Empty(AnsiLineSplitter.Split(""));
        Assert.Empty(AnsiLineSplitter.Split("   "));
    }

    [Fact]
    public void Split_CarriageReturnRedraw_KeepsOnlyNewestSegment()
    {
        // What a redrawn progress line actually looks like on the wire.
        const string raw = "Downloading: 10.0%\r\x1b[KDownloading: 55.5%\r\x1b[KDownloading: 88.8%";

        var lines = AnsiLineSplitter.Split(raw);

        Assert.Equal(3, lines.Count);
        Assert.Equal("Downloading: 88.8%", lines[^1].Text);
        // Every earlier segment was overwritten, so it is progress too.
        Assert.All(lines, l => Assert.True(l.IsProgress));
    }

    [Fact]
    public void Split_StripsAnsiColourCodes()
    {
        const string raw = "\x1b[32m[FLM]\x1b[0m  Hash verified";

        var lines = AnsiLineSplitter.Split(raw);

        var line = Assert.Single(lines);
        Assert.Equal("[FLM]  Hash verified", line.Text);
    }

    [Fact]
    public void Split_MarksDownloadProgressLine()
    {
        var lines = AnsiLineSplitter.Split("[FLM]  Downloading: 42.3% (1298.4MB / 3072.0MB)");

        var line = Assert.Single(lines);
        Assert.True(line.IsProgress);
    }

    [Fact]
    public void Split_FileCountLine_IsNotProgress()
    {
        var lines = AnsiLineSplitter.Split("[FLM]  Downloading 3/8 files");

        var line = Assert.Single(lines);
        // A file-count update is a new statement, not a redraw of a percentage.
        Assert.False(line.IsProgress);
    }

    [Theory]
    [InlineData("\x1b[K", "")]
    [InlineData("\x1b[32;1mhello\x1b[0m", "hello")]
    [InlineData("no escapes", "no escapes")]
    [InlineData("\x1b[?25lhidden\x1b[?25h", "hidden")]
    public void StripAnsi_RemovesEscapeSequences(string input, string expected)
    {
        Assert.Equal(expected, AnsiLineSplitter.StripAnsi(input));
    }

    [Fact]
    public void StripAnsi_TrailingIncompleteEscape_DoesNotThrow()
    {
        var result = AnsiLineSplitter.StripAnsi("text\x1b[");

        Assert.Equal("text", result);
    }
}
