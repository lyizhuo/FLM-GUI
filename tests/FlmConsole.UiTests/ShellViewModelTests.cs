using System.IO;
using System.Net.Http;
using System.Reflection;
using FlmConsole.App.Services;
using FlmConsole.App.Theme;
using FlmConsole.App.ViewModels;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using FlmConsole.Core.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Shell behaviour that does not need a window: rail collapse, navigation state
/// and the settings that survive a restart.
/// </summary>
public class ShellViewModelTests
{
    private static readonly IReadOnlyList<FlmModel> TestModels =
    [
        new()
        {
            Tag = "qwen3:0.6b",
            Name = "Qwen3 0.6B",
            Kind = FlmModelKind.Llm,
            Parameters = "0.6B",
            ContextLength = 32768,
            IsInstalled = true,
            Files = ["model.bin"],
        },
        new()
        {
            Tag = "qwen3:4b",
            Name = "Qwen3 4B",
            Kind = FlmModelKind.Llm,
            Parameters = "4B",
            ContextLength = 32768,
            IsInstalled = false,
            Files = ["model.bin"],
        },
        new()
        {
            Tag = "hy-mt2:1.8b",
            Name = "Hy-MT2",
            Kind = FlmModelKind.Llm,
            Parameters = "1.8B",
            IsInstalled = true,
            Labels = ["translation", "single-turn"],
            Files = ["model.bin"],
        },
        new()
        {
            Tag = "r2t2:1.7b",
            Name = "R2T2",
            Kind = FlmModelKind.Asr,
            Parameters = "1.7B",
            IsInstalled = true,
            IsSpeechRecognition = true,
            SupportsStreamingTranscription = true,
            Files = ["model.bin"],
        },
        new()
        {
            Tag = "nomic:embed",
            Name = "Nomic Embed",
            Kind = FlmModelKind.Embedding,
            Parameters = "137M",
            IsInstalled = true,
            Files = ["model.bin"],
        },
    ];

    private static HttpClient CreateHttpClient() => new()
    {
        BaseAddress = new Uri("http://127.0.0.1:52625"),
    };

    private static MainViewModel CreateShell(
        IModelDownloadService? downloads = null,
        IUpdateService? updates = null,
        IModelCatalog? catalog = null)
    {
        var notifications = new QuietNotifications();
        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        catalog ??= new FakeCatalog(TestModels);
        var validation = new NpuValidationCache(cli, NullLogger<NpuValidationCache>.Instance);
        var client = new FlmServerClient(CreateHttpClient());
        downloads ??= new NoDownloads();

        return new MainViewModel(
            new FixedTheme(),
            notifications,
            new NoServerHost(),
            client,
            downloads,
            new TempPath(),
            new OverviewViewModel(catalog, new FakeValidation(), new NoServerHost(), new TempPath(),
                new NoUpdates(), NullLogger<OverviewViewModel>.Instance),
            new ModelsViewModel(catalog, downloads, client, new NoServerHost(), notifications, new TempPath(),
                new MemorySettings(), NullLogger<ModelsViewModel>.Instance),
            new TranscriptionViewModel(client, catalog, notifications, new MemorySettings(),
                new AudioPreprocessor(), new StubServerHost(), NullLogger<TranscriptionViewModel>.Instance),
            new TranslationViewModel(client, catalog, new NoServerHost(), notifications,
                NullLogger<TranslationViewModel>.Instance),
            new ChatViewModel(client, catalog, new StubServerHost(), notifications,
                NullLogger<ChatViewModel>.Instance),
            new ServerViewModel(new NoServerHost(), client, catalog, notifications,
                NullLogger<ServerViewModel>.Instance),
            new StorageViewModel(new TempPath(), cli, catalog, validation, notifications,
                new MemorySettings(), NullLogger<StorageViewModel>.Instance),
            new SettingsViewModel(updates ?? new NoUpdates(), locator, new FixedTheme(), notifications, cli,
                new NoServerHost(), new MemorySettings(), validation, NullLogger<SettingsViewModel>.Instance),
            new StubSystemMetricsSampler(),
            NullLogger<MainViewModel>.Instance);
    }

    private static OverviewViewModel CreateOverview(
        IFlmServerHost host,
        IModelCatalog? catalog = null,
        IUpdateService? updates = null) =>
        new(catalog ?? new FakeCatalog(TestModels), new FakeValidation(), host, new TempPath(),
            updates ?? new NoUpdates(), NullLogger<OverviewViewModel>.Instance);

    private static ServerViewModel CreateServer(
        IFlmServerHost host,
        IModelCatalog? catalog = null,
        INotificationService? notifications = null) =>
        new(host, new FlmServerClient(CreateHttpClient()), catalog ?? new FakeCatalog(TestModels),
            notifications ?? new RecordingNotifications(), NullLogger<ServerViewModel>.Instance);

    [Fact]
    public void Rail_StartsExpanded()
    {
        var shell = CreateShell();

        Assert.True(shell.IsRailExpanded);
    }

    [Fact]
    public void ToggleRail_Collapses()
    {
        var shell = CreateShell();

        shell.ToggleRailCommand.Execute(null);

        Assert.False(shell.IsRailExpanded);
    }

    [Fact]
    public void ToggleRail_TwiceRestores()
    {
        var shell = CreateShell();

        shell.ToggleRailCommand.Execute(null);
        shell.ToggleRailCommand.Execute(null);

        Assert.True(shell.IsRailExpanded);
    }

    [Fact]
    public void Navigation_HasEightDistinctPages()
    {
        var shell = CreateShell();

        Assert.Equal(8, shell.Navigation.Count);
        Assert.Equal(8, shell.Navigation.Select(n => n.Key).Distinct().Count());
        Assert.Equal(8, shell.Navigation.Select(n => n.Label).Distinct().Count());
        Assert.Contains(shell.Navigation, n => n.Key == "translate");
    }

    [Fact]
    public async Task Navigation_SelectingItemActivatesItsPage()
    {
        var shell = CreateShell();
        var modelsItem = shell.Navigation.First(n => n.Key == "models");

        await shell.NavigateCommand.ExecuteAsync(modelsItem);

        Assert.Same(modelsItem, shell.SelectedNavigation);
        Assert.Same(modelsItem.Page, shell.CurrentPage);
        Assert.Equal("模型库", shell.PageTitle);
        Assert.True(modelsItem.IsActive);
    }

    [Fact]
    public async Task Navigation_OnlyOneItemStaysActive()
    {
        var shell = CreateShell();

        await shell.NavigateCommand.ExecuteAsync(shell.Navigation[0]);
        var first = shell.Navigation[0];

        await shell.NavigateCommand.ExecuteAsync(shell.Navigation[3]);

        Assert.False(first.IsActive);
        Assert.True(shell.Navigation[3].IsActive);
    }

    [Fact]
    public async Task Navigation_SwitchesImmediatelyWhileActivationIsStillLoading()
    {
        var catalog = new GatedCatalog(TestModels);
        var shell = CreateShell(catalog: catalog);
        var modelsItem = shell.Navigation.First(n => n.Key == "models");
        var overviewItem = shell.Navigation.First(n => n.Key == "overview");

        var first = shell.NavigateCommand.ExecuteAsync(modelsItem);
        Assert.Same(modelsItem.Page, shell.CurrentPage);
        Assert.True(modelsItem.IsActive);

        // The second click switches the UI at once instead of being swallowed
        // while the previous page is still loading.
        var second = shell.NavigateCommand.ExecuteAsync(overviewItem);
        Assert.Same(overviewItem.Page, shell.CurrentPage);

        catalog.Release();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(overviewItem.Page, shell.CurrentPage);
        Assert.True(shell.Models.IsInitialized);
        Assert.True(shell.Overview.IsInitialized);
    }

    [Fact]
    public void Settings_MinimizeToTray_Persists()
    {
        var store = new MemorySettings();
        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        var validation = new NpuValidationCache(cli, NullLogger<NpuValidationCache>.Instance);
        var vm = new SettingsViewModel(new NoUpdates(), locator, new FixedTheme(), new QuietNotifications(), cli,
            new NoServerHost(), store, validation, NullLogger<SettingsViewModel>.Instance);

        // Off by default in the fresh store, so flipping it must be visible there.
        vm.MinimizeToTray = false;
        Assert.False(store.SaveCount == 0);
        Assert.False(store.Current.MinimizeToTray);
    }

    [Fact]
    public async Task Launcher_AllowsLeavingTypesUnloaded()
    {
        var shell = CreateShell();
        await shell.InitializeAsync();

        Assert.True(shell.Overview.LaunchSlots.Count > 0);
        Assert.All(shell.Overview.LaunchSlots,
            slot => Assert.Contains(slot.Choices, choice => choice.IsNone));
        Assert.All(shell.Overview.LaunchSlots,
            slot => Assert.True(slot.SelectedChoice?.IsNone));

        // Every type starts at "不加载"; the user must opt into at least one.
        Assert.False(shell.Overview.CanStartService);
        Assert.False(shell.Overview.StartServiceCommand.CanExecute(null));

        var slotToLoad = shell.Overview.LaunchSlots[0];
        slotToLoad.SelectedChoice = slotToLoad.Choices.First(choice => !choice.IsNone);

        Assert.True(shell.Overview.CanStartService);
        Assert.True(shell.Overview.StartServiceCommand.CanExecute(null));

        foreach (var slot in shell.Overview.LaunchSlots)
        {
            slot.SelectedChoice = LaunchSlotChoice.None;
        }

        Assert.False(shell.Overview.CanStartService);
        Assert.False(shell.Overview.StartServiceCommand.CanExecute(null));
    }

    [Fact]
    public async Task Overview_LauncherExcludesTranslationModelsAndLocksStartByState()
    {
        var host = new TestServerHost();
        var vm = CreateOverview(host);
        await vm.ActivateAsync();

        var llm = vm.LaunchSlots.Single(s => s.Key == "llm");
        Assert.DoesNotContain(llm.Choices, c => c.Model?.IsTranslation == true);
        Assert.Contains(llm.Choices, c => c.Model?.Tag == "qwen3:0.6b");
        Assert.Contains(vm.LaunchSlots, s => s.Key == "asr");

        Assert.False(vm.CanStartService);
        llm.SelectedChoice = llm.Choices.First(c => c.Model?.Tag == "qwen3:0.6b");
        Assert.True(vm.CanStartService);

        // Another page is starting the server: start is locked, stop cancels.
        host.SetState(ServerState.Starting, new ServeSettings { ChatModel = "qwen3:0.6b" });
        vm.SyncServerState(ServerState.Starting, host.CurrentSettings);
        Assert.True(vm.IsStartingService);
        Assert.False(vm.CanStartService);
        Assert.False(vm.StartServiceCommand.CanExecute(null));
        Assert.True(vm.StopServiceCommand.CanExecute(null));

        host.SetState(ServerState.Running, host.CurrentSettings);
        vm.SyncServerState(ServerState.Running, host.CurrentSettings);
        Assert.False(vm.CanStartService);
        Assert.False(vm.StartServiceCommand.CanExecute(null));
        Assert.True(vm.StopServiceCommand.CanExecute(null));

        host.SetState(ServerState.Stopped);
        vm.SyncServerState(ServerState.Stopped, null);
        Assert.True(vm.CanStartService);
        Assert.True(vm.StartServiceCommand.CanExecute(null));
        Assert.False(vm.StopServiceCommand.CanExecute(null));
    }

    [Fact]
    public async Task Overview_StartServiceUsesSelectedSlotsAndCancellationResetsState()
    {
        var host = new TestServerHost();
        var vm = CreateOverview(host);
        await vm.ActivateAsync();
        var llm = vm.LaunchSlots.Single(s => s.Key == "llm");
        llm.SelectedChoice = llm.Choices.First(c => c.Model?.Tag == "qwen3:0.6b");

        await vm.StartServiceCommand.ExecuteAsync(null);

        Assert.Equal(1, host.StartCount);
        Assert.Equal("qwen3:0.6b", host.LastStartSettings?.ChatModel);
        Assert.Null(host.LastStartSettings?.AsrModel);
        Assert.Contains("服务运行中", vm.LaunchHint);

        var cancellingHost = new TestServerHost { StartFailure = new OperationCanceledException() };
        var cancelling = CreateOverview(cancellingHost);
        await cancelling.ActivateAsync();
        var cancellingLlm = cancelling.LaunchSlots.Single(s => s.Key == "llm");
        cancellingLlm.SelectedChoice = cancellingLlm.Choices.First(c => c.Model is not null);

        await cancelling.StartServiceCommand.ExecuteAsync(null);

        Assert.Equal("启动已取消", cancelling.LaunchHint);
        Assert.False(cancelling.IsStartingService);
        Assert.True(cancelling.CanStartService);
    }

    [Fact]
    public async Task Overview_ActivationDoesNotWaitForUpdateCheck()
    {
        var pending = new TaskCompletionSource<UpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = CreateOverview(new TestServerHost(), updates: new PendingUpdates(pending.Task));

        await vm.ActivateAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(vm.IsInitialized);
        Assert.NotEmpty(vm.LaunchSlots);
        Assert.Equal("—", vm.InstalledVersion);

        pending.SetResult(new UpdateCheckResult("1.0.16", null, false, null));
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (vm.InstalledVersion != "v1.0.16" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal("v1.0.16", vm.InstalledVersion);
    }

    [Fact]
    public async Task Overview_ReactivateRefreshesInstalledVersion()
    {
        var updates = new VersionUpdates { Installed = "1.0.14" };
        var vm = CreateOverview(new TestServerHost(), updates: updates);

        await vm.ActivateAsync();
        Assert.Equal("v1.0.14", vm.InstalledVersion);

        updates.Installed = "1.0.16";
        await vm.ActivateAsync();

        Assert.Equal("v1.0.16", vm.InstalledVersion);
    }

    [Fact]
    public async Task Server_RejectsInvalidPortAndHostWithoutStarting()
    {
        var host = new TestServerHost();
        var notifications = new RecordingNotifications();
        var vm = CreateServer(host, notifications: notifications);

        vm.Port = 70000;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(0, host.StartCount);
        Assert.Contains(notifications.Messages, m => m.Title == "端口无效");

        vm.Port = 52625;
        vm.HostName = "bad host";
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(0, host.StartCount);
        Assert.Contains(notifications.Messages, m => m.Title == "Host 无效");

        vm.HostName = "127.0.0.1";
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(1, host.StartCount);
    }

    [Fact]
    public async Task Server_ActivationBackfillsRunningConfiguration()
    {
        var host = new TestServerHost();
        var running = new ServeSettings
        {
            ChatModel = "qwen3:0.6b",
            AsrModel = "r2t2:1.7b",
            EmbeddingModel = "nomic:embed",
            Port = 53000,
            Host = "127.0.0.1",
            ContextLength = 16384,
            PowerMode = "balanced",
            QueueLength = 4,
            MaxSockets = 6,
            Cors = false,
            Quiet = false,
            AutoModel = true,
            PrefixSlots = 8,
        };
        host.SetState(ServerState.Running, running);
        var vm = CreateServer(host);

        await vm.ActivateAsync();

        Assert.True(vm.IsRunning);
        Assert.Equal("qwen3:0.6b", vm.ChatModel?.Tag);
        Assert.Equal("r2t2:1.7b", vm.AsrModel?.Tag);
        Assert.Equal("nomic:embed", vm.EmbeddingModel?.Tag);
        Assert.Equal(53000, vm.Port);
        Assert.Equal(16384, vm.ContextLength);
        Assert.Equal("balanced", vm.PowerMode);
        Assert.Equal(4, vm.QueueLength);
        Assert.Equal(6, vm.MaxSockets);
        Assert.False(vm.CorsEnabled);
        Assert.False(vm.QuietMode);
        Assert.True(vm.AutoModelEnabled);
        Assert.True(vm.PrefixCacheEnabled);
        Assert.Equal("127.0.0.1:53000", vm.EndpointText);
    }

    [Fact]
    public void Server_StartingBlocksSecondStartButAllowsStop()
    {
        var host = new TestServerHost();
        host.SetState(ServerState.Starting, new ServeSettings { ChatModel = "qwen3:0.6b" });
        var vm = CreateServer(host);

        vm.SyncServerState(ServerState.Starting);

        Assert.True(vm.IsStarting);
        Assert.True(vm.ShowStopButton);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.True(vm.StopCommand.CanExecute(null));
        Assert.False(vm.RestartCommand.CanExecute(null));

        host.SetState(ServerState.Running, host.CurrentSettings);
        vm.SyncServerState(ServerState.Running);

        Assert.False(vm.IsStarting);
        Assert.True(vm.ShowStopButton);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.True(vm.StopCommand.CanExecute(null));
        Assert.True(vm.RestartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Server_StopSucceedsAndReturnsToStartableState()
    {
        var host = new TestServerHost();
        host.SetState(ServerState.Running, new ServeSettings { ChatModel = "qwen3:0.6b" });
        var vm = CreateServer(host);
        vm.SyncServerState(ServerState.Running);

        await vm.StopCommand.ExecuteAsync(null);

        Assert.Equal(1, host.StopCount);
        Assert.False(vm.IsRunning);
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.False(vm.StopCommand.CanExecute(null));
    }

    [Fact]
    public void Server_DeviceSnapshotUpdatesAndClearsLiveCounters()
    {
        var vm = CreateServer(new TestServerHost());

        vm.ApplyDeviceSnapshot(new DeviceSnapshot(
            [], null, AcceleratorBusy: true, QueuedRequests: 2, NpuAvailable: true, ActiveRequests: 3));

        Assert.Equal(3, vm.ActiveRequests);
        Assert.Equal(2, vm.QueuedRequests);
        Assert.True(vm.AcceleratorBusy);

        vm.ApplyDeviceSnapshot(null);

        Assert.Equal(0, vm.ActiveRequests);
        Assert.Equal(0, vm.QueuedRequests);
        Assert.False(vm.AcceleratorBusy);
    }

    [Fact]
    public void Server_EndpointNormalizesWildcardHosts()
    {
        var vm = CreateServer(new TestServerHost());

        vm.HostName = "0.0.0.0";
        Assert.Equal("127.0.0.1:52625", vm.EndpointText);
        Assert.Equal("http://127.0.0.1:52625/v1", vm.BaseUrl);

        vm.HostName = "*";
        Assert.Equal("127.0.0.1:52625", vm.EndpointText);

        vm.HostName = "::";
        Assert.Equal("[::1]:52625", vm.EndpointText);
        Assert.Equal("http://[::1]:52625/v1", vm.BaseUrl);

        vm.HostName = "localhost";
        Assert.Equal("localhost:52625", vm.EndpointText);
    }

    [Fact]
    public void TopBarActivity_TracksTranscriptionState()
    {
        var shell = CreateShell();

        Assert.False(shell.IsTranscriptionActivityVisible);

        shell.Transcription.SelectedModel = new FlmModel
        {
            Tag = "whisper-v3:turbo",
            IsInstalled = true,
            IsSpeechRecognition = true,
        };
        shell.Transcription.AudioFileName = "meeting.m4a";
        shell.Transcription.IsTranscribing = true;

        Assert.True(shell.IsTranscriptionActivityVisible);
        Assert.Equal("正在转写", shell.TranscriptionActivityTitle);
        Assert.True(shell.TranscriptionActivityRunning);
        Assert.Contains(shell.Overview.RecentActivity, line => line.Contains("转写开始"));

        shell.Transcription.StatusText = "完成";
        shell.Transcription.IsTranscribing = false;

        Assert.True(shell.IsTranscriptionActivityVisible);
        Assert.Equal("转写完成", shell.TranscriptionActivityTitle);
        Assert.True(shell.TranscriptionActivityDone);
        Assert.False(shell.TranscriptionActivityRunning);
        Assert.Contains(shell.Overview.RecentActivity, line => line.Contains("转写完成"));
    }

    [Fact]
    public void TopBarActivity_TracksDownloadProgress()
    {
        var downloads = new RaisingDownloads();
        var shell = CreateShell(downloads);
        var progress = new DownloadProgress
        {
            Tag = "qwen3:4b",
            Percent = 25,
            BytesDownloaded = 1024L * 1024 * 1024,
            BytesTotal = 4L * 1024 * 1024 * 1024,
            State = DownloadState.Downloading,
        };

        downloads.Raise(progress);

        Assert.True(shell.IsDownloadActivityVisible);
        Assert.Equal("下载模型", shell.DownloadActivityTitle);
        Assert.True(shell.DownloadActivityRunning);
        Assert.Equal(25, shell.DownloadActivityPercent, 0);

        downloads.Raise(progress with
        {
            Percent = 100,
            BytesDownloaded = progress.BytesTotal,
            State = DownloadState.Completed,
        });

        Assert.True(shell.IsDownloadActivityVisible);
        Assert.Equal("下载完成", shell.DownloadActivityTitle);
        Assert.True(shell.DownloadActivityDone);
        Assert.False(shell.DownloadActivityRunning);
    }

    [Fact]
    public void TopBarActivity_MergesConcurrentDownloadsAndKeepsFailureSummary()
    {
        var downloads = new RaisingDownloads();
        var shell = CreateShell(downloads);

        downloads.Raise(new DownloadProgress
        {
            Tag = "qwen3:4b",
            Percent = 20,
            BytesDownloaded = 2L * 1024 * 1024 * 1024,
            BytesTotal = 4L * 1024 * 1024 * 1024,
            State = DownloadState.Downloading,
        });
        downloads.Raise(new DownloadProgress
        {
            Tag = "r2t2:1.7b",
            Percent = 10,
            BytesDownloaded = 1L * 1024 * 1024 * 1024,
            BytesTotal = 2L * 1024 * 1024 * 1024,
            State = DownloadState.Downloading,
        });

        Assert.Equal("下载 2 个模型", shell.DownloadActivityTitle);
        Assert.True(shell.DownloadActivityRunning);
        Assert.Equal(16.67, shell.DownloadActivityPercent, 1);

        // One of two downloads fails: the merged card keeps running until the
        // batch drains instead of flashing a failure the next tick replaces.
        downloads.Raise(new DownloadProgress
        {
            Tag = "qwen3:4b",
            State = DownloadState.Failed,
            Message = "网络中断",
        });

        Assert.True(shell.IsDownloadActivityVisible);
        Assert.True(shell.DownloadActivityRunning);
        Assert.False(shell.DownloadActivityFailed);
        Assert.Equal("下载模型", shell.DownloadActivityTitle);

        downloads.Raise(new DownloadProgress
        {
            Tag = "r2t2:1.7b",
            Percent = 100,
            BytesDownloaded = 2L * 1024 * 1024 * 1024,
            BytesTotal = 2L * 1024 * 1024 * 1024,
            State = DownloadState.Completed,
        });

        Assert.False(shell.DownloadActivityRunning);
        Assert.True(shell.DownloadActivityFailed);
        Assert.Equal("下载完成 · 1 失败", shell.DownloadActivityTitle);
        Assert.Contains("失败 1", shell.DownloadActivityDetail);
        Assert.Contains("网络中断", shell.DownloadActivityDetail);
    }

    [Fact]
    public void TopBarActivity_SingleCancelledDownloadShowsCancelledState()
    {
        var downloads = new RaisingDownloads();
        var shell = CreateShell(downloads);

        downloads.Raise(new DownloadProgress { Tag = "qwen3:4b", State = DownloadState.Preparing });
        downloads.Raise(new DownloadProgress { Tag = "qwen3:4b", State = DownloadState.Cancelled });

        Assert.Equal("下载已取消", shell.DownloadActivityTitle);
        Assert.False(shell.DownloadActivityRunning);
        Assert.False(shell.DownloadActivityFailed);
        Assert.False(shell.DownloadActivityDone);
    }

    [Fact]
    public async Task TopBarActivity_TracksCoreUpdatePhases()
    {
        var updates = new ScriptedUpdateService();
        var shell = CreateShell(updates: updates);

        await shell.Settings.CheckForUpdatesCommand.ExecuteAsync(null);
        var install = shell.Settings.InstallUpdateCommand.ExecuteAsync(null);
        await updates.Started;
        updates.Raise(new FlmConsole.Core.Update.UpdateInstallProgress(
            FlmConsole.Core.Update.UpdateInstallStage.Downloading, 42, 16_000_000, 38_000_000));
        Assert.True(shell.IsUpdateActivityVisible);
        Assert.True(shell.UpdateActivityRunning);
        Assert.False(shell.IsUpdateActivityIndeterminate);
        Assert.Equal(42, shell.UpdateActivityPercent, 0);
        Assert.Contains("15 MB", shell.UpdateActivityDetail);
        Assert.Contains("36 MB", shell.UpdateActivityDetail);

        updates.Raise(new FlmConsole.Core.Update.UpdateInstallProgress(
            FlmConsole.Core.Update.UpdateInstallStage.Installing));
        Assert.True(shell.IsUpdateActivityVisible);
        Assert.True(shell.UpdateActivityRunning);
        Assert.True(shell.IsUpdateActivityIndeterminate);
        Assert.Contains("管理员", shell.UpdateActivityDetail);
        Assert.Empty(shell.UpdateActivityTime);

        updates.Complete();
        await install;
        Assert.False(shell.UpdateActivityRunning);
        Assert.True(shell.UpdateActivityDone);
    }

    [Fact]
    public void SystemMetrics_FillEveryLoadCard()
    {
        var shell = CreateShell();

        shell.Overview.ApplySystemMetrics(new SystemMetrics(
            CpuPercent: 12,
            MemoryUsedPercent: 60,
            MemoryAvailableBytes: 6_000_000_000,
            MemoryTotalBytes: 16_000_000_000,
            GpuName: "test gpu",
            GpuPercent: 8,
            NpuName: "test npu",
            NpuPercent: 44));

        Assert.Equal("44%", shell.Overview.NpuPercentText);
        Assert.True(shell.Overview.HasNpuUtilization);
        Assert.Equal("12%", shell.Overview.CpuPercentText);
        Assert.Equal("8%", shell.Overview.GpuPercentText);
        Assert.Equal("60%", shell.Overview.MemoryPercentText);
        Assert.Contains("test npu", shell.Overview.NpuFootprint);
        Assert.Equal("test gpu", shell.Overview.GpuFootprint);
        Assert.True(shell.Overview.HasGpuUtilization);
    }

    [Fact]
    public void DeviceSnapshot_KeepsWindowUtilizationAndAddsRequestCount()
    {
        var shell = CreateShell();

        shell.Overview.ApplySystemMetrics(new SystemMetrics(
            CpuPercent: 12, MemoryUsedPercent: 60, MemoryAvailableBytes: 0, MemoryTotalBytes: 16_000_000_000,
            GpuName: "test gpu", GpuPercent: 8, NpuName: "test npu", NpuPercent: 44));

        shell.Overview.ApplyDeviceSnapshot(new DeviceSnapshot(
            [], null, AcceleratorBusy: false, QueuedRequests: 0,
            NpuAvailable: true, ActiveRequests: 2));

        Assert.Equal("44%", shell.Overview.NpuPercentText);
        Assert.Equal("test npu · 活动请求 2", shell.Overview.NpuFootprint);
    }

    [Fact]
    public void DeviceFallback_ShowsNpuStatusInsteadOfAFakeZero()
    {
        var shell = CreateShell();

        // What the v1.0.14 fallback returns: no utilization, but real
        // availability and active-request count.
        shell.Overview.ApplyDeviceSnapshot(new DeviceSnapshot(
            [], null, AcceleratorBusy: false, QueuedRequests: 0,
            NpuAvailable: true, ActiveRequests: 2));

        Assert.Equal("NPU 状态", shell.Overview.NpuLabel);
        Assert.Equal("占用", shell.Overview.NpuPercentText);
        Assert.Equal("活动请求 2", shell.Overview.NpuFootprint);
        Assert.False(shell.Overview.HasNpuUtilization);
    }

    [Fact]
    public void PerfCard_StartsOnNpu()
    {
        var shell = CreateShell();

        Assert.Equal(PerfMetric.Npu, shell.PerfMetric);
        Assert.Equal("NPU 负载", shell.PerfLabel);
        Assert.Equal("—", shell.PerfValue);
        Assert.False(shell.HasPerfReadings);
    }

    [Fact]
    public void PerfCard_CyclesNpuGpuCpuMemory()
    {
        var shell = CreateShell();

        shell.CyclePerfMetricCommand.Execute(null);
        Assert.Equal(PerfMetric.Gpu, shell.PerfMetric);
        Assert.Equal("iGPU 负载", shell.PerfLabel);
        Assert.Equal("—", shell.PerfValue);

        shell.CyclePerfMetricCommand.Execute(null);
        Assert.Equal(PerfMetric.Cpu, shell.PerfMetric);
        Assert.Equal("CPU 负载", shell.PerfLabel);

        shell.CyclePerfMetricCommand.Execute(null);
        Assert.Equal(PerfMetric.Memory, shell.PerfMetric);
        Assert.Equal("内存占用", shell.PerfLabel);

        shell.CyclePerfMetricCommand.Execute(null);
        Assert.Equal(PerfMetric.Npu, shell.PerfMetric);
        Assert.Equal("NPU 状态", shell.PerfLabel);
    }

    [Fact]
    public async Task PerfCard_GpuUsesSamplerReadings()
    {
        var shell = CreateShell();
        shell.CyclePerfMetricCommand.Execute(null); // NPU -> iGPU

        Assert.Equal(PerfMetric.Gpu, shell.PerfMetric);
        Assert.Equal("iGPU 负载", shell.PerfLabel);
        Assert.Equal("—", shell.PerfValue);
        Assert.Equal("设备读数不可用", shell.PerfSub);
        Assert.False(shell.HasPerfReadings);

        var poll = typeof(MainViewModel).GetMethod("PollDevicesAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(poll);
        await ((Task)poll!.Invoke(shell, null)!).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("iGPU 负载", shell.PerfLabel);
        Assert.Equal("5%", shell.PerfValue);
        Assert.Equal("test gpu", shell.PerfSub);
        Assert.False(shell.HasPerfReadings);
    }

    [Fact]
    public void PerfCard_NoReadingsWhenServerStopped()
    {
        var shell = CreateShell();

        // The poller is what feeds readings; with the host stopped it clears.
        Assert.False(shell.HasPerfReadings);
        Assert.Equal("未运行", shell.PerfSub);
        Assert.Empty(shell.PerfHistory);
    }

    // ---- test doubles ----

    private sealed class FixedTheme : IThemeService
    {
        public AppTheme Current { get; private set; } = AppTheme.Light;

        public event EventHandler<AppTheme>? ThemeChanged
        {
            add { }
            remove { }
        }

        public void Apply(AppTheme theme) => Current = theme;

        public void Toggle() => Current = Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
    }

    private sealed class QuietNotifications : INotificationService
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

    private sealed class RecordingNotifications : INotificationService
    {
        public List<(string Kind, string Title, string? Detail)> Messages { get; } = [];

        public event EventHandler<ToastMessage>? Raised
        {
            add { }
            remove { }
        }

        public void Info(string title, string? detail = null) => Messages.Add(("Info", title, detail));

        public void Success(string title, string? detail = null) => Messages.Add(("Success", title, detail));

        public void Warning(string title, string? detail = null) => Messages.Add(("Warning", title, detail));

        public void Error(string title, string? detail = null) => Messages.Add(("Error", title, detail));
    }

    private sealed class NoServerHost : IFlmServerHost
    {
        public ServerState State => ServerState.Stopped;

        public IReadOnlyList<string> Arguments => [];

        public ServeSettings? CurrentSettings => null;

        public event EventHandler<ServerState>? StateChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<FlmOutputLine>? LogReceived
        {
            add { }
            remove { }
        }

        public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// A host whose state transitions the test controls, with a recorded start
    /// count so duplicate start attempts can be asserted against.
    /// </summary>
    private sealed class TestServerHost : IFlmServerHost
    {
        public ServerState State { get; private set; } = ServerState.Stopped;

        public IReadOnlyList<string> Arguments { get; private set; } = [];

        public ServeSettings? CurrentSettings { get; private set; }

        public int StartCount { get; private set; }

        public int StopCount { get; private set; }

        public ServeSettings? LastStartSettings { get; private set; }

        public Exception? StartFailure { get; set; }

        public event EventHandler<ServerState>? StateChanged;

        public event EventHandler<FlmOutputLine>? LogReceived
        {
            add { }
            remove { }
        }

        public void SetState(ServerState state, ServeSettings? settings = null)
        {
            State = state;
            if (settings is not null)
            {
                CurrentSettings = settings;
            }

            StateChanged?.Invoke(this, state);
        }

        public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
        {
            StartCount++;
            LastStartSettings = settings;
            if (StartFailure is not null)
            {
                return Task.FromException<bool>(StartFailure);
            }

            CurrentSettings = settings;
            Arguments = settings.ToArguments();
            State = ServerState.Running;
            StateChanged?.Invoke(this, ServerState.Running);
            return Task.FromResult(true);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCount++;
            State = ServerState.Stopped;
            StateChanged?.Invoke(this, ServerState.Stopped);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeCatalog : IModelCatalog
    {
        private readonly IReadOnlyList<FlmModel> _models;

        public FakeCatalog(IReadOnlyList<FlmModel> models) => _models = models;

        public IReadOnlyList<FlmModel> Models => _models;

        public IReadOnlyList<FlmModel> Installed => _models.Where(m => m.IsInstalled).ToList();

        public DateTimeOffset? LoadedAt { get; } = DateTimeOffset.Now;

        public string? LastError => null;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<FlmModel>> GetAsync(bool forceReload = false,
            CancellationToken cancellationToken = default) => Task.FromResult(_models);
    }

    /// <summary>A catalogue whose first read stays pending until the test releases it.</summary>
    private sealed class GatedCatalog : IModelCatalog
    {
        private readonly TaskCompletionSource<IReadOnlyList<FlmModel>> _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly IReadOnlyList<FlmModel> _models;

        public GatedCatalog(IReadOnlyList<FlmModel> models) => _models = models;

        public IReadOnlyList<FlmModel> Models => _models;

        public IReadOnlyList<FlmModel> Installed => _models.Where(m => m.IsInstalled).ToList();

        public DateTimeOffset? LoadedAt => _gate.Task.IsCompleted ? DateTimeOffset.Now : null;

        public string? LastError => null;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public void Release() => _gate.TrySetResult(_models);

        public Task<IReadOnlyList<FlmModel>> GetAsync(bool forceReload = false,
            CancellationToken cancellationToken = default) =>
            _gate.Task.IsCompleted ? Task.FromResult(_models) : _gate.Task;
    }

    private sealed class FakeValidation : INpuValidationCache
    {
        private static readonly ValidationReport Report = new()
        {
            Ready = true,
            Platform = "aie2p",
            HostPlatform = "windows",
        };

        public ValidationReport? Last => Report;

        public DateTimeOffset? LoadedAt => DateTimeOffset.Now;

        public string? Platform => Report.Platform;

        public Task<ValidationReport?> GetAsync(bool force = false,
            CancellationToken cancellationToken = default) => Task.FromResult<ValidationReport?>(Report);
    }

    private sealed class NoDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } = new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged
        {
            add { }
            remove { }
        }

        public Task<DownloadOutcome> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default) => Task.FromResult(DownloadOutcome.Completed);

        public Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public void Cancel(string tag)
        {
        }
    }

    private sealed class RaisingDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } =
            new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged;

        public void Raise(DownloadProgress progress) => ProgressChanged?.Invoke(this, progress);

        public Task<DownloadOutcome> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default) => Task.FromResult(DownloadOutcome.Completed);

        public Task<bool> RemoveAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public void Cancel(string tag)
        {
        }
    }

    private sealed class NoUpdates : IUpdateService
    {
        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.14");

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult("1.0.14", null, false, null));

        public Task<UpdateInstallResult> InstallAsync(
            FlmRelease release,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateInstallResult(false, "disabled"));
    }

    private sealed class VersionUpdates : IUpdateService
    {
        public string Installed { get; set; } = "1.0.14";

        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(Installed);

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult(Installed, null, false, null));

        public Task<UpdateInstallResult> InstallAsync(
            FlmRelease release,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateInstallResult(false, "disabled"));
    }

    private sealed class PendingUpdates(Task<UpdateCheckResult> check) : IUpdateService
    {
        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.14");

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) => check;

        public Task<UpdateInstallResult> InstallAsync(
            FlmRelease release,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateInstallResult(false, "disabled"));
    }

    /// <summary>
    /// Raises progress synchronously so the shell's dispatcher marshalling can
    /// be tested without an installer or a real download.
    /// </summary>
    private sealed class ScriptedUpdateService : IUpdateService
    {
        private IProgress<UpdateInstallProgress>? _progress;
        private readonly TaskCompletionSource _started = new();
        private readonly TaskCompletionSource<UpdateInstallResult> _finished = new();

        public Task Started => _started.Task;

        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.15");

        public Task<UpdateCheckResult> CheckAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult(
                "1.0.15",
                new FlmRelease { Version = "1.0.16" },
                true,
                null));

        public Task<UpdateInstallResult> InstallAsync(
            FlmRelease release,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            _progress = progress;
            _started.TrySetResult();
            return _finished.Task;
        }

        public void Raise(UpdateInstallProgress progress) =>
            _progress?.Report(progress);

        public void Complete() =>
            _finished.TrySetResult(new UpdateInstallResult(true, "安装完成。"));
    }

    private sealed class TempPath : IModelPathService
    {
        public string CurrentPath => Path.Combine(Path.GetTempPath(), "flm-models");

        public ModelPathSource Source => ModelPathSource.Default;

        public string DefaultPath => CurrentPath;

        public Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(path);

        public Task ClearPathAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IReadOnlyDictionary<string, string> BuildChildEnvironment() => new Dictionary<string, string>();
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        public AppSettings Current { get; private set; } = new();

        public int SaveCount { get; private set; }

        public AppSettings Load() => Current;

        public void Save(AppSettings settings)
        {
            Current = settings;
            SaveCount++;
        }
    }
}
