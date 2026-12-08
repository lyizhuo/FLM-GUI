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
        var preprocessor = new AudioPreprocessor();

        using var prepared = await preprocessor.PrepareAsync(
            AacFixture, progress: null, CancellationToken.None);

        Assert.True(prepared.Converted);
        Assert.NotEqual(AacFixture, prepared.Path);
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
        var progress = new RecordingProgress();

        using var prepared = await new AudioPreprocessor().PrepareAsync(
            AacFixture, progress, CancellationToken.None);

        Assert.NotEmpty(progress.Values);
        Assert.InRange(progress.Values[^1], 0.99, 1.0);
    }

    [Fact]
    public async Task PrepareAsync_RejectsUnknownContent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-unknown-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, [0x00, 0x01, 0x02, 0x03, 0x04, 0x05]);

        try
        {
            await Assert.ThrowsAsync<AudioConversionException>(() =>
                new AudioPreprocessor().PrepareAsync(path, progress: null, CancellationToken.None));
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
        var directory = Path.Combine(Path.GetTempPath(), $"flm-conv-{Guid.NewGuid():N}");
        var settings = new MemorySettings();
        var current = settings.Load();
        current.AudioConversionDirectory = directory;
        settings.Save(current);

        try
        {
            using var prepared = await new AudioPreprocessor(settings).PrepareAsync(
                AacFixture, progress: null, CancellationToken.None);

            Assert.True(prepared.Converted);
            Assert.StartsWith(directory, prepared.Path, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            AudioConversionFiles.Clear(directory);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory);
            }
        }
    }

    [Fact]
    public async Task PrepareAsync_KeepsTheFileWhenTheSettingAsksForIt()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-conv-{Guid.NewGuid():N}");
        var settings = new MemorySettings();
        var current = settings.Load();
        current.AudioConversionDirectory = directory;
        current.KeepConvertedAudio = true;
        settings.Save(current);

        try
        {
            var prepared = await new AudioPreprocessor(settings).PrepareAsync(
                AacFixture, progress: null, CancellationToken.None);
            var path = prepared.Path;

            prepared.Dispose();
            Assert.True(File.Exists(path), "开启保留后不应删除转换文件");
        }
        finally
        {
            AudioConversionFiles.Clear(directory);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory);
            }
        }
    }

    [Fact]
    public void ConversionFiles_AreMeasuredAndCleared()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            File.WriteAllBytes(Path.Combine(directory, "a.wav"), new byte[100]);
            File.WriteAllBytes(Path.Combine(directory, "b.part"), new byte[50]);

            var (count, bytes) = AudioConversionFiles.Measure(directory);
            Assert.Equal(2, count);
            Assert.Equal(150, bytes);

            Assert.Equal(2, AudioConversionFiles.Clear(directory));
            Assert.False(CanClear(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        static bool CanClear(string path) =>
            AudioConversionFiles.Measure(path).Count > 0;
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
