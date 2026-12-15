namespace FlmConsole.Core.Audio;

/// <summary>
/// Reads the first bytes of an audio file and names its container.
/// </summary>
/// <remarks>
/// The rules mirror FastFlowLM's own sniffing in
/// <c>src/common/audio/audio_decoder.cpp</c>, including the codec checks its
/// Ogg and Matroska decoders apply before decoding. A file classified as
/// <see cref="AudioContainer"/>-supported is accepted by the server; one
/// classified as <see cref="AudioContainer.OggUnsupported"/> or
/// <see cref="AudioContainer.MatroskaUnsupported"/> carries a codec FLM cannot
/// decode and has to be converted first. Detection is by content: renaming an
/// m4a to .wav does not change the result.
/// </remarks>
public static class AudioContainerSniffer
{
    /// <summary>Bytes read from the start of a file; enough for every header we check.</summary>
    public const int HeaderBytes = 64 * 1024;

    // W64 is RIFF-shaped but starts with a GUID instead of the ASCII "riff".
    private static readonly byte[] Wave64Magic =
    [
        0x72, 0x69, 0x66, 0x66, 0x2E, 0x91, 0xCF, 0x11,
        0xA5, 0xD6, 0x28, 0xDB, 0x04, 0xC1, 0x00, 0x00,
    ];

    // ASF header object GUID; WMA files start with it.
    private static readonly byte[] AsfMagic =
    [
        0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11,
        0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C,
    ];

    private static readonly byte[] EbmlMagic = [0x1A, 0x45, 0xDF, 0xA3];

    /// <summary>Classifies a file by opening it and reading its header.</summary>
    /// <exception cref="IOException">The file cannot be opened or read.</exception>
    public static AudioContainer Detect(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096, FileOptions.SequentialScan);

        return Detect(stream);
    }

    /// <summary>
    /// Classifies a stream from its current position. The stream is read to the
    /// end of the header window or its end, whichever comes first, and is not
    /// rewound. A seekable stream is additionally seeked past a leading ID3v2
    /// tag that reaches beyond the header window, so the payload behind it is
    /// classified the way FastFlowLM's whole-file sniff sees it.
    /// </summary>
    public static AudioContainer Detect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var start = stream.CanSeek ? stream.Position : 0;
        var header = new byte[HeaderBytes];
        var length = ReadUpTo(stream, header);
        var window = header.AsSpan(0, length);

        var tagLength = Id3v2Length(window);
        if (tagLength == 0 || tagLength <= length - 4)
        {
            // No ID3 tag, or the bytes behind it are already inside the window.
            return Detect(window);
        }

        // The tag ends at or past the end of the window. FastFlowLM sniffs the
        // whole upload, so look at the payload behind the tag by seeking when
        // the stream allows it.
        if (stream.CanSeek)
        {
            try
            {
                stream.Position = start + tagLength;
                Span<byte> payload = stackalloc byte[16];
                var read = ReadUpTo(stream, payload);
                return DetectId3Payload(payload[..read]);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                // Fall through: a stream that cannot seek is classified from
                // the window alone, like the span overload below.
            }
        }

        return Detect(window);
    }

    /// <summary>Classifies a file from the bytes already read for it.</summary>
    public static AudioContainer Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length == 0)
        {
            return AudioContainer.Unknown;
        }

        if (At(header, 0, "RIFF"u8) || At(header, 0, "RF64"u8) || At(header, 0, "BW64"u8))
        {
            return At(header, 8, "WAVE"u8) ? AudioContainer.Wave : AudioContainer.Unknown;
        }

        if (At(header, 0, "FORM"u8))
        {
            return At(header, 8, "AIFF"u8) || At(header, 8, "AIFC"u8)
                ? AudioContainer.Aiff
                : AudioContainer.Unknown;
        }

        if (At(header, 0, Wave64Magic))
        {
            return AudioContainer.Wave;
        }

        if (At(header, 0, "OggS"u8))
        {
            // FLM's decode_ogg accepts Vorbis, Opus and FLAC only; anything
            // else (Speex, Theora, ...) has to be converted first.
            return IsOggCodecSupported(header)
                ? AudioContainer.Ogg
                : AudioContainer.OggUnsupported;
        }

        if (At(header, 0, EbmlMagic))
        {
            // FLM's decode_matroska uses the first audio track and requires
            // A_OPUS; AAC/Vorbis tracks are rejected by the server.
            return IsMatroskaOpusSupported(header)
                ? AudioContainer.Matroska
                : AudioContainer.MatroskaUnsupported;
        }

        // ISO base media: the ftyp box sits at offset 4, after its size field.
        if (At(header, 4, "ftyp"u8))
        {
            return AudioContainer.Mp4;
        }

        if (At(header, 0, AsfMagic))
        {
            return AudioContainer.Asf;
        }

        if (At(header, 0, "#!AMR"u8))
        {
            return AudioContainer.Amr;
        }

        if (At(header, 0, "caff"u8))
        {
            return AudioContainer.Caf;
        }

        // An ID3v2 tag moves the real payload; the server looks through it too.
        var tagLength = Id3v2Length(header);
        var offset = Math.Min(header.Length, tagLength);

        if (At(header, offset, "fLaC"u8))
        {
            return AudioContainer.Flac;
        }

        if (IsMpegFrameSync(header, offset))
        {
            // Layer bits 00 are not an MPEG audio layer: that is an ADTS AAC
            // header, the same test FastFlowLM applies before rejecting it.
            return ((header[offset + 1] >> 1) & 0x03) == 0
                ? AudioContainer.AdtsAac
                : AudioContainer.Mp3;
        }

        // A tag at the front that we could not look past: ID3 means MPEG audio.
        // The stream overload looks behind a tag longer than the window when
        // it can seek; this span overload cannot.
        return tagLength > 0 ? AudioContainer.Mp3 : AudioContainer.Unknown;
    }

    /// <summary>
    /// Classifies the bytes directly behind an ID3v2 tag. FLM checks the same
    /// payload after skipping the tag; anything unrecognized stays MP3 because
    /// dr_mp3 finds the first frame itself (this also covers a tag-only or
    /// truncated file, matching FLM's `offset > 0` fallback).
    /// </summary>
    private static AudioContainer DetectId3Payload(ReadOnlySpan<byte> payload)
    {
        if (At(payload, 0, "fLaC"u8))
        {
            return AudioContainer.Flac;
        }

        if (IsMpegFrameSync(payload, 0))
        {
            return ((payload[1] >> 1) & 0x03) == 0
                ? AudioContainer.AdtsAac
                : AudioContainer.Mp3;
        }

        return AudioContainer.Mp3;
    }

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static bool At(ReadOnlySpan<byte> header, int offset, ReadOnlySpan<byte> magic) =>
        offset >= 0 && offset <= header.Length - magic.Length &&
        header.Slice(offset, magic.Length).SequenceEqual(magic);

    private static bool IsMpegFrameSync(ReadOnlySpan<byte> header, int offset) =>
        offset >= 0 && offset <= header.Length - 2 &&
        header[offset] == 0xFF && (header[offset + 1] & 0xE0) == 0xE0;

    /// <summary>
    /// Length of a leading ID3v2 tag including its header and optional footer,
    /// or 0 when there is none. The size field is a "syncsafe" integer: seven
    /// significant bits per byte.
    /// </summary>
    private static int Id3v2Length(ReadOnlySpan<byte> header)
    {
        if (!At(header, 0, "ID3"u8) || header.Length < 10)
        {
            return 0;
        }

        var body = (header[6] & 0x7F) << 21
                   | (header[7] & 0x7F) << 14
                   | (header[8] & 0x7F) << 7
                   | (header[9] & 0x7F);
        var footer = (header[5] & 0x10) != 0 ? 10 : 0;
        return 10 + body + footer;
    }

    /// <summary>
    /// Ogg (RFC 3533): 27-byte page header, a segment table, then the body.
    /// The codec identification header is the first packet of the first page;
    /// FLM's <c>decode_ogg</c> accepts Vorbis (\x01vorbis), Opus (OpusHead) and
    /// FLAC (\x7fFLAC) only. A short or truncated header is not claimed as
    /// supported.
    /// </summary>
    private static bool IsOggCodecSupported(ReadOnlySpan<byte> header)
    {
        const int pageHeaderLength = 27;
        if (header.Length < pageHeaderLength || header[4] != 0)
        {
            return false;
        }

        var segmentCount = header[26];
        var bodyStart = pageHeaderLength + segmentCount;
        if (bodyStart > header.Length)
        {
            return false;
        }

        // Sum lacing values until the first packet ends (a value below 255).
        // A packet continued on the next page still starts in this page, and
        // the identification headers are far shorter than one page.
        var packetBytes = 0;
        for (var i = 0; i < segmentCount; i++)
        {
            var lace = header[pageHeaderLength + i];
            packetBytes += lace;
            if (lace < 255)
            {
                break;
            }
        }

        var available = Math.Min(packetBytes, header.Length - bodyStart);
        if (available <= 0)
        {
            return false;
        }

        var packet = header.Slice(bodyStart, available);
        return At(packet, 0, "\u0001vorbis"u8)
            || At(packet, 0, "OpusHead"u8)
            || At(packet, 0, "\u007fFLAC"u8);
    }

    // EBML/Matroska element IDs we look at; IDs keep their length marker so
    // they match the bytes in the file.
    private const uint EbmlHeaderId = 0x1A45DFA3;
    private const uint SegmentId = 0x18538067;
    private const uint TracksId = 0x1654AE6B;
    private const uint ClusterId = 0x1F43B675;
    private const uint CuesId = 0x1C53BB6B;
    private const uint TrackEntryId = 0xAE;
    private const uint TrackTypeId = 0x83;
    private const uint CodecIdId = 0x86;
    private const int MatroskaMaxDepth = 8;

    /// <summary>
    /// Matroska/WebM: FLM's <c>decode_matroska</c> uses the first audio track
    /// (TrackType 2) and requires its CodecID to be <c>A_OPUS</c>. The Tracks
    /// element sits near the start of real files, so it is normally inside the
    /// header window; when no Opus audio track is found (including truncated
    /// headers) the file is reported as unsupported and left to conversion.
    /// </summary>
    private static bool IsMatroskaOpusSupported(ReadOnlySpan<byte> header)
    {
        var probe = default(TrackProbe);
        ScanMatroska(header, 0, inTracks: false, ref probe);
        return probe.HasAudioTrack && probe.AudioIsOpus;
    }

    private struct TrackProbe
    {
        public bool HasAudioTrack;
        public bool AudioIsOpus;
        public bool Decided;
    }

    /// <summary>
    /// Walks EBML elements in file order. Master elements that wrap Tracks are
    /// entered instead of skipped, and unknown-size masters (Segment is
    /// usually unknown-size, Tracks may be) own the rest of their span.
    /// Anything malformed or truncated stops the walk and keeps what was found.
    /// </summary>
    private static void ScanMatroska(ReadOnlySpan<byte> data, int depth, bool inTracks, ref TrackProbe probe)
    {
        if (depth > MatroskaMaxDepth)
        {
            return;
        }

        var position = 0;
        while (position < data.Length && !probe.Decided)
        {
            if (!TryReadElementId(data, ref position, out var id) ||
                !TryReadVint(data, ref position, out var size, out var unknownSize))
            {
                return;
            }

            var remaining = data.Length - position;

            if (inTracks && (id == ClusterId || id == CuesId))
            {
                // A segment-level sibling: an unknown-size Tracks ends here.
                return;
            }

            if (id == EbmlHeaderId)
            {
                if (unknownSize || size > (ulong)remaining)
                {
                    return;
                }

                position += (int)size;
                continue;
            }

            if (id == SegmentId || id == TracksId)
            {
                if (!unknownSize && size > (ulong)remaining)
                {
                    return;
                }

                var contentLength = unknownSize ? remaining : (int)size;
                ScanMatroska(
                    data.Slice(position, contentLength),
                    depth + 1,
                    inTracks || id == TracksId,
                    ref probe);

                if (unknownSize)
                {
                    // An unknown-size master owns everything after it in this
                    // span, so there is no next sibling to resume from.
                    return;
                }

                position += contentLength;
                continue;
            }

            if (id == TrackEntryId && inTracks)
            {
                if (unknownSize || size > (ulong)remaining)
                {
                    return;
                }

                ProbeTrackEntry(data.Slice(position, (int)size), ref probe);
                if (probe.Decided)
                {
                    return;
                }

                position += (int)size;
                continue;
            }

            if (unknownSize || size > (ulong)remaining)
            {
                return; // truncated, or an element we cannot skip
            }

            position += (int)size;
        }
    }

    private static void ProbeTrackEntry(ReadOnlySpan<byte> entry, ref TrackProbe probe)
    {
        var position = 0;
        ulong trackType = 0;
        var codec = ReadOnlySpan<byte>.Empty;

        while (position < entry.Length)
        {
            if (!TryReadElementId(entry, ref position, out var id) ||
                !TryReadVint(entry, ref position, out var size, out var unknownSize))
            {
                break;
            }

            var remaining = entry.Length - position;
            if (unknownSize || size > (ulong)remaining)
            {
                break; // truncated entry: use the fields read so far
            }

            var value = entry.Slice(position, (int)size);
            position += (int)size;

            if (id == TrackTypeId && value.Length is > 0 and <= 8)
            {
                trackType = 0;
                foreach (var b in value)
                {
                    trackType = (trackType << 8) | b;
                }
            }
            else if (id == CodecIdId)
            {
                var terminator = value.IndexOf((byte)0);
                codec = terminator >= 0 ? value[..terminator] : value;
            }
        }

        // Only the first audio track matters: FLM's decoder picks the first
        // track with type 2 and requires that one to be Opus.
        if (trackType == 2 && !probe.HasAudioTrack)
        {
            probe.HasAudioTrack = true;
            probe.AudioIsOpus = codec.SequenceEqual("A_OPUS"u8);
            probe.Decided = true;
        }
    }

    /// <summary>EBML element ID: 1-4 bytes, length marker kept.</summary>
    private static bool TryReadElementId(ReadOnlySpan<byte> data, ref int position, out uint id)
    {
        id = 0;
        if (position >= data.Length)
        {
            return false;
        }

        var first = data[position];
        if (first == 0)
        {
            return false;
        }

        var length = 1;
        while (length <= 4 && (first & (0x80 >> (length - 1))) == 0)
        {
            length++;
        }

        if (length > 4 || position + length > data.Length)
        {
            return false;
        }

        for (var i = 0; i < length; i++)
        {
            id = (id << 8) | data[position + i];
        }

        position += length;
        return true;
    }

    /// <summary>
    /// EBML variable-size integer: length marker removed. <paramref name="unknownSize"/>
    /// is set when all value bits are 1 (Element Data Size of "unknown").
    /// </summary>
    private static bool TryReadVint(
        ReadOnlySpan<byte> data,
        ref int position,
        out ulong value,
        out bool unknownSize)
    {
        value = 0;
        unknownSize = false;
        if (position >= data.Length)
        {
            return false;
        }

        var first = data[position];
        if (first == 0)
        {
            return false;
        }

        var length = 1;
        while (length <= 8 && (first & (0x80 >> (length - 1))) == 0)
        {
            length++;
        }

        if (length > 8 || position + length > data.Length)
        {
            return false;
        }

        value = (ulong)(first & (0xFF >> length));
        var allOnes = value == (0xFFUL >> length);
        for (var i = 1; i < length; i++)
        {
            var b = data[position + i];
            value = (value << 8) | b;
            allOnes &= b == 0xFF;
        }

        unknownSize = allOnes;
        position += length;
        return true;
    }
}
