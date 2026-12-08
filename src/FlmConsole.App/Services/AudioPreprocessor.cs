using System.IO;
using System.Runtime.InteropServices;
using FlmConsole.Core.Audio;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FlmConsole.App.Services;

/// <summary>
/// Makes an audio file acceptable to FastFlowLM before it is uploaded.
/// </summary>
public interface IAudioPreprocessor
{
    /// <summary>
    /// True when FLM's own decoders cannot read the file, so it has to be
    /// converted first. Detection is by content, not by extension.
    /// </summary>
    bool NeedsConversion(string path);

    /// <summary>
    /// Returns the file to upload: the original path when FLM can read it, or a
    /// temporary 16 kHz mono WAV when it cannot. The caller owns the result and
    /// must dispose it to delete the temporary file.
    /// </summary>
    Task<PreparedAudio> PrepareAsync(
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}

/// <summary>A file ready to upload, plus the temporary file that may back it.</summary>
public sealed class PreparedAudio : IDisposable
{
    private PreparedAudio(string path, bool converted)
    {
        Path = path;
        Converted = converted;
    }

    /// <summary>Path to hand to the transcription request.</summary>
    public string Path { get; }

    /// <summary>True when <see cref="Path"/> is a temporary conversion of the input.</summary>
    public bool Converted { get; }

    public static PreparedAudio Original(string path) => new(path, converted: false);

    internal static PreparedAudio Temporary(string path) => new(path, converted: true);

    public void Dispose()
    {
        if (Converted)
        {
            AudioTemporaryFiles.TryDelete(Path);
        }
    }
}

/// <summary>
/// Conversion failed for a reason the UI can show as-is; the inner exception
/// keeps the technical detail for the log.
/// </summary>
public sealed class AudioConversionException : Exception
{
    public AudioConversionException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// Converts containers FLM rejects (m4a/aac/wma/mp4/...) through Windows Media
/// Foundation into the 16 kHz mono 16-bit WAV that the server decodes itself.
/// </summary>
/// <remarks>
/// Media Foundation is part of Windows, and NAudio (MIT) is the only managed
/// dependency, so this adds under a megabyte to the publish output. The
/// alternative, FFmpeg, decodes more containers but would grow the package by
/// 78-171 MB and bring LGPL obligations.
/// </remarks>
public sealed class AudioPreprocessor : IAudioPreprocessor
{
    /// <summary>Whisper's input rate; FLM resamples to it anyway.</summary>
    public const int TargetSampleRate = 16_000;

    private const string TempFolderName = "FlmConsole";
    private const string TempSubfolderName = "audio";

    // Media Foundation is started once per process. A failure is cached too:
    // retrying MFStartup on Windows N without the Media Feature Pack cannot help.
    private static readonly Lazy<bool> MediaFoundationStarted = new(
        () =>
        {
            MediaFoundationApi.Startup();
            return true;
        },
        LazyThreadSafetyMode.ExecutionAndPublication);

    public bool NeedsConversion(string path) =>
        !AudioContainerSniffer.Detect(path).IsDecodedByFlm();

    public Task<PreparedAudio> PrepareAsync(
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => Prepare(path, progress, cancellationToken), cancellationToken);
    }

    private static PreparedAudio Prepare(
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AudioContainer container;
        try
        {
            container = AudioContainerSniffer.Detect(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AudioConversionException(Describe(ex), ex);
        }

        if (container.IsDecodedByFlm())
        {
            return PreparedAudio.Original(path);
        }

        if (container is AudioContainer.Unknown)
        {
            throw new AudioConversionException("无法识别这个音频文件的格式。");
        }

        return Convert(path, progress, cancellationToken);
    }

    private static PreparedAudio Convert(
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        EnsureMediaFoundation();

        var directory = Path.Combine(Path.GetTempPath(), TempFolderName, TempSubfolderName);
        Directory.CreateDirectory(directory);
        AudioTemporaryFiles.TryDeleteStale(directory, TimeSpan.FromDays(1));

        var output = Path.Combine(directory, $"{Guid.NewGuid():N}.wav");
        var partial = output + ".part";

        try
        {
            using (var reader = new MediaFoundationReader(path))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var samples = Downmix(reader.ToSampleProvider());
                if (samples.WaveFormat.SampleRate != TargetSampleRate)
                {
                    samples = new WdlResamplingSampleProvider(samples, TargetSampleRate);
                }

                var pcm = samples.ToWaveProvider16();
                var duration = reader.TotalTime.TotalSeconds;
                var buffer = new byte[Math.Max(4096, pcm.WaveFormat.AverageBytesPerSecond / 4)];
                var lastReported = -1d;

                using (var writer = new WaveFileWriter(partial, pcm.WaveFormat))
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var read = pcm.Read(buffer);
                        if (read <= 0)
                        {
                            break;
                        }

                        writer.Write(buffer, 0, read);

                        // One percent steps: a full-length file would otherwise
                        // post thousands of UI callbacks while converting.
                        if (progress is not null && duration > 0)
                        {
                            var fraction = Math.Clamp(
                                reader.CurrentTime.TotalSeconds / duration, 0d, 1d);
                            if (fraction - lastReported >= 0.01)
                            {
                                lastReported = fraction;
                                progress.Report(fraction);
                            }
                        }
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, output);
            progress?.Report(1d);

            return PreparedAudio.Temporary(output);
        }
        catch (OperationCanceledException)
        {
            AudioTemporaryFiles.TryDelete(partial);
            AudioTemporaryFiles.TryDelete(output);
            throw;
        }
        catch (AudioConversionException)
        {
            AudioTemporaryFiles.TryDelete(partial);
            AudioTemporaryFiles.TryDelete(output);
            throw;
        }
        catch (Exception ex)
        {
            AudioTemporaryFiles.TryDelete(partial);
            AudioTemporaryFiles.TryDelete(output);
            throw new AudioConversionException(Describe(ex), ex);
        }
    }

    /// <summary>
    /// Downmixes the way FLM does for Whisper: 0.5 L + 0.5 R, or the mean of
    /// every channel for layouts wider than stereo.
    /// </summary>
    private static ISampleProvider Downmix(ISampleProvider source) =>
        source.WaveFormat.Channels switch
        {
            1 => source,
            2 => new StereoToMonoSampleProvider(source),
            _ => new MultichannelToMonoSampleProvider(source),
        };

    private static void EnsureMediaFoundation()
    {
        try
        {
            _ = MediaFoundationStarted.Value;
        }
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException)
        {
            throw new AudioConversionException(
                "这台电脑没有可用的 Windows 媒体组件（Media Feature Pack），无法转换该音频格式。",
                ex);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        FileNotFoundException => "文件不存在，可能已被移动或删除。",
        DirectoryNotFoundException => "文件所在的目录不存在。",
        UnauthorizedAccessException => "没有权限读取这个文件。",
        MediaFoundationException { HResult: unchecked((int)0xC00D36B4) } =>
            "系统媒体组件无法识别这个文件的编码。",
        MediaFoundationException =>
            "系统媒体组件无法解码这个文件。",
        InvalidOperationException =>
            "这个文件里没有可用的音频轨道。",
        IOException => $"读写音频文件时出错：{ex.Message}",
        _ => $"转换音频时出错：{ex.Message}",
    };
}

/// <summary>Mono output for sources with more than two channels: their mean.</summary>
internal sealed class MultichannelToMonoSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private float[]? _buffer;

    public MultichannelToMonoSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        var required = buffer.Length * _channels;
        if (_buffer is null || _buffer.Length < required)
        {
            _buffer = new float[required];
        }

        var read = _source.Read(_buffer.AsSpan(0, required));
        var frames = read / _channels;
        var scale = 1f / _channels;

        for (var frame = 0; frame < frames; frame++)
        {
            var sum = 0f;
            for (var channel = 0; channel < _channels; channel++)
            {
                sum += _buffer[frame * _channels + channel];
            }

            buffer[frame] = sum * scale;
        }

        return frames;
    }
}

/// <summary>Best-effort deletion; a locked file is left for the next-day sweep.</summary>
internal static class AudioTemporaryFiles
{
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A player or another instance may still hold it.
        }
    }

    /// <summary>Removes leftovers from a crash; live conversions are far newer.</summary>
    public static void TryDeleteStale(string directory, TimeSpan age)
    {
        try
        {
            var cutoff = DateTime.UtcNow - age;
            foreach (var file in Directory.EnumerateFiles(directory, "*.wav"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    TryDelete(file);
                }
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.part"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is opportunistic.
        }
    }
}
