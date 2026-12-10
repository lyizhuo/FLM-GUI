using System.IO;
using System.Net.Http;
using System.Windows;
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
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Shell behaviour that does not need a window: rail collapse, navigation state
/// and the settings that survive a restart.
/// </summary>
public class ShellViewModelTests
{
    private static MainViewModel CreateShell(IModelDownloadService? downloads = null)
    {
        var notifications = new QuietNotifications();
        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        var catalog = new ModelCatalog(cli, NullLogger<ModelCatalog>.Instance);
        var validation = new NpuValidationCache(cli, NullLogger<NpuValidationCache>.Instance);
        var client = new FlmServerClient(new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:52625"),
        });
        downloads ??= new NoDownloads();

        return new MainViewModel(
            new FixedTheme(),
            notifications,
            new NoServerHost(),
            client,
            downloads,
            new TempPath(),
            new OverviewViewModel(catalog, validation, new NoServerHost(), new TempPath(),
                new NoUpdates(), NullLogger<OverviewViewModel>.Instance),
            new ModelsViewModel(catalog, downloads, client, new NoServerHost(), notifications, new TempPath(),
                new MemorySettings(), NullLogger<ModelsViewModel>.Instance),
            new TranscriptionViewModel(client, catalog, notifications, new MemorySettings(),
                new AudioPreprocessor(), new StubServerHost(), NullLogger<TranscriptionViewModel>.Instance),
            new ChatViewModel(client, catalog, notifications, NullLogger<ChatViewModel>.Instance),
            new ServerViewModel(new NoServerHost(), client, catalog, notifications, NullLogger<ServerViewModel>.Instance),
            new StorageViewModel(new TempPath(), cli, catalog, validation, notifications,
                new MemorySettings(), NullLogger<StorageViewModel>.Instance),
            new SettingsViewModel(new NoUpdates(), locator, new FixedTheme(), notifications, cli,
                new NoServerHost(), new MemorySettings(), validation, NullLogger<SettingsViewModel>.Instance),
            new StubSystemMetricsSampler(),
            NullLogger<MainViewModel>.Instance);
    }

    [Fact]
    public void Rail_StartsExpanded()
    {
        var shell = CreateShell();

        Assert.True(shell.IsRailExpanded);
        Assert.Equal(232, shell.RailWidth.Value);
    }

    [Fact]
    public void ToggleRail_CollapsesToIconWidth()
    {
        var shell = CreateShell();

        shell.ToggleRailCommand.Execute(null);

        Assert.False(shell.IsRailExpanded);
        Assert.Equal(64, shell.RailWidth.Value);
    }

    [Fact]
    public void ToggleRail_TwiceRestoresWidth()
    {
        var shell = CreateShell();

        shell.ToggleRailCommand.Execute(null);
        shell.ToggleRailCommand.Execute(null);

        Assert.True(shell.IsRailExpanded);
        Assert.Equal(232, shell.RailWidth.Value);
    }

    [Fact]
    public void Navigation_HasSevenDistinctPages()
    {
        var shell = CreateShell();

        Assert.Equal(7, shell.Navigation.Count);
        Assert.Equal(7, shell.Navigation.Select(n => n.Key).Distinct().Count());
        Assert.Equal(7, shell.Navigation.Select(n => n.Label).Distinct().Count());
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
    public void PerfCard_CyclesThroughAllMetrics()
    {
        var shell = CreateShell();

        shell.CyclePerfMetricCommand.Execute(null);
        Assert.Equal(PerfMetric.Gpu, shell.PerfMetric);
        Assert.Equal("iGPU 负载", shell.PerfLabel);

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

    private sealed class NoDownloads : IModelDownloadService
    {
        public IReadOnlyDictionary<string, DownloadProgress> Active { get; } = new Dictionary<string, DownloadProgress>();

        public event EventHandler<DownloadProgress>? ProgressChanged
        {
            add { }
            remove { }
        }

        public Task<bool> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<long?> EstimateAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(null);

        public Task RemoveAsync(string tag, CancellationToken cancellationToken = default) => Task.CompletedTask;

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

        public Task<bool> DownloadAsync(string tag, bool useModelScope = false, bool force = false,
            CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<long?> EstimateAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(null);

        public Task RemoveAsync(string tag, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> CheckAsync(string tag, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public void Cancel(string tag)
        {
        }
    }

    private sealed class NoUpdates : FlmConsole.Core.Update.IUpdateService
    {
        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.14");

        public Task<FlmConsole.Core.Update.UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FlmConsole.Core.Update.UpdateCheckResult("1.0.14", null, false, null));

        public Task<FlmConsole.Core.Update.UpdateInstallResult> InstallAsync(
            FlmConsole.Core.Update.FlmRelease release,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new FlmConsole.Core.Update.UpdateInstallResult(false, "disabled"));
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






