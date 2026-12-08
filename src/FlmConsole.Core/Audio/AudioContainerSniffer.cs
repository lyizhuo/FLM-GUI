namespace FlmConsole.Core.Audio;

/// <summary>
/// Reads the first bytes of an audio file and names its container.
/// </summary>
/// <remarks>
/// The rules mirror FastFlowLM's own sniffing in
/// <c>src/common/audio/audio_decoder.cpp</c>, so a file classified here as
/// <see cref="AudioContainer"/>-supported is accepted by the server and a file
/// classified as needing conversion is exactly one the server would reject.
/// Detection is by content: renaming an m4a to .wav does not change the result.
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
    /// rewound.
    /// </summary>
    public static AudioContainer Detect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[HeaderBytes];
        var length = 0;
        while (length < header.Length)
        {
            var read = stream.Read(header, length, header.Length - length);
            if (read <= 0)
            {
                break;
            }

            length += read;
        }

        return Detect(header.AsSpan(0, length));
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
            return AudioContainer.Ogg;
        }

        if (At(header, 0, EbmlMagic))
        {
            return AudioContainer.Matroska;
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
        var offset = Id3v2Length(header);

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
        return offset > 0 ? AudioContainer.Mp3 : AudioContainer.Unknown;
    }

    private static bool At(ReadOnlySpan<byte> header, int offset, ReadOnlySpan<byte> magic) =>
        offset >= 0 && offset <= header.Length - magic.Length &&
        header.Slice(offset, magic.Length).SequenceEqual(magic);

    private static bool IsMpegFrameSync(ReadOnlySpan<byte> header, int offset) =>
        offset >= 0 && offset <= header.Length - 2 &&
        header[offset] == 0xFF && (header[offset + 1] & 0xE0) == 0xE0;

    /// <summary>
    /// Length of a leading ID3v2 tag, or 0 when there is none. The size is a
    /// "syncsafe" integer: seven significant bits per byte.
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

        // Clamp: the tag may be longer than the header window we read.
        return Math.Min(header.Length, 10 + body + footer);
    }
}
