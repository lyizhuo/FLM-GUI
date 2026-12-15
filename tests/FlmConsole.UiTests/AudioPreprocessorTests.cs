using System.IO;
using FlmConsole.App.Services;
using FlmConsole.Core.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FlmConsole.UiTests;

/// <summary>
/// The preprocessor stands between the file picker and the upload: FLM's
/// decoder rejections (m4a, aac, wma) have to become a WAV the server reads.
/// </summary>
public class AudioPreprocessorTests
{
    /// <summary>A three-second 44.1 kHz stereo AAC file, encoded once by Windows.</summary>
    private static string AacFixture => Path.Combine(AppContext.BaseDirectory, "Assets", "sample.m4a");

    [Fact]
    public void NeedsConversion_MatchesFlmDecoder()
    {
        var preprocessor = new AudioPreprocessor();

        // m4a is rejected by FLM (AAC), so it has to be converted.
        Assert.True(preprocessor.NeedsConversion(AacFixture));

        // WAV is decoded by dr_wav, so it is uploaded untouched.
        var wave = CreateWaveFile();
        try
        {
            Assert.False(preprocessor.NeedsConversion(wave));
        }
        finally
        {
            Delete(wave);
        }
    }

    [Fact]
    public async Task PrepareAsync_ConvertsM4aTo16kMonoWav()
    {
        using var sandbox = new ConversionSandbox();
        var preprocessor = sandbox.CreatePreprocessor();

        using var prepared = await preprocessor.PrepareAsync(
            AacFixture, progress: null, CancellationToken.None);

        Assert.True(prepared.Converted);
        Assert.NotEqual(AacFixture, prepared.Path);
        Assert.StartsWith(sandbox.TempDirectory, prepared.Path, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(prepared.Path), prepared.Path);

        using (var reader = new WaveFileReader(prepared.Path))
        {
            Assert.Equal(16_000, reader.WaveFormat.SampleRate);
            Assert.Equal(1, reader.WaveFormat.Channels);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
            Assert.True(reader.TotalTime.TotalSeconds > 2.5,
                $"转换后的时长只有 {reader.TotalTime}");
        }

        var path = prepared.Path;
        prepared.Dispose();
        Assert.False(File.Exists(path), "临时文件应在释放时删除");
    }

    [Fact]
    public async Task PrepareAsync_LeavesReadableFilesAlone()
    {
        var wave = CreateWaveFile();
        try
        {
            using var prepared = await new AudioPreprocessor().PrepareAsync(
                wave, progress: null, CancellationToken.None);

            Assert.False(prepared.Converted);
            Assert.Equal(wave, prepared.Path);
            Assert.True(File.Exists(wave), "原文件不能被删除");
        }
        finally
        {
            Delete(wave);
        }
    }

    [Fact]
    public async Task PrepareAsync_ReportsProgress()
    {
        using var sandbox = new ConversionSandbox();
        var progress = new RecordingProgress();

        using var prepared = await sandbox.CreatePreprocessor().PrepareAsync(
            AacFixture, progress, CancellationToken.None);

        Assert.True(progress.Values.Count >= 3,
            $"进度回调太少：{progress.Values.Count} 个值");
        Assert.All(progress.Values, value => Assert.InRange(value, 0.0, 1.0));
        Assert.True(progress.Values.Zip(progress.Values.Skip(1)).All(pair => pair.Second >= pair.First),
            "进度值必须单调不减");
        Assert.True(progress.Values.Zip(progress.Values.Skip(1)).Any(pair => pair.Second > pair.First),
            "进度必须出现至少一次递增");
        Assert.InRange(progress.Values[^1], 0.99, 1.0);
    }

    [Fact]
    public async Task PrepareAsync_RejectsUnknownContent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-unknown-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, [0x00, 0x01, 0x02, 0x03, 0x04, 0x05]);

        try
        {
            using var sandbox = new ConversionSandbox();
            await Assert.ThrowsAsync<AudioConversionException>(() =>
                sandbox.CreatePreprocessor().PrepareAsync(path, progress: null, CancellationToken.None));
        }
        finally
        {
            Delete(path);
        }
    }

    [Fact]
    public void NeedsConversion_IsTrueForUnknownContent()
    {
        // Unknown means "FLM cannot read it either": preparation will fail, but
        // reporting it as unsupported keeps the UI from claiming a direct upload.
        var path = Path.Combine(Path.GetTempPath(), $"flm-unknown-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, [0x00, 0x01, 0x02, 0x03, 0x04, 0x05]);

        try
        {
            Assert.True(new AudioPreprocessor().NeedsConversion(path));
        }
        finally
        {
            Delete(path);
        }
    }

    [Fact]
    public async Task PrepareAsync_UsesConfiguredDirectory()
    {
        using var sandbox = new ConversionSandbox();

        using var prepared = await sandbox.CreatePreprocessor().PrepareAsync(
            AacFixture, progress: null, CancellationToken.None);

        Assert.True(prepared.Converted);
        Assert.StartsWith(sandbox.TempDirectory, prepared.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PrepareAsync_KeepsTheFileWhenTheSettingAsksForIt()
    {
        using var sandbox = new ConversionSandbox(keep: true);

        var prepared = await sandbox.CreatePreprocessor().PrepareAsync(
            AacFixture, progress: null, CancellationToken.None);
        var path = prepared.Path;

        prepared.Dispose();
        Assert.True(File.Exists(path), "开启保留后不应删除转换文件");
        Assert.StartsWith(sandbox.TempDirectory, path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConversionFiles_AreMeasuredAndCleared()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            var ownWav = $"{Guid.NewGuid():N}.wav";
            var ownPart = $"{Guid.NewGuid():N}.wav.part";
            File.WriteAllBytes(Path.Combine(directory, ownWav), new byte[100]);
            File.WriteAllBytes(Path.Combine(directory, ownPart), new byte[50]);

            var (count, bytes) = AudioConversionFiles.Measure(directory);
            Assert.Equal(2, count);
            Assert.Equal(150, bytes);

            Assert.Equal(2, AudioConversionFiles.Clear(directory));
            Assert.False(File.Exists(Path.Combine(directory, ownWav)));
            Assert.False(File.Exists(Path.Combine(directory, ownPart)));
            Assert.Equal(0, AudioConversionFiles.Measure(directory).Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class ConversionSandbox : IDisposable
    {
        private readonly MemorySettings _settings = new();

        public ConversionSandbox(bool keep = false)
        {
            TempDirectory = Path.Combine(Path.GetTempPath(), $"flm-conv-test-{Guid.NewGuid():N}");
            var current = _settings.Load();
            current.AudioConversionDirectory = TempDirectory;
            current.KeepConvertedAudio = keep;
            _settings.Save(current);
        }

        public string TempDirectory { get; }

        public AudioPreprocessor CreatePreprocessor() => new(_settings);

        public void Dispose()
        {
            AudioConversionFiles.Clear(TempDirectory);
            try
            {
                if (Directory.Exists(TempDirectory))
                {
                    Directory.Delete(TempDirectory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: the directory lives under %TEMP%.
            }
        }
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        private AppSettings _current = new();

        public AppSettings Load() => _current;

        public void Save(AppSettings settings) => _current = settings;
    }

    private static string CreateWaveFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-wave-{Guid.NewGuid():N}.wav");
        var tone = new SignalGenerator(44_100, 1)
        {
            Frequency = 440,
            Gain = 0.1f,
        }.Take(TimeSpan.FromSeconds(0.5));

        WaveFileWriter.CreateWaveFile16(path, tone);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private sealed class RecordingProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }
}
