using System.IO;
using System.Runtime.CompilerServices;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FlmConsole.UiTests;

/// <summary>
/// The transcription page must hand FLM a file it can decode: an m4a picked by
/// the user is converted first, the converted path is what goes on the wire,
/// and the temporary file is gone afterwards.
/// </summary>
public class TranscriptionPreprocessingTests
{
    private static string AacFixture => Path.Combine(AppContext.BaseDirectory, "Assets", "sample.m4a");

    [Fact]
    public async Task Transcribe_ReloadsAChatOnlyServerWithTheSpeechModel()
    {
        var host = new StubServerHost();
        host.SeedRunning(new ServeSettings { ChatModel = "qwen3:0.6b" });

        var client = new RecordingClient();
        var vm = CreateViewModel(client, new SilentNotifications(), host);
        vm.SelectedModel = new FlmModel { Tag = "r2t2:1.7b", IsInstalled = true, IsSpeechRecognition = true };
        vm.SetAudioFile(AacFixture);

        await vm.TranscribeCommand.ExecuteAsync(null);

        Assert.Equal("qwen3:0.6b", host.CurrentSettings?.ChatModel);
        Assert.Equal("r2t2:1.7b", host.CurrentSettings?.AsrModel);
        Assert.Single(client.Requests);
    }

    [Fact]
    public async Task Transcribe_KeepsAServerThatAlreadyHasTheSpeechModel()
    {
        var host = new StubServerHost();
        host.SeedRunning(new ServeSettings { AsrModel = "r2t2:1.7b" });

        var client = new RecordingClient();
        var vm = CreateViewModel(client, new SilentNotifications(), host);
        vm.SelectedModel = new FlmModel { Tag = "r2t2:1.7b", IsInstalled = true, IsSpeechRecognition = true };
        vm.SetAudioFile(AacFixture);

        await vm.TranscribeCommand.ExecuteAsync(null);

        Assert.Equal(0, host.StartCount);
        Assert.Single(client.Requests);
    }

    [Fact]
    public async Task Transcribe_ConvertsUnsupportedFileThenUploadsIt()
    {
        var client = new RecordingClient();
        var vm = CreateViewModel(client, new SilentNotifications());

        vm.SyncServerState(ServerState.Running);
        vm.SelectedModel = new FlmModel
        {
            Tag = "r2t2:1.7b",
            IsInstalled = true,
            IsSpeechRecognition = true,
        };

        vm.SetAudioFile(AacFixture);
        Assert.True(vm.HasAudioFile);
        Assert.True(vm.CanTranscribe, $"无法开始转写，状态：{vm.StatusText}");

        await vm.TranscribeCommand.ExecuteAsync(null);

        var request = Assert.Single(client.Requests);
        Assert.EndsWith(".wav", request.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(AacFixture, request.FilePath);
        Assert.Equal("sample.m4a", vm.AudioFileName);

        // The temp file only has to live as long as the request.
        Assert.False(File.Exists(request.FilePath), $"临时文件未删除：{request.FilePath}");

        Assert.Equal("完成", vm.StatusText);
        Assert.True(vm.HasResult);
        Assert.Single(vm.History);
    }

    [Fact]
    public async Task Transcribe_UploadsReadableFileAsIs()
    {
        var wave = Path.Combine(Path.GetTempPath(), $"flm-upload-{Guid.NewGuid():N}.wav");
        var tone = new SignalGenerator(44_100, 1)
        {
            Frequency = 440,
            Gain = 0.1f,
        }.Take(TimeSpan.FromSeconds(0.5));
        WaveFileWriter.CreateWaveFile16(wave, tone);

        var client = new RecordingClient();
        var vm = CreateViewModel(client, new SilentNotifications());

        vm.SyncServerState(ServerState.Running);
        vm.SelectedModel = new FlmModel { Tag = "whisper:1.5b", IsInstalled = true, IsSpeechRecognition = true };

        try
        {
            vm.SetAudioFile(wave);
            await vm.TranscribeCommand.ExecuteAsync(null);

            var request = Assert.Single(client.Requests);
            Assert.Equal(wave, request.FilePath);
            Assert.True(File.Exists(wave), "原文件不能被删除");
        }
        finally
        {
            File.Delete(wave);
        }
    }

    [Fact]
    public void SetAudioFile_TrustsContentOverExtension()
    {
        // A dropped .bin that is really AAC: the server sniffs bytes, so the
        // page must accept it (and convert it) rather than refuse the suffix.
        var disguised = Path.Combine(Path.GetTempPath(), $"flm-disguised-{Guid.NewGuid():N}.bin");
        File.Copy(AacFixture, disguised);

        try
        {
            var notifications = new RecordingNotifications();
            var vm = CreateViewModel(new RecordingClient(), notifications);

            vm.SetAudioFile(disguised);

            Assert.True(vm.HasAudioFile);
            Assert.Empty(notifications.Messages);
        }
        finally
        {
            File.Delete(disguised);
        }
    }

    [Fact]
    public void SetAudioFile_RejectsContentItCannotIdentify()
    {
        var notAudio = Path.Combine(Path.GetTempPath(), $"flm-text-{Guid.NewGuid():N}.wav");
        File.WriteAllText(notAudio, "this is not audio");

        try
        {
            var notifications = new RecordingNotifications();
            var vm = CreateViewModel(new RecordingClient(), notifications);

            vm.SetAudioFile(notAudio);

            Assert.False(vm.HasAudioFile);
            var warning = Assert.Single(notifications.Messages);
            Assert.Equal("warning", warning.Kind);
        }
        finally
        {
            File.Delete(notAudio);
        }
    }

    [Fact]
    public async Task Transcribe_ReportsAnInvoluntaryCancellationAsFailure()
    {
        // HttpClient reports its own timeout as TaskCanceledException; showing
        // "已取消" made a long Whisper job look like the user stopped it.
        var client = new RecordingClient { Failure = new TaskCanceledException("request timed out") };
        var vm = CreateViewModel(client, new SilentNotifications());
        vm.SelectedModel = new FlmModel { Tag = "whisper:1.5b", IsInstalled = true, IsSpeechRecognition = true };
        vm.SetAudioFile(AacFixture);

        await vm.TranscribeCommand.ExecuteAsync(null);

        Assert.Equal("失败", vm.StatusText);
    }

    [Fact]
    public async Task Transcribe_StartsTheServerWhenItIsStopped()
    {
        var host = new StubServerHost();
        var client = new RecordingClient();
        var vm = CreateViewModel(client, new SilentNotifications(), host);

        vm.SelectedModel = new FlmModel { Tag = "r2t2:1.7b", IsInstalled = true, IsSpeechRecognition = true };
        vm.SetAudioFile(AacFixture);

        Assert.True(vm.CanTranscribe, "服务未运行时也应能开始转写");

        await vm.TranscribeCommand.ExecuteAsync(null);

        Assert.Equal(ServerState.Running, host.State);
        Assert.Equal("r2t2:1.7b", host.CurrentSettings?.AsrModel);
        Assert.Single(client.Requests);
        Assert.Equal("完成", vm.StatusText);
    }

    [Fact]
    public async Task Transcribe_AutoSavesWhenOutputDirectoryIsSet()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"flm-autosave-{Guid.NewGuid():N}");
        try
        {
            var client = new RecordingClient();
            var vm = CreateViewModel(client, new SilentNotifications());
            vm.SelectedModel = new FlmModel { Tag = "r2t2:1.7b", IsInstalled = true, IsSpeechRecognition = true };
            vm.OutputDirectory = directory;
            vm.SetAudioFile(AacFixture);

            await vm.TranscribeCommand.ExecuteAsync(null);

            // sample.m4a + response_format=json -> sample.json
            var saved = Path.Combine(directory, "sample.json");
            Assert.True(File.Exists(saved), $"没有自动保存到 {saved}");
            Assert.Contains("测试文本", File.ReadAllText(saved));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static TranscriptionViewModel CreateViewModel(
        RecordingClient client,
        INotificationService notifications,
        StubServerHost? host = null) =>
        new(
            client,
            new StubCatalog(),
            notifications,
            new MemorySettings(),
            new AudioPreprocessor(),
            host ?? new StubServerHost(),
            NullLogger<TranscriptionViewModel>.Instance);

    private sealed class StubCatalog : IModelCatalog
    {
        public IReadOnlyList<FlmModel> Models { get; } = [];

        public IReadOnlyList<FlmModel> Installed { get; } = [];

        public DateTimeOffset? LoadedAt => null;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<FlmModel>> GetAsync(
            bool forceReload = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FlmModel>>([]);
    }

    private sealed class RecordingClient : IFlmServerClient
    {
        public List<TranscriptionRequest> Requests { get; } = [];

        /// <summary>Thrown instead of yielding a result, for failure-path tests.</summary>
        public Exception? Failure { get; init; }

        public FlmServerOptions Options { get; } = new();

        public void Reconfigure(FlmServerOptions options)
        {
        }

        public Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<HealthStatus?>(null);

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.14");

        public Task<IReadOnlyList<ServerModelInfo>> GetModelsAsync(
            bool installedOnly = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ServerModelInfo>>([]);

        public Task<DeviceSnapshot?> GetDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<DeviceSnapshot?>(null);

        public Task<IReadOnlyList<LoadedModel>> GetRunningModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LoadedModel>>([]);

        public IAsyncEnumerable<ChatStreamChunk> StreamChatAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            EmptyChatStream(cancellationToken);

        private static async IAsyncEnumerable<ChatStreamChunk> EmptyChatStream(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<ChatCompletionResult> CompleteChatAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatCompletionResult(false, "not used", null, null, null));

        public async IAsyncEnumerable<TranscriptionChunk> TranscribeAsync(
            TranscriptionRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Failure is not null)
            {
                throw Failure;
            }

            await Task.CompletedTask;
            yield return TranscriptionChunk.Final("测试文本");
        }
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<(string Kind, string Title, string? Detail)> Messages { get; } = [];

        public event EventHandler<ToastMessage>? Raised
        {
            add { }
            remove { }
        }

        public void Info(string title, string? detail = null) => Messages.Add(("info", title, detail));

        public void Success(string title, string? detail = null) => Messages.Add(("success", title, detail));

        public void Warning(string title, string? detail = null) => Messages.Add(("warning", title, detail));

        public void Error(string title, string? detail = null) => Messages.Add(("error", title, detail));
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



