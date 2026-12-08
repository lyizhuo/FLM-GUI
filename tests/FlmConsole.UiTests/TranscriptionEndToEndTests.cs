using System.Net.Http;
using System.IO;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// End-to-end transcription against a running server.
/// </summary>
/// <remarks>
/// These talk to a real <c>flm serve</c> on the default port. They skip when
/// nothing is listening, so the suite still passes without a server, and they
/// never start one themselves: model loading has a visible cost on the NPU.
/// The collection keeps them serial, because FLM runs one request at a time.
/// </remarks>
[Collection("live-server")]
public class TranscriptionEndToEndTests
{
    /// <summary>An English FLEURS clip that ships with the FLM repository.</summary>
    private static string? SampleAudio
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(Path.GetTempPath(), "FLM-src", ".github", "script", "npu_test",
                    "assets", "asr_eval", "en-long-0.mp3"),
            };

            return candidates.FirstOrDefault(File.Exists);
        }
    }

    private static HttpClient CreateClient() => new()
    {
        BaseAddress = new Uri("http://127.0.0.1:52625"),
        Timeout = TimeSpan.FromMinutes(10),
    };

    private static async Task<bool> ServerIsUpAsync()
    {
        var client = new FlmServerClient(CreateClient());
        return await client.GetHealthAsync().ConfigureAwait(false) is not null;
    }

    [Fact]
    public async Task Health_ReachesRealServer()
    {
        if (!await ServerIsUpAsync())
        {
            return; // no server running; nothing to check
        }

        var client = new FlmServerClient(CreateClient());
        var health = await client.GetHealthAsync();

        Assert.NotNull(health);
        Assert.True(health!.IsReady);
        // v1.0.14 answers /v1/version with its own version string.
        Assert.True(health.StatusCode is >= 200 and < 300);
    }

    [Fact]
    public async Task Version_MatchesInstalledFlm()
    {
        if (!await ServerIsUpAsync())
        {
            return;
        }

        var client = new FlmServerClient(CreateClient());
        var version = await client.GetVersionAsync();

        Assert.NotNull(version);
        Assert.Matches(@"^\d+\.\d+\.\d+", version);
    }

    [Fact]
    public async Task Models_ListsCatalogueFromServer()
    {
        if (!await ServerIsUpAsync())
        {
            return;
        }

        var client = new FlmServerClient(CreateClient());
        var models = await client.GetModelsAsync(installedOnly: true);

        // v1.0.14 ignores the installed filter, so this returns the whole
        // catalogue; what matters is that the listing parses and carries
        // capability information.
        Assert.NotEmpty(models);
        Assert.All(models, m => Assert.False(string.IsNullOrWhiteSpace(m.Id)));
        Assert.Contains(models, m => m.Capabilities.Contains("audio"));
    }

    [Fact]
    public async Task Models_TranscriptionEntryTakesAudioOnly()
    {
        if (!await ServerIsUpAsync())
        {
            return;
        }

        var client = new FlmServerClient(CreateClient());
        var models = await client.GetModelsAsync();

        // Whisper is the transcription-only entry: audio in, no text input.
        var transcription = models.FirstOrDefault(m => m.IsTranscriptionOnly);

        if (transcription is null)
        {
            return; // no ASR model loaded on this server
        }

        Assert.Contains("audio", transcription.InputModalities);
        Assert.DoesNotContain("text", transcription.InputModalities);
    }

    [Fact]
    public async Task Transcribe_RealAudio_ReturnsText()
    {
        if (!await ServerIsUpAsync() || SampleAudio is not { } audio)
        {
            return;
        }

        // Use the transcription-only entry the server reports rather than
        // assuming a tag; a multimodal chat model also lists "audio".
        var client = new FlmServerClient(CreateClient());
        var models = await client.GetModelsAsync();
        var asr = models.FirstOrDefault(m => m.IsTranscriptionOnly);
        if (asr is null)
        {
            return;
        }

        var chunks = new List<TranscriptionChunk>();
        await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
        {
            FilePath = audio,
            Model = asr.Id,
            ResponseFormat = "json",
            Stream = false,
        }))
        {
            chunks.Add(chunk);
        }

        var text = chunks.FirstOrDefault(c => c.Kind == TranscriptionChunkKind.Final)?.Text;

        Assert.True(text is not null,
            $"未收到 Final 块。收到 {chunks.Count} 个块：{string.Join(" | ", chunks.Select(c => $"{c.Kind}:{c.Text}"))}");
        Assert.True(text!.Length > 20, $"转写文本过短：{text}");
    }

    [Fact]
    public async Task Transcribe_ViaViewModel_PopulatesTranscript()
    {
        if (!await ServerIsUpAsync() || SampleAudio is not { } audio)
        {
            return;
        }

        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        var client = new FlmServerClient(CreateClient());

        var catalog = new FlmConsole.App.Services.ModelCatalog(
            cli, NullLogger<FlmConsole.App.Services.ModelCatalog>.Instance);
        var vm = new TranscriptionViewModel(
            client,
            catalog,
            new SilentNotifications(),
            new MemorySettings(),
            new AudioPreprocessor(),
            new StubServerHost(),
            NullLogger<TranscriptionViewModel>.Instance);

        vm.SyncServerState(ServerState.Running);
        await vm.ActivateAsync();

        // The page only lists ASR models that are installed.
        Assert.NotEmpty(vm.AsrModels);

        vm.SetAudioFile(audio);
        Assert.True(vm.HasAudioFile);
        Assert.True(vm.CanTranscribe, "载入音频并选中模型后应可转写");

        await vm.TranscribeCommand.ExecuteAsync(null);

        Assert.True(vm.HasResult, $"未得到结果，状态：{vm.StatusText}");
        Assert.False(string.IsNullOrWhiteSpace(vm.Transcript));
        Assert.Equal("完成", vm.StatusText);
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

