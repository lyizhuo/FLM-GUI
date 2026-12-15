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

    [Theory]
    [InlineData("\u0001vorbis")]
    [InlineData("OpusHead")]
    [InlineData("\u007fFLAC")]
    public void Detect_RecognisesOggWithSupportedCodecs(string codecMagic)
    {
        // FLM's decode_ogg accepts Vorbis, Opus and Ogg-FLAC only.
        Assert.Equal(AudioContainer.Ogg, Detect(OggPage(Concat(Ascii(codecMagic), new byte[16]))));
    }

    [Fact]
    public void Detect_RejectsOggWithUnsupportedOrIncompleteCodec()
    {
        // Speex is a valid Ogg codec that FLM does not decode.
        Assert.Equal(
            AudioContainer.OggUnsupported,
            Detect(OggPage(Concat(Ascii("Speex   "), new byte[16]))));

        // A header without a complete first page cannot be claimed as supported.
        Assert.Equal(AudioContainer.OggUnsupported, Detect(Bytes("OggS", 0x00)));

        // So is a page whose first packet is too short to carry a codec header.
        Assert.Equal(AudioContainer.OggUnsupported, Detect(OggPage([0x01, 0x76])));
    }

    [Fact]
    public void Detect_RecognisesMatroskaWithOpusAudioTrack()
    {
        Assert.Equal(AudioContainer.Matroska, Detect(Matroska((2, "A_OPUS"))));

        // A video track before the audio track is fine: FLM uses the first
        // track of type 2.
        Assert.Equal(
            AudioContainer.Matroska,
            Detect(Matroska((1, "V_VP9"), (2, "A_OPUS"))));

        // Unknown-size Tracks ends at the next segment-level element (Cluster).
        Assert.Equal(
            AudioContainer.Matroska,
            Detect(MatroskaWithUnknownSizeTracks("A_OPUS")));
    }

    [Fact]
    public void Detect_RejectsMatroskaWithoutOpusAudioTrack()
    {
        Assert.Equal(AudioContainer.MatroskaUnsupported, Detect(Matroska((2, "A_AAC"))));
        Assert.Equal(AudioContainer.MatroskaUnsupported, Detect(Matroska((2, "A_VORBIS"))));

        // FLM decodes the first audio track only, so a second Opus track behind
        // an AAC one is still rejected by the server.
        Assert.Equal(
            AudioContainer.MatroskaUnsupported,
            Detect(Matroska((2, "A_AAC"), (2, "A_OPUS"))));

        // No audio track at all.
        Assert.Equal(AudioContainer.MatroskaUnsupported, Detect(Matroska((1, "V_VP9"))));

        // An unknown-size Tracks element ends at the next segment-level
        // element; audio tracks inside a Cluster must not be mistaken for it.
        Assert.Equal(
            AudioContainer.MatroskaUnsupported,
            Detect(MatroskaWithAudioTrackAfterCluster()));

        // Truncated EBML header is not claimed as supported.
        Assert.Equal(
            AudioContainer.MatroskaUnsupported,
            Detect([0x1A, 0x45, 0xDF, 0xA3]));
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

        // A tag with no payload at all is still handed to dr_mp3 by FLM.
        Assert.Equal(AudioContainer.Mp3, Detect(tag));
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

    [Fact]
    public void Detect_LooksPastId3TagLargerThanHeaderWindow()
    {
        // The tag ends well past the 64 KB window. A SHA-style reader that
        // clamped the offset to the window end would misreport these as MP3.
        var tag = Id3Tag(payloadLength: AudioContainerSniffer.HeaderBytes + 1024);

        AssertFileDetects(Bytes(tag, "fLaC", 0x80, 0x00), AudioContainer.Flac);
        AssertFileDetects(Bytes(tag, 0xFF, 0xFB, 0x90), AudioContainer.Mp3);
        AssertFileDetects(Bytes(tag, 0xFF, 0xF1, 0x50, 0x80), AudioContainer.AdtsAac);
    }

    [Fact]
    public void Detect_SeesPayloadStartingAtTheEndOfTheWindow()
    {
        // The tag fills the window exactly, so the payload behind it is only
        // visible by seeking.
        var tag = Id3Tag(payloadLength: AudioContainerSniffer.HeaderBytes - 10);

        Assert.Equal(AudioContainerSniffer.HeaderBytes, tag.Length);
        AssertFileDetects(Bytes(tag, "fLaC"), AudioContainer.Flac);
    }

    [Fact]
    public void Detect_StreamSeekToPayloadBehindLargeId3Tag()
    {
        var tag = Id3Tag(payloadLength: AudioContainerSniffer.HeaderBytes + 512);
        using var stream = new MemoryStream(Bytes(tag, "fLaC"));

        Assert.Equal(AudioContainer.Flac, AudioContainerSniffer.Detect(stream));
    }

    [Fact]
    public void Detect_StreamWithoutSeekFallsBackToTheWindow()
    {
        // No seek means the payload cannot be inspected; keep the historical
        // "ID3 means MPEG audio" classification rather than throwing.
        var tag = Id3Tag(payloadLength: AudioContainerSniffer.HeaderBytes + 512);
        using var inner = new MemoryStream(Bytes(tag, "fLaC"));
        using var stream = new NonSeekableStream(inner);

        Assert.Equal(AudioContainer.Mp3, AudioContainerSniffer.Detect(stream));
    }

    [Fact]
    public void Detect_TruncatedHeadersNeverThrow()
    {
        var samples = new[]
        {
            Bytes("RIFF", new byte[4], "WAVE"),
            Bytes("FORM", new byte[4], "AIFF"),
            Bytes("fLaC", 0x80, 0x00, 0x00, 0x22),
            Bytes(new byte[] { 0x00, 0x00, 0x00, 0x20 }, "ftyp", "M4A "),
            Bytes("#!AMR\n", 0x00),
            OggPage(Concat(Ascii("OpusHead"), new byte[16])),
            Matroska((2, "A_OPUS")),
            Id3Tag(payloadLength: 40),
        };

        foreach (var sample in samples)
        {
            for (var length = 0; length <= sample.Length; length++)
            {
                var slice = sample.AsSpan(0, length).ToArray();
                var exception = Record.Exception(() => { _ = AudioContainerSniffer.Detect(slice); });
                Assert.Null(exception);
            }
        }
    }

    [Theory]
    [InlineData(AudioContainer.Wave, true)]
    [InlineData(AudioContainer.Aiff, true)]
    [InlineData(AudioContainer.Flac, true)]
    [InlineData(AudioContainer.Mp3, true)]
    [InlineData(AudioContainer.Ogg, true)]
    [InlineData(AudioContainer.Matroska, true)]
    [InlineData(AudioContainer.OggUnsupported, false)]
    [InlineData(AudioContainer.MatroskaUnsupported, false)]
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

    private static void AssertFileDetects(byte[] data, AudioContainer expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-sniff-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, data);
        try
        {
            Assert.Equal(expected, AudioContainerSniffer.Detect(path));
        }
        finally
        {
            File.Delete(path);
        }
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

    private static byte[] Concat(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        first.CopyTo(result, 0);
        second.CopyTo(result, first.Length);
        return result;
    }

    /// <summary>
    /// An ID3v2.4 tag whose syncsafe size says "payloadLength".
    /// </summary>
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

    /// <summary>A minimal Ogg page whose first packet is the given bytes.</summary>
    private static byte[] OggPage(byte[] firstPacket)
    {
        var lacing = new List<byte>();
        var remaining = firstPacket.Length;
        while (remaining >= 255)
        {
            lacing.Add(255);
            remaining -= 255;
        }

        lacing.Add((byte)remaining);

        var page = new List<byte>();
        page.AddRange(Ascii("OggS"));
        page.Add(0); // stream structure version
        page.Add(0x02); // beginning of stream
        page.AddRange(new byte[8]); // granule position
        page.AddRange(new byte[] { 1, 0, 0, 0 }); // bitstream serial
        page.AddRange(new byte[4]); // page sequence number
        page.AddRange(new byte[4]); // checksum
        page.Add((byte)lacing.Count);
        page.AddRange(lacing);
        page.AddRange(firstPacket);
        return page.ToArray();
    }

    /// <summary>
    /// A minimal Matroska file: EBML header, unknown-size Segment, known-size
    /// Tracks holding one TrackEntry per track.
    /// </summary>
    private static byte[] Matroska(params (int TrackType, string CodecId)[] tracks)
    {
        var entries = new List<byte>();
        foreach (var (trackType, codecId) in tracks)
        {
            entries.AddRange(TrackEntry(trackType, codecId));
        }

        var file = new List<byte>();
        file.AddRange(EbmlHeader());
        file.AddRange([0x18, 0x53, 0x80, 0x67]); // Segment
        file.AddRange(UnknownSize());
        file.AddRange([0x16, 0x54, 0xAE, 0x6B]); // Tracks
        file.AddRange(Vint(entries.Count));
        file.AddRange(entries);
        return file.ToArray();
    }

    private static byte[] MatroskaWithUnknownSizeTracks(string codecId)
    {
        var file = new List<byte>();
        file.AddRange(EbmlHeader());
        file.AddRange([0x18, 0x53, 0x80, 0x67]); // Segment
        file.AddRange(UnknownSize());
        file.AddRange([0x16, 0x54, 0xAE, 0x6B]); // Tracks
        file.AddRange(UnknownSize());
        file.AddRange(TrackEntry(2, codecId));
        return file.ToArray();
    }

    private static byte[] MatroskaWithAudioTrackAfterCluster()
    {
        var file = new List<byte>();
        file.AddRange(EbmlHeader());
        file.AddRange([0x18, 0x53, 0x80, 0x67]); // Segment
        file.AddRange(UnknownSize());
        file.AddRange([0x16, 0x54, 0xAE, 0x6B]); // Tracks (unknown size)
        file.AddRange(UnknownSize());
        file.AddRange(TrackEntry(1, "V_VP9")); // video only
        file.AddRange([0x1F, 0x43, 0xB6, 0x75]); // Cluster
        file.AddRange(UnknownSize());
        file.AddRange(TrackEntry(2, "A_OPUS")); // bytes inside the Cluster
        return file.ToArray();
    }

    private static byte[] TrackEntry(int trackType, string codecId)
    {
        var codec = Ascii(codecId);
        var entry = new List<byte>();
        entry.AddRange([0x83, 0x81, (byte)trackType]); // TrackType
        entry.Add(0x86); // CodecID
        entry.AddRange(Vint(codec.Length));
        entry.AddRange(codec);

        var element = new List<byte> { 0xAE }; // TrackEntry
        element.AddRange(Vint(entry.Count));
        element.AddRange(entry);
        return element.ToArray();
    }

    private static byte[] EbmlHeader() => [0x1A, 0x45, 0xDF, 0xA3, 0x84, 0x00, 0x00, 0x00, 0x00];

    private static byte[] UnknownSize() => [0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>EBML variable-size size field for values that are not "unknown".</summary>
    private static byte[] Vint(int value)
    {
        if (value < 0x7F)
        {
            return [(byte)(0x80 | value)];
        }

        if (value < 0x3FFF)
        {
            return [(byte)(0x40 | (value >> 8)), (byte)(value & 0xFF)];
        }

        return [(byte)(0x20 | (value >> 16)), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF)];
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
