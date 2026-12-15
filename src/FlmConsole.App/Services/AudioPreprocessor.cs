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
    private readonly bool _deleteOnDispose;

    private PreparedAudio(string path, bool converted, bool deleteOnDispose)
    {
        Path = path;
        Converted = converted;
        _deleteOnDispose = deleteOnDispose;
    }

    /// <summary>Path to hand to the transcription request.</summary>
    public string Path { get; }

    /// <summary>True when <see cref="Path"/> is a temporary conversion of the input.</summary>
    public bool Converted { get; }

    public static PreparedAudio Original(string path) => new(path, converted: false, deleteOnDispose: false);

    internal static PreparedAudio Temporary(string path, bool deleteOnDispose) =>
        new(path, converted: true, deleteOnDispose);

    public void Dispose()
    {
        if (_deleteOnDispose)
        {
            AudioConversionFiles.TryDelete(Path);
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

    private readonly IAppSettingsStore? _settings;

    /// <param name="settings">Supplies the conversion directory and keep policy;
    /// null uses the built-in defaults (tests and throwaway tools).</param>
    public AudioPreprocessor(IAppSettingsStore? settings = null)
    {
        _settings = settings;
    }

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

    private PreparedAudio Prepare(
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

    private PreparedAudio Convert(
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        EnsureMediaFoundation();

        var settings = _settings?.Load();
        var keep = settings?.KeepConvertedAudio ?? false;
        var directory = AudioConversionFiles.Resolve(settings?.AudioConversionDirectory);

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AudioConversionException($"无法创建音频转换目录：{directory}", ex);
        }

        AudioConversionFiles.TryDeleteStale(
            directory, keep ? AudioConversionFiles.KeepRetention : AudioConversionFiles.SweepRetention);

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
                                TryReport(progress, fraction);
                            }
                        }
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, output);
            // Once the WAV is in place, a faulty callback must not turn a
            // finished conversion into a failed one (and delete the file).
            TryReport(progress, 1d);

            return PreparedAudio.Temporary(output, deleteOnDispose: !keep);
        }
        catch (OperationCanceledException)
        {
            AudioConversionFiles.TryDelete(partial);
            AudioConversionFiles.TryDelete(output);
            throw;
        }
        catch (Exception ex)
        {
            AudioConversionFiles.TryDelete(partial);
            AudioConversionFiles.TryDelete(output);
            throw new AudioConversionException(Describe(ex), ex);
        }
    }

    private static void TryReport(IProgress<double>? progress, double value)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(value);
        }
        catch (Exception)
        {
            // Progress belongs to the UI; a callback that throws must not fail
            // the conversion or delete a file that was already written.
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
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException
                                       or DllNotFoundException or EntryPointNotFoundException
                                       or BadImageFormatException)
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
    private float[] _leftover = [];
    private int _leftoverCount;

    public MultichannelToMonoSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _leftover = new float[Math.Max(1, _channels)];
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        if (buffer.Length == 0 || _channels <= 0)
        {
            return 0;
        }

        var required = buffer.Length * _channels;
        if (_buffer is null || _buffer.Length < required)
        {
            _buffer = new float[required];
        }

        var interleaved = _buffer;
        var available = 0;

        // A partial frame from the previous call is kept and completed with
        // this call's samples rather than dropped.
        if (_leftoverCount > 0)
        {
            available = Math.Min(_leftoverCount, required);
            Array.Copy(_leftover, 0, interleaved, 0, available);
            _leftoverCount -= available;
            if (_leftoverCount > 0)
            {
                Array.Copy(_leftover, available, _leftover, 0, _leftoverCount);
            }
        }

        while (available < required)
        {
            var read = _source.Read(interleaved.AsSpan(available, required - available));
            if (read <= 0)
            {
                break;
            }

            available += read;
        }

        var frames = available / _channels;
        var scale = 1f / _channels;

        for (var frame = 0; frame < frames; frame++)
        {
            var sum = 0f;
            for (var channel = 0; channel < _channels; channel++)
            {
                sum += interleaved[frame * _channels + channel];
            }

            buffer[frame] = sum * scale;
        }

        var consumed = frames * _channels;
        var remaining = available - consumed;
        if (remaining > 0)
        {
            // Keep the tail (at most one partial frame, fewer than _channels
            // samples) so the next call can pair it with fresh samples.
            if (_leftover.Length < remaining)
            {
                _leftover = new float[remaining];
            }

            Array.Copy(interleaved, consumed, _leftover, 0, remaining);
            _leftoverCount = remaining;
        }

        return frames;
    }
}
