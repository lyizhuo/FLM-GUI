using System.IO;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Cli;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Exporting a finished transcript to the configured directory. This does not
/// need a server or a window: with a folder set, the command writes directly.
/// </summary>
public class TranscriptionExportTests
{
    [Fact]
    public void Export_WritesIntoConfiguredDirectoryAndNumbersDuplicates()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), "flm-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);

        try
        {
            var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
            var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
            var catalog = new FlmConsole.App.Services.ModelCatalog(
                cli, NullLogger<FlmConsole.App.Services.ModelCatalog>.Instance);
            var vm = new TranscriptionViewModel(
                client: null!,
                catalog,
                new SilentNotifications(),
                new MemorySettings(),
                new AudioPreprocessor(),
                new StubServerHost(),
                NullLogger<TranscriptionViewModel>.Instance)
            {
                Transcript = "第一行\n第二行",
                AudioFileName = "meeting.mp3",
                ResponseFormat = "json",
                OutputDirectory = outputDirectory,
            };

            vm.ExportTranscriptCommand.Execute(null);

            var first = Path.Combine(outputDirectory, "meeting.json");
            Assert.True(File.Exists(first), $"没有写入 {first}");
            Assert.Contains("第一行", File.ReadAllText(first));

            vm.ExportTranscriptCommand.Execute(null);

            var second = Path.Combine(outputDirectory, "meeting (2).json");
            Assert.True(File.Exists(second), $"第二次导出没有加序号：{second}");
        }
        finally
        {
            Directory.Delete(outputDirectory, recursive: true);
        }
    }

    [Fact]
    public void VerboseJson_UsesJsonExtension()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), "flm-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);

        try
        {
            var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
            var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
            var catalog = new FlmConsole.App.Services.ModelCatalog(
                cli, NullLogger<FlmConsole.App.Services.ModelCatalog>.Instance);
            var vm = new TranscriptionViewModel(
                client: null!,
                catalog,
                new SilentNotifications(),
                new MemorySettings(),
                new AudioPreprocessor(),
                new StubServerHost(),
                NullLogger<TranscriptionViewModel>.Instance)
            {
                Transcript = "{}",
                AudioFileName = "meeting.mp3",
                ResponseFormat = "verbose_json",
                OutputDirectory = outputDirectory,
            };

            vm.ExportTranscriptCommand.Execute(null);

            Assert.True(File.Exists(Path.Combine(outputDirectory, "meeting.json")));
        }
        finally
        {
            Directory.Delete(outputDirectory, recursive: true);
        }
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        public AppSettings Current { get; private set; } = new();

        public AppSettings Load() => Current;

        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class SilentNotifications : INotificationService
    {
        public event EventHandler<ToastMessage>? Raised
        {
            add { }
            remove { }
        }

        public void Info(string title, string? detail = null)
        {
        }

        public void Success(string title, string? detail = null)
        {
        }

        public void Warning(string title, string? detail = null)
        {
        }

        public void Error(string title, string? detail = null)
        {
        }
    }
}

