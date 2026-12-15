using System.Net.Http;
using FlmConsole.Core.Http;
using System.IO;
using FlmConsole.Core.Models;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Server;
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

    [Fact]
    public async Task Download_Cancelled_DoesNotNotifyError()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: false)]);
        env.Downloads.NextOutcome = DownloadOutcome.Cancelled;
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();

        await env.Vm.DownloadCommand.ExecuteAsync(card);

        Assert.DoesNotContain(env.Notifications.Messages, m => m.Kind == "error");
        Assert.False(card.IsDownloading);
        Assert.Empty(env.Vm.ActiveDownloads);
        Assert.False(env.Vm.HasActiveDownloads);
        Assert.Equal(0, env.Catalog.ForceReloadCount);
    }

    [Fact]
    public async Task Download_Failed_NotifiesError()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: false)]);
        env.Downloads.NextOutcome = DownloadOutcome.Failed;
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();

        await env.Vm.DownloadCommand.ExecuteAsync(card);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Contains("下载失败", error.Title);
        Assert.False(card.IsDownloading);
        Assert.Equal(0, env.Catalog.ForceReloadCount);
    }

    [Fact]
    public async Task Download_Completed_RefreshesCardAndOpenDetail()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: false)]);
        env.Downloads.DownloadHandler = _ =>
        {
            env.Catalog.Models = [Model("qwen3:0.6b", installed: true)];
            return Task.FromResult(DownloadOutcome.Completed);
        };
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();
        env.Vm.OpenDetailCommand.Execute(card);

        await env.Vm.DownloadCommand.ExecuteAsync(card);

        Assert.Equal(1, env.Catalog.ForceReloadCount);
        var selected = env.Vm.SelectedModel;
        Assert.NotNull(selected);
        Assert.Equal("qwen3:0.6b", selected!.Tag);
        Assert.True(selected.Model.IsInstalled);
        Assert.True(env.Vm.IsDetailOpen);
        Assert.Same(selected, env.Vm.VisibleModels.Single());
        Assert.Empty(env.Vm.ActiveDownloads);
        Assert.False(env.Vm.HasActiveDownloads);
    }

    [Fact]
    public async Task Download_Concurrent_TracksBothCards()
    {
        var env = CreateFakeEnv(
        [
            Model("a:1b", installed: false),
            Model("b:1b", installed: false),
        ]);
        var gates = new Dictionary<string, TaskCompletionSource<DownloadOutcome>>(StringComparer.Ordinal);
        env.Downloads.DownloadHandler = tag =>
        {
            var tcs = new TaskCompletionSource<DownloadOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            gates[tag] = tcs;
            return tcs.Task;
        };
        await env.Vm.ActivateAsync();
        var cards = env.Vm.VisibleModels.ToList();

        var first = env.Vm.DownloadCommand.ExecuteAsync(cards[0]);
        var second = env.Vm.DownloadCommand.ExecuteAsync(cards[1]);

        Assert.Equal(2, gates.Count);
        Assert.Equal(2, env.Vm.ActiveDownloads.Count);
        Assert.True(env.Vm.HasActiveDownloads);
        Assert.All(cards, c => Assert.True(c.IsDownloading));

        gates["a:1b"].SetResult(DownloadOutcome.Cancelled);
        gates["b:1b"].SetResult(DownloadOutcome.Cancelled);
        await Task.WhenAll(first, second);

        Assert.Empty(env.Vm.ActiveDownloads);
        Assert.False(env.Vm.HasActiveDownloads);
        Assert.All(cards, c => Assert.False(c.IsDownloading));
    }

    [Fact]
    public async Task ApplyDownloadProgress_NullBytes_FormatsWithoutLeadingSlash()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: false)]);
        await env.Vm.ActivateAsync();

        env.Vm.ApplyDownloadProgress(new DownloadProgress
        {
            Tag = "qwen3:0.6b",
            Percent = 5,
            BytesDownloaded = null,
            BytesTotal = 10_000_000,
            State = DownloadState.Downloading,
        });

        Assert.Equal("0 / 10 MB", env.Vm.VisibleModels.Single().DownloadDetail);
    }

    [Fact]
    public async Task Refresh_FailedWithLastError_NotifiesAndKeepsCards()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        await env.Vm.ActivateAsync();
        env.Catalog.LastError = "flm list failed";

        await env.Vm.RefreshCommand.ExecuteAsync(null);

        var warning = Assert.Single(env.Notifications.Messages, m => m.Kind == "warning");
        Assert.Equal("读取模型目录失败", warning.Title);
        Assert.Equal("flm list failed", warning.Detail);
        Assert.NotEmpty(env.Vm.VisibleModels);
    }

    [Fact]
    public async Task Refresh_ForcedDuringLoad_IsNotDropped()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        var gate = new TaskCompletionSource<IReadOnlyList<FlmModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCall = true;
        env.Catalog.GetHandler = force =>
        {
            if (firstCall)
            {
                firstCall = false;
                entered.TrySetResult();
                return WaitFirst();
            }

            return Task.FromResult(env.Catalog.Models);

            async Task<IReadOnlyList<FlmModel>> WaitFirst() => await gate.Task.ConfigureAwait(false);
        };

        var activate = env.Vm.ActivateAsync();
        await entered.Task;
        var refresh = env.Vm.RefreshCommand.ExecuteAsync(null);
        gate.SetResult(env.Catalog.Models);
        await Task.WhenAll(activate, refresh);

        Assert.Equal(1, env.Catalog.ForceReloadCount);
        Assert.NotEmpty(env.Vm.VisibleModels);
    }

    [Theory]
    [InlineData("r2t2:1.7b", "asr")]
    [InlineData("embed:0.6b", "embed")]
    [InlineData("d3:1b", "decision")]
    [InlineData("qwen3:0.6b", "chat")]
    public async Task Load_ConfiguresMatchingServeSlotAndPreservesOthers(string tag, string slot)
    {
        var models = new List<FlmModel>
        {
            Model("qwen3:0.6b", installed: true),
            Model("r2t2:1.7b", installed: true, kind: FlmModelKind.Asr, speech: true),
            Model("embed:0.6b", installed: true, kind: FlmModelKind.Embedding),
            Model("d3:1b", installed: true, kind: FlmModelKind.Decision),
        };
        var env = CreateFakeEnv(models);
        env.Host.CurrentSettings = new ServeSettings
        {
            ChatModel = "old:1b",
            AsrModel = "old-asr:1b",
            EmbeddingModel = "old-emb:1b",
            DecisionModel = "old-d3:1b",
            Port = 12345,
            Host = "0.0.0.0",
        };
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single(m => m.Tag == tag);

        await env.Vm.LoadCommand.ExecuteAsync(card);

        Assert.Equal(1, env.Host.StartCount);
        var settings = env.Host.LastStartSettings;
        Assert.NotNull(settings);
        Assert.Equal(12345, settings!.Port);
        Assert.Equal("0.0.0.0", settings.Host);
        switch (slot)
        {
            case "asr":
                Assert.Equal(tag, settings.AsrModel);
                Assert.Equal("old:1b", settings.ChatModel);
                break;
            case "embed":
                Assert.Equal(tag, settings.EmbeddingModel);
                Assert.Equal("old:1b", settings.ChatModel);
                break;
            case "decision":
                Assert.Equal(tag, settings.DecisionModel);
                break;
            default:
                Assert.Equal(tag, settings.ChatModel);
                break;
        }

        Assert.Contains(env.Notifications.Messages, m => m.Kind == "success" && m.Title.Contains("已加载"));
    }

    [Fact]
    public async Task Load_Failure_NotifiesError()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        env.Host.StartResult = false;
        await env.Vm.ActivateAsync();

        await env.Vm.LoadCommand.ExecuteAsync(env.Vm.VisibleModels.Single());

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Contains("加载", error.Title);
    }

    [Fact]
    public async Task Load_Exception_NotifiesError()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        env.Host.StartException = new InvalidOperationException("port busy");
        await env.Vm.ActivateAsync();

        await env.Vm.LoadCommand.ExecuteAsync(env.Vm.VisibleModels.Single());

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Equal("port busy", error.Detail);
    }

    [Fact]
    public async Task Remove_Failure_NotifiesErrorWithoutReload()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        env.Downloads.RemoveResult = false;
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();

        await env.Vm.RemoveCommand.ExecuteAsync(card);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Contains("删除", error.Title);
        Assert.Equal(0, env.Catalog.ForceReloadCount);
        Assert.False(card.IsBusy);
    }

    [Fact]
    public async Task Remove_Success_ReloadsCatalogue()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();

        await env.Vm.RemoveCommand.ExecuteAsync(card);

        Assert.Equal(1, env.Catalog.ForceReloadCount);
        Assert.Contains(env.Notifications.Messages, m => m.Kind == "success" && m.Title.Contains("已删除"));
        Assert.False(card.IsBusy);
    }

    [Fact]
    public async Task Verify_Exception_NotifiesError()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        env.Downloads.CheckException = new InvalidOperationException("hash broken");
        await env.Vm.ActivateAsync();
        var card = env.Vm.VisibleModels.Single();

        await env.Vm.VerifyCommand.ExecuteAsync(card);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Contains("校验失败", error.Title);
        Assert.Equal("hash broken", error.Detail);
        Assert.False(card.IsBusy);
    }

    [Fact]
    public async Task Verify_Success_Notifies()
    {
        var env = CreateFakeEnv([Model("qwen3:0.6b", installed: true)]);
        await env.Vm.ActivateAsync();

        await env.Vm.VerifyCommand.ExecuteAsync(env.Vm.VisibleModels.Single());

        Assert.Contains(env.Notifications.Messages, m => m.Kind == "success" && m.Title.Contains("校验通过"));
    }

    private static FlmModel Model(
        string tag,
        bool installed,
        FlmModelKind kind = FlmModelKind.Llm,
        bool speech = false) => new()
    {
        Tag = tag,
        Name = tag,
        Kind = kind,
        Family = tag.Split(':')[0],
        IsInstalled = installed,
        IsSpeechRecognition = speech,
        SupportsStreamingTranscription = speech && tag.StartsWith("r2t2", StringComparison.Ordinal),
        Labels = ["chat"],
    };

    private static TestEnvironment CreateFakeEnv(IReadOnlyList<FlmModel> models)
    {
        var catalog = new FakeCatalog(models);
        var downloads = new FakeDownloads();
        var host = new FakeServerHost();
        var notifications = new RecordingNotifications();
        var vm = new ModelsViewModel(
            catalog,
            downloads,
            new FlmServerClient(new HttpClient()),
            host,
            notifications,
            new ConstantPath(),
            new MemorySettings(),
            NullLogger<ModelsViewModel>.Instance);
        return new TestEnvironment(vm, catalog, downloads, host, notifications);
    }

    // ---- test doubles ----

    private sealed record TestEnvironment(
        ModelsViewModel Vm,
        FakeCatalog Catalog,
        FakeDownloads Downloads,
        FakeServerHost Host,
        RecordingNotifications Notifications);

    private sealed class FakeCatalog(IReadOnlyList<FlmModel> models) : IModelCatalog
    {
        public IReadOnlyList<FlmModel> Models { get; set; } = models;

        public IReadOnlyList<FlmModel> Installed => Models.Where(m => m.IsInstalled).ToList();

        public DateTimeOffset? LoadedAt { get; set; } = DateTimeOffset.Now;

        public string? LastError { get; set; }

        public int ForceReloadCount { get; private set; }

        public Func<bool, Task<IReadOnlyList<FlmModel>>>? GetHandler { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<FlmModel>> GetAsync(
            bool forceReload = false,
            CancellationToken cancellationToken = default)
        {
            if (forceReload)
            {
                ForceReloadCount++;
            }

            return GetHandler is { } handler ? handler(forceReload) : Task.FromResult(Models);
        }
    }

    private sealed class FakeDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } =
            new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged
        {
            add { }
            remove { }
        }

        public DownloadOutcome NextOutcome { get; set; } = DownloadOutcome.Completed;

        public bool RemoveResult { get; set; } = true;

        public Exception? RemoveException { get; set; }

        public Exception? CheckException { get; set; }

        public Func<string, Task<DownloadOutcome>>? DownloadHandler { get; set; }

        public Task<DownloadOutcome> DownloadAsync(
            string tag,
            bool useModelScope = false,
            bool force = false,
            CancellationToken cancellationToken = default) =>
            DownloadHandler is { } handler ? handler(tag) : Task.FromResult(NextOutcome);

        public Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default)
        {
            if (RemoveException is not null)
            {
                throw RemoveException;
            }

            return Task.FromResult(RemoveResult);
        }

        public Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default)
        {
            if (CheckException is not null)
            {
                throw CheckException;
            }

            return Task.FromResult(true);
        }

        public void Cancel(string tag)
        {
        }
    }

    private sealed class FakeServerHost : FlmConsole.Core.Server.IFlmServerHost
    {
        public FlmConsole.Core.Server.ServerState State { get; set; } =
            FlmConsole.Core.Server.ServerState.Running;

        public IReadOnlyList<string> Arguments => [];

        public FlmConsole.Core.Server.ServeSettings? CurrentSettings { get; set; }

        public int StartCount { get; private set; }

        public FlmConsole.Core.Server.ServeSettings? LastStartSettings { get; private set; }

        public bool StartResult { get; set; } = true;

        public Exception? StartException { get; set; }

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

        public Task<bool> StartAsync(
            FlmConsole.Core.Server.ServeSettings settings,
            CancellationToken cancellationToken = default)
        {
            StartCount++;
            LastStartSettings = settings;
            if (StartException is not null)
            {
                throw StartException;
            }

            if (StartResult)
            {
                CurrentSettings = settings;
                State = FlmConsole.Core.Server.ServerState.Running;
            }

            return Task.FromResult(StartResult);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            State = FlmConsole.Core.Server.ServerState.Stopped;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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

    private sealed class RecordingDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } =
            new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged;

        public Task<DownloadOutcome> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default)
        {
            ProgressChanged?.Invoke(this, new DownloadProgress
            {
                Tag = tag,
                Percent = 100,
                State = DownloadState.Completed,
            });
            return Task.FromResult(DownloadOutcome.Completed);
        }

        public Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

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
