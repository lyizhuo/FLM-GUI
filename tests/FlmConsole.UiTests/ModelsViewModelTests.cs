using System.Net.Http;
using FlmConsole.Core.Http;
using System.IO;
using FlmConsole.Core.Models;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Exercises the model library view model against the installed flm, without any
/// window: filtering, grouping, counts and search are pure view-model behaviour.
/// </summary>
public class ModelsViewModelTests
{
    private static readonly bool FlmAvailable =
        new FlmLocator(NullLogger<FlmLocator>.Instance).ExecutablePath is not null;

    private static (ModelsViewModel Vm, RecordingDownloads Downloads) CreateViewModel()
    {
        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        var downloads = new RecordingDownloads();
        var catalog = new FlmConsole.App.Services.ModelCatalog(
            cli, NullLogger<FlmConsole.App.Services.ModelCatalog>.Instance);
        var vm = new ModelsViewModel(
            catalog,
            downloads,
            new FlmServerClient(new HttpClient { BaseAddress = new Uri("http://127.0.0.1:52625") }),
            new NoServer(),
            new NullNotifications(),
            new ConstantPath(),
            new MemorySettings(),
            NullLogger<ModelsViewModel>.Instance);

        return (vm, downloads);
    }

    private static async Task<ModelsViewModel> LoadedAsync()
    {
        var (vm, _) = CreateViewModel();
        await vm.ActivateAsync();
        return vm;
    }

    [Fact]
    public async Task Load_PopulatesCatalogueAndCounts()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();

        Assert.NotEmpty(vm.VisibleModels);
        Assert.Equal(vm.VisibleModels.Count, vm.KindFilters[0].Count);
        Assert.Contains("个模型", vm.ResultSummary);
        Assert.False(vm.IsLoadingCards);
        Assert.Empty(vm.LoadingText);
    }

    [Fact]
    public async Task InstallFilter_SplitsInstalledFromMissing()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();
        var all = vm.VisibleModels.Count;

        await vm.SelectInstallFilterCommand.ExecuteAsync(
            vm.InstallFilter.First(c => c.Key == "installed"));
        var installed = vm.VisibleModels.Count;

        await vm.SelectInstallFilterCommand.ExecuteAsync(
            vm.InstallFilter.First(c => c.Key == "not-installed"));
        var missing = vm.VisibleModels.Count;

        Assert.Equal(all, installed + missing);
        Assert.All(vm.VisibleModels, m => Assert.False(m.IsInstalled));
    }

    [Fact]
    public async Task KindFilter_ShowsOnlyThatKind()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();
        var asrChip = vm.KindFilters.First(c => c.Key == "asr");

        if (asrChip.Count is 0)
        {
            return; // this machine has no ASR entry in the catalogue
        }

        await vm.SelectKindFilterCommand.ExecuteAsync(asrChip);

        Assert.NotEmpty(vm.VisibleModels);
        Assert.All(vm.VisibleModels, m => Assert.True(m.Model.IsSpeechRecognition));
    }

    [Fact]
    public async Task LabGrouping_ListsEveryPublisher()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();

        await vm.SetGroupingCommand.ExecuteAsync("lab");

        Assert.True(vm.IsGroupedByLab);
        Assert.True(vm.LabFilters.Count > 1, "按厂商分组应产生多个厂商");
        // The first chip is the "all" aggregate.
        Assert.Equal("all", vm.LabFilters[0].Key);
        Assert.Equal(vm.VisibleModels.Count, vm.LabFilters[0].Count);
    }

    [Fact]
    public async Task LabFilter_NarrowsToThatPublisher()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();
        await vm.SetGroupingCommand.ExecuteAsync("lab");

        var alibaba = vm.LabFilters.FirstOrDefault(c => c.Key == "Alibaba");
        if (alibaba is null)
        {
            return;
        }

        await vm.SelectLabFilterCommand.ExecuteAsync(alibaba);

        Assert.NotEmpty(vm.VisibleModels);
        Assert.All(vm.VisibleModels, m => Assert.Equal("Alibaba", m.Model.Lab));
        // Qwen models are all Alibaba's.
        Assert.All(vm.VisibleModels, m => Assert.StartsWith("qwen", m.Model.Family, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Search_MatchesTagAndFamily()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();

        vm.SearchText = "qwen";
        // The debounce timer never ticks off the UI thread, so filter directly.
        await vm.SelectInstallFilterCommand.ExecuteAsync(vm.InstallFilter[0]);

        Assert.NotEmpty(vm.VisibleModels);
        Assert.All(vm.VisibleModels, m =>
            Assert.True(m.Tag.Contains("qwen", StringComparison.OrdinalIgnoreCase) ||
                        m.Model.Family.Contains("qwen", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Search_NoMatch_EmptiesList()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();

        vm.SearchText = "definitely-not-a-model-xyz";
        await vm.SelectInstallFilterCommand.ExecuteAsync(vm.InstallFilter[0]);

        Assert.Empty(vm.VisibleModels);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.IsLoadingCards);
    }

    [Fact]
    public async Task SwitchingBackToKind_RestoresTypeChips()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();

        await vm.SetGroupingCommand.ExecuteAsync("lab");
        Assert.True(vm.IsGroupedByLab);

        await vm.SetGroupingCommand.ExecuteAsync("kind");
        Assert.True(vm.IsGroupedByKind);
        Assert.False(vm.IsGroupedByLab);
    }

    [Fact]
    public async Task Detail_OpensAndCloses()
    {
        if (!FlmAvailable)
        {
            return;
        }

        var vm = await LoadedAsync();
        var card = vm.VisibleModels.First();

        Assert.False(vm.IsDetailOpen);

        vm.OpenDetailCommand.Execute(card);
        Assert.True(vm.IsDetailOpen);
        Assert.Same(card, vm.SelectedModel);

        vm.CloseDetailCommand.Execute(null);
        Assert.False(vm.IsDetailOpen);
        Assert.Null(vm.SelectedModel);
    }

    [Fact]
    public void StreamingBadge_OnlyForStreamingCapableModels()
    {
        // Whisper: the catalog labels it realtime-transcription, but the server
        // only streams for r2t2, so the card must not advertise streaming.
        var whisper = new FlmModel
        {
            Tag = "whisper-v3:turbo",
            Name = "Whisper",
            Kind = FlmModelKind.Asr,
            Family = "whisper-v3",
            IsSpeechRecognition = true,
            SupportsStreamingTranscription = false,
            Labels = ["audio", "realtime-transcription", "transcription"],
            IsInstalled = true,
        };

        var r2t2 = whisper with
        {
            Tag = "r2t2:1.7b",
            Family = "r2t2",
            SupportsStreamingTranscription = true,
        };

        Assert.False(new ModelCardViewModel(whisper).ShowsStreamingBadge);
        Assert.True(new ModelCardViewModel(r2t2).ShowsStreamingBadge);
    }

    // ---- test doubles ----

    private sealed class RecordingDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } =
            new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged;

        public Task<bool> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default)
        {
            ProgressChanged?.Invoke(this, new DownloadProgress
            {
                Tag = tag,
                Percent = 100,
                State = DownloadState.Completed,
            });
            return Task.FromResult(true);
        }

        public Task<long?> EstimateAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(1_000_000_000);

        public Task RemoveAsync(string tag, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public void Cancel(string tag)
        {
        }
    }

    private sealed class NullNotifications : INotificationService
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

    private sealed class NoServer : FlmConsole.Core.Server.IFlmServerHost
    {
        public FlmConsole.Core.Server.ServerState State => FlmConsole.Core.Server.ServerState.Stopped;

        public IReadOnlyList<string> Arguments => [];

        public FlmConsole.Core.Server.ServeSettings? CurrentSettings => null;

        public event EventHandler<FlmConsole.Core.Server.ServerState>? StateChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<FlmConsole.Core.Cli.FlmOutputLine>? LogReceived
        {
            add { }
            remove { }
        }

        public Task<bool> StartAsync(FlmConsole.Core.Server.ServeSettings settings,
            CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        public AppSettings Current { get; private set; } = new();

        public AppSettings Load() => Current;

        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class ConstantPath : IModelPathService
    {
        public string CurrentPath => Path.Combine(Path.GetTempPath(), "flm-models");

        public ModelPathSource Source => ModelPathSource.Default;

        public string DefaultPath => CurrentPath;

        public Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(path);

        public Task ClearPathAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IReadOnlyDictionary<string, string> BuildChildEnvironment() =>
            new Dictionary<string, string>();
    }
}
