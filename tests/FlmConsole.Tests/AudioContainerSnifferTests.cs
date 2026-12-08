using System.Text;
using FlmConsole.Core.Audio;

namespace FlmConsole.Tests;

/// <summary>
/// The sniffer has to agree with FastFlowLM's own decoder about which files
/// are readable: a false "supported" sends an unreadable file to the server,
/// and a false "needs conversion" leaves a needless temp file behind.
/// </summary>
public class AudioContainerSnifferTests
{
    [Fact]
    public void Detect_RecognisesRiffWave()
    {
        Assert.Equal(AudioContainer.Wave, Detect(Bytes("RIFF", new byte[4], "WAVE")));
    }

    [Fact]
    public void Detect_RecognisesRf64AndBw64()
    {
        Assert.Equal(AudioContainer.Wave, Detect(Bytes("RF64", new byte[4], "WAVE")));
        Assert.Equal(AudioContainer.Wave, Detect(Bytes("BW64", new byte[4], "WAVE")));
    }

    [Fact]
    public void Detect_RecognisesWave64Guid()
    {
        Assert.Equal(AudioContainer.Wave, Detect(
        [
            0x72, 0x69, 0x66, 0x66, 0x2E, 0x91, 0xCF, 0x11,
            0xA5, 0xD6, 0x28, 0xDB, 0x04, 0xC1, 0x00, 0x00,
        ]));
    }

    [Fact]
    public void Detect_RecognisesAiff()
    {
        Assert.Equal(AudioContainer.Aiff, Detect(Bytes("FORM", new byte[4], "AIFF")));
        Assert.Equal(AudioContainer.Aiff, Detect(Bytes("FORM", new byte[4], "AIFC")));
    }

    [Fact]
    public void Detect_RejectsRiffThatIsNotWave()
    {
        // An AVI also starts with RIFF; the server does not open it.
        Assert.Equal(AudioContainer.Unknown, Detect(Bytes("RIFF", new byte[4], "AVI ")));
    }

    [Fact]
    public void Detect_RecognisesFlac()
    {
        Assert.Equal(AudioContainer.Flac, Detect(Bytes("fLaC", 0x80, 0x00, 0x00, 0x22)));
    }

    [Fact]
    public void Detect_RecognisesOgg()
    {
        Assert.Equal(AudioContainer.Ogg, Detect(Bytes("OggS", 0x00)));
    }

    [Fact]
    public void Detect_RecognisesMatroska()
    {
        Assert.Equal(AudioContainer.Matroska, Detect([0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81]));
    }

    [Fact]
    public void Detect_RecognisesIsoBaseMedia()
    {
        // size (4 bytes) + ftyp; this is what m4a, mp4, mov and 3gp share.
        Assert.Equal(AudioContainer.Mp4, Detect(Bytes(new byte[] { 0x00, 0x00, 0x00, 0x20 }, "ftyp", "M4A ")));
    }

    [Fact]
    public void Detect_RecognisesAsf()
    {
        Assert.Equal(AudioContainer.Asf, Detect(
        [
            0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11,
            0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C,
        ]));
    }

    [Fact]
    public void Detect_RecognisesAmr()
    {
        Assert.Equal(AudioContainer.Amr, Detect(Bytes("#!AMR\n", 0x00)));
        Assert.Equal(AudioContainer.Amr, Detect(Bytes("#!AMR-WB\n", 0x00)));
    }

    [Fact]
    public void Detect_RecognisesCaf()
    {
        Assert.Equal(AudioContainer.Caf, Detect(Bytes("caff", 0x00, 0x01)));
    }

    [Fact]
    public void Detect_RecognisesAdtsAac()
    {
        // 0xFF 0xF1: layer bits 00, which is an ADTS header and not MPEG audio.
        Assert.Equal(AudioContainer.AdtsAac, Detect([0xFF, 0xF1, 0x50, 0x80, 0x00, 0x1F, 0xFC]));
        Assert.Equal(AudioContainer.AdtsAac, Detect([0xFF, 0xF9, 0x50, 0x80, 0x00, 0x1F, 0xFC]));
    }

    [Fact]
    public void Detect_RecognisesMp3()
    {
        // 0xFF 0xFB: MPEG-1 Layer III; 0xFF 0xF3: MPEG-2 Layer III.
        Assert.Equal(AudioContainer.Mp3, Detect([0xFF, 0xFB, 0x90, 0x00]));
        Assert.Equal(AudioContainer.Mp3, Detect([0xFF, 0xF3, 0x90, 0x00]));
    }

    [Fact]
    public void Detect_LooksPastAnId3Tag()
    {
        var tag = Id3Tag(payloadLength: 20);

        Assert.Equal(AudioContainer.Mp3, Detect(Bytes(tag, new byte[] { 0xFF, 0xFB })));
        Assert.Equal(AudioContainer.Flac, Detect(Bytes(tag, "fLaC")));
        Assert.Equal(AudioContainer.Mp3, Detect(Bytes(tag, 0x00)));
    }

    [Fact]
    public void Detect_ReturnsUnknownForGarbage()
    {
        Assert.Equal(AudioContainer.Unknown, AudioContainerSniffer.Detect(ReadOnlySpan<byte>.Empty));
        Assert.Equal(AudioContainer.Unknown, Detect([0x00, 0x01, 0x02, 0x03, 0x04, 0x05]));
    }

    [Fact]
    public void Detect_UsesContentNotExtension()
    {
        // The server sniffs bytes, so a renamed file must be classified as what
        // it really is rather than by its suffix.
        var path = Path.Combine(Path.GetTempPath(), $"flm-sniff-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, Bytes(new byte[] { 0x00, 0x00, 0x00, 0x20 }, "ftyp", "M4A "));

        try
        {
            Assert.Equal(AudioContainer.Mp4, AudioContainerSniffer.Detect(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(AudioContainer.Wave, true)]
    [InlineData(AudioContainer.Aiff, true)]
    [InlineData(AudioContainer.Flac, true)]
    [InlineData(AudioContainer.Mp3, true)]
    [InlineData(AudioContainer.Ogg, true)]
    [InlineData(AudioContainer.Matroska, true)]
    [InlineData(AudioContainer.Mp4, false)]
    [InlineData(AudioContainer.AdtsAac, false)]
    [InlineData(AudioContainer.Asf, false)]
    [InlineData(AudioContainer.Amr, false)]
    [InlineData(AudioContainer.Caf, false)]
    [InlineData(AudioContainer.Unknown, false)]
    public void IsDecodedByFlm_MatchesDecoder(AudioContainer container, bool expected)
    {
        Assert.Equal(expected, container.IsDecodedByFlm());
    }

    private static AudioContainer Detect(params byte[] header) =>
        AudioContainerSniffer.Detect(header);

    /// <summary>Builds a header out of ASCII runs, single bytes and byte arrays.</summary>
    private static byte[] Bytes(params object[] parts)
    {
        var bytes = new List<byte>();
        foreach (var part in parts)
        {
            switch (part)
            {
                case string ascii:
                    bytes.AddRange(Ascii(ascii));
                    break;
                case byte value:
                    bytes.Add(value);
                    break;
                case int value when value is >= 0 and <= 255:
                    // Numeric literals smaller than 256 are ints in C#.
                    bytes.Add((byte)value);
                    break;
                case byte[] block:
                    bytes.AddRange(block);
                    break;
                default:
                    throw new ArgumentException($"Unexpected header part: {part.GetType()}", nameof(parts));
            }
        }

        return bytes.ToArray();
    }

    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);

    /// <summary>An ID3v2.4 tag whose syncsafe size says "payloadLength".</summary>
    private static byte[] Id3Tag(int payloadLength)
    {
        var tag = new byte[10 + payloadLength];
        Ascii("ID3").CopyTo(tag, 0);
        tag[3] = 0x04; // version 2.4
        tag[6] = (byte)((payloadLength >> 21) & 0x7F);
        tag[7] = (byte)((payloadLength >> 14) & 0x7F);
        tag[8] = (byte)((payloadLength >> 7) & 0x7F);
        tag[9] = (byte)(payloadLength & 0x7F);
        return tag;
    }
}

