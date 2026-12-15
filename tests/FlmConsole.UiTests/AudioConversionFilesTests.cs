using System.IO;
using FlmConsole.App.Services;

namespace FlmConsole.UiTests;

/// <summary>
/// The conversion directory is user-configurable, so the cleaner must only ever
/// touch files the converter itself produced — never a user's own WAVs.
/// </summary>
public class AudioConversionFilesTests
{
    [Fact]
    public void MeasureAndClear_OnlyTouchConverterOwnedFiles()
    {
        var directory = NewDirectory();
        try
        {
            var ownWav = $"{Guid.NewGuid():N}.wav";
            var ownPart = $"{Guid.NewGuid():N}.wav.part";
            var unrelated = new[]
            {
                "music.wav",
                "old.wav.part",
                "voice.WAV",
                "notes.txt",
                $"{Guid.NewGuid():N}.wav.tmp",
                $"{Guid.NewGuid():N}.wav.bak",
                $"{Guid.NewGuid():N}.flac",
            };

            File.WriteAllBytes(Path.Combine(directory, ownWav), new byte[100]);
            File.WriteAllBytes(Path.Combine(directory, ownPart), new byte[50]);
            foreach (var name in unrelated)
            {
                File.WriteAllBytes(Path.Combine(directory, name), new byte[20]);
            }

            var (count, bytes) = AudioConversionFiles.Measure(directory);
            Assert.Equal(2, count);
            Assert.Equal(150, bytes);

            Assert.Equal(2, AudioConversionFiles.Clear(directory));
            Assert.False(File.Exists(Path.Combine(directory, ownWav)));
            Assert.False(File.Exists(Path.Combine(directory, ownPart)));

            foreach (var name in unrelated)
            {
                Assert.True(File.Exists(Path.Combine(directory, name)), $"不能删除无关文件：{name}");
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void TryDeleteStale_OnlyDeletesOldConverterOwnedFiles()
    {
        var directory = NewDirectory();
        try
        {
            var oldTime = DateTime.UtcNow.AddDays(-2);
            var ownStaleWav = $"{Guid.NewGuid():N}.wav";
            var ownStalePart = $"{Guid.NewGuid():N}.wav.part";
            var ownFreshWav = $"{Guid.NewGuid():N}.wav";
            var userStaleWav = "holiday.wav";
            var userStalePart = "holiday.wav.part";

            foreach (var name in new[] { ownStaleWav, ownStalePart, ownFreshWav, userStaleWav, userStalePart })
            {
                File.WriteAllBytes(Path.Combine(directory, name), new byte[10]);
            }

            foreach (var name in new[] { ownStaleWav, ownStalePart, userStaleWav, userStalePart })
            {
                File.SetLastWriteTimeUtc(Path.Combine(directory, name), oldTime);
            }

            AudioConversionFiles.TryDeleteStale(directory, TimeSpan.FromDays(1));

            Assert.False(File.Exists(Path.Combine(directory, ownStaleWav)));
            Assert.False(File.Exists(Path.Combine(directory, ownStalePart)));
            Assert.True(File.Exists(Path.Combine(directory, ownFreshWav)));
            Assert.True(File.Exists(Path.Combine(directory, userStaleWav)), "用户自己的旧 WAV 必须保留");
            Assert.True(File.Exists(Path.Combine(directory, userStalePart)), "用户自己的旧 .part 必须保留");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void MissingDirectory_IsBestEffort()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-missing-{Guid.NewGuid():N}");

        Assert.Equal((0, 0L), AudioConversionFiles.Measure(directory));
        Assert.Equal(0, AudioConversionFiles.Clear(directory));
        AudioConversionFiles.TryDeleteStale(directory, TimeSpan.FromDays(1));
        Assert.False(Directory.Exists(directory));
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-files-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
