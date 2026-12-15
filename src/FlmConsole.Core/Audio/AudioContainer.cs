namespace FlmConsole.Core.Audio;

/// <summary>
/// The container a file uses, classified by content the way FastFlowLM's
/// <c>AudioReader</c> classifies it. Extensions and MIME types are not
/// trustworthy inputs here.
/// </summary>
public enum AudioContainer
{
    /// <summary>Nothing recognizable in the header.</summary>
    Unknown = 0,

    /// <summary>RIFF/RF64/BW64 WAVE or Sony Wave64 (.wav, .w64).</summary>
    Wave,

    /// <summary>AIFF/AIFC (.aiff, .aif).</summary>
    Aiff,

    /// <summary>Native FLAC.</summary>
    Flac,

    /// <summary>MPEG audio, including files behind an ID3v2 tag.</summary>
    Mp3,

    /// <summary>Ogg carrying Vorbis, Opus or FLAC.</summary>
    Ogg,

    /// <summary>Ogg carrying a codec FLM cannot decode (Speex, Theora, ...).</summary>
    OggUnsupported,

    /// <summary>WebM/Matroska whose first audio track is Opus.</summary>
    Matroska,

    /// <summary>WebM/Matroska without an Opus audio track (AAC, Vorbis, ...).</summary>
    MatroskaUnsupported,

    /// <summary>ISO base media (m4a, mp4, mov, 3gp): AAC or ALAC audio.</summary>
    Mp4,

    /// <summary>Raw AAC in an ADTS stream (.aac).</summary>
    AdtsAac,

    /// <summary>ASF, which is how Windows Media Audio ships (.wma).</summary>
    Asf,

    /// <summary>Adaptive Multi-Rate (.amr), typically mono speech.</summary>
    Amr,

    /// <summary>Apple Core Audio Format (.caf).</summary>
    Caf,
}

public static class AudioContainerExtensions
{
    /// <summary>
    /// Whether FastFlowLM decodes this container itself.
    /// </summary>
    /// <remarks>
    /// Verified against <c>src/common/audio/audio_decoder.cpp</c> in FLM
    /// v1.0.14: the reader ships dr_wav/dr_flac/dr_mp3 (public domain or MIT-0)
    /// plus libvorbis/libopus (BSD-3), and rejects AAC on purpose so it never
    /// has to bundle a patent-licensed decoder. Ogg is only supported for
    /// Vorbis/Opus/FLAC and Matroska only when its first audio track is Opus,
    /// matching <c>decode_ogg</c> and <c>decode_matroska</c>; other codecs are
    /// classified as <see cref="AudioContainer.OggUnsupported"/> or
    /// <see cref="AudioContainer.MatroskaUnsupported"/> so they are converted
    /// before upload instead of being rejected by the server.
    /// </remarks>
    public static bool IsDecodedByFlm(this AudioContainer container) => container switch
    {
        AudioContainer.Wave or AudioContainer.Aiff or AudioContainer.Flac
            or AudioContainer.Mp3 or AudioContainer.Ogg or AudioContainer.Matroska => true,
        _ => false,
    };
}
