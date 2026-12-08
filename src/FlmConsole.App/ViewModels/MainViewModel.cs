using System.Windows;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.App.Theme;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels;

/// <summary>
/// One entry in the left navigation rail.
/// </summary>
public sealed partial class NavigationItem : ObservableObject
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public required string Icon { get; init; }

    [ObservableProperty]
    private string? _badge;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isBadgeAccent;

    public required PageViewModel Page { get; init; }
}

/// <summary>
/// Shell state: navigation, theme, server lifetime and the shared catalogue.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IThemeService _theme;
    private readonly INotificationService _notifications;
    private readonly IFlmServerHost _serverHost;
    private readonly IFlmServerClient _client;
    private readonly IModelDownloadService _downloads;
    private readonly IModelPathService _modelPath;
    private readonly ILogger<MainViewModel> _logger;
    private readonly DispatcherTimer _deviceTimer;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// Server and download services raise events from worker threads. All
    /// collections bound to the UI must be touched on this dispatcher; doing it
    /// directly throws "CollectionView … different thread" and kills the app.
    /// </summary>
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public MainViewModel(
        IThemeService theme,
        INotificationService notifications,
        IFlmServerHost serverHost,
        IFlmServerClient client,
        IModelDownloadService downloads,
        IModelPathService modelPath,
        OverviewViewModel overview,
        ModelsViewModel models,
        TranscriptionViewModel transcription,
        ChatViewModel chat,
        ServerViewModel server,
        StorageViewModel storage,
        SettingsViewModel settings,
        ILogger<MainViewModel> logger)
    {
        _theme = theme;
        _notifications = notifications;
        _serverHost = serverHost;
        _client = client;
        _downloads = downloads;
        _modelPath = modelPath;
        _logger = logger;

        Overview = overview;
        Models = models;
        Transcription = transcription;
        Chat = chat;
        Server = server;
        Storage = storage;
        Settings = settings;

        Navigation =
        [
            new NavigationItem { Key = "overview", Label = "总览", Icon = "\uE80F", Page = overview },
            new NavigationItem { Key = "models", Label = "模型库", Icon = "\uE8B7", Page = models },
            new NavigationItem { Key = "asr", Label = "语音转写", Icon = "\uE720", Page = transcription },
            new NavigationItem { Key = "chat", Label = "对话", Icon = "\uE8BD", Page = chat },
            new NavigationItem { Key = "server", Label = "服务与 API", Icon = "\uE968", Page = server },
            new NavigationItem { Key = "storage", Label = "存储与路径", Icon = "\uE8B7", Page = storage },
            new NavigationItem { Key = "settings", Label = "设置", Icon = "\uE713", Page = settings },
        ];

        foreach (var item in Navigation)
        {
            switch (item.Key)
            {
                case "server":
                    item.Badge = "OFF";
                    break;
                case "models":
                    item.Badge = null;
                    break;
            }
        }

        // The launcher's "详细配置" jumps to the server page; resolve the rail
        // item lazily because Navigation is filled below.
        overview.NavigateToServer = () =>
        {
            var server = Navigation.FirstOrDefault(n => n.Key == "server");
            if (server is not null)
            {
                _ = NavigateAsync(server);
            }
        };

        // “发送到对话” on the transcription page: put the text in the composer
        // and switch pages so the user can review it before sending.
        transcription.SendToChatRequested = text =>
        {
            var chat = Navigation.FirstOrDefault(n => n.Key == "chat");
            if (chat is null)
            {
                return;
            }

            Chat.SetDraft(text);
            _ = NavigateAsync(chat);
        };

        _deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceTimer.Tick += async (_, _) => await PollDevicesAsync().ConfigureAwait(true);

        _theme.ThemeChanged += (_, _) => OnPropertyChanged(nameof(IsDarkTheme));
        _serverHost.StateChanged += OnServerStateChanged;
        _notifications.Raised += OnToastRaised;
        _downloads.ProgressChanged += OnDownloadProgress;
    }

    // ---------------------------------------------------------------- pages

    public OverviewViewModel Overview { get; }

    public ModelsViewModel Models { get; }

    public TranscriptionViewModel Transcription { get; }

    public ChatViewModel Chat { get; }

    public ServerViewModel Server { get; }

    public StorageViewModel Storage { get; }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<NavigationItem> Navigation { get; }

    // ---------------------------------------------------------------- shell state

    [ObservableProperty]
    private NavigationItem? _selectedNavigation;

    [ObservableProperty]
    private PageViewModel? _currentPage;

    [ObservableProperty]
    private string _pageTitle = "总览";

    [ObservableProperty]
    private string _pageSubtitle = "FastFlowLM 运行时、模型与服务的集中控制台";

    [ObservableProperty]
    private string _serverStatusText = "已停止";

    [ObservableProperty]
    private bool _isServerRunning;

    [ObservableProperty]
    private string _footerText = string.Empty;

    [ObservableProperty]
    private double _npuPercent;

    /// <summary>
    /// Top-bar chip text. A percentage when FLM reports one, otherwise the
    /// availability word — never "0%" for an unknown reading.
    /// </summary>
    [ObservableProperty]
    private string _npuChipText = "—";

    [ObservableProperty]
    private bool _isNpuAvailable;

    /// <summary>
    /// Which reading the rail's performance card shows. Clicking the card
    /// cycles NPU -> iGPU -> memory, as a 64px-tall card cannot host tabs.
    /// </summary>
    [ObservableProperty]
    private PerfMetric _perfMetric = PerfMetric.Npu;

    /// <summary>Headline number on the rail card, e.g. <c>38%</c>.</summary>
    [ObservableProperty]
    private string _perfValue = "—";

    /// <summary>Secondary line: the comparison or the meaning of the number.</summary>
    [ObservableProperty]
    private string _perfSub = "未运行";

    [ObservableProperty]
    private string _perfLabel = "NPU 负载";

    /// <summary>True once real readings arrive; drives the sparkline colour.</summary>
    [ObservableProperty]
    private bool _hasPerfReadings;

    /// <summary>
    /// Recent samples for the sparkline, 0-100. A plain array keeps the
    /// rendering code free of UI types.
    /// </summary>
    public ObservableCollection<double> PerfHistory { get; } = [];

    private const int PerfHistoryLength = 28;

    private readonly List<double> _npuSamples = [];
    private readonly List<double> _gpuSamples = [];
    private readonly List<double> _memSamples = [];

    /// <summary>
    /// True when the navigation rail shows labels; false collapses it to icons.
    /// </summary>
    [ObservableProperty]
    private bool _isRailExpanded = true;

    /// <summary>
    /// The rail's column width. A GridLength so the same value drives layout
    /// without a converter.
    /// </summary>
    public GridLength RailWidth => IsRailExpanded
        ? new GridLength(ExpandedRailWidth)
        : new GridLength(CollapsedRailWidth);

    private const double ExpandedRailWidth = 232;
    private const double CollapsedRailWidth = 64;

    partial void OnIsRailExpandedChanged(bool value) => OnPropertyChanged(nameof(RailWidth));

    public bool IsDarkTheme => _theme.Current == AppTheme.Dark;

    /// <summary>Live toasts shown in the corner.</summary>
    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private async Task NavigateAsync(NavigationItem? item)
    {
        if (item is null)
        {
            return;
        }

        foreach (var nav in Navigation)
        {
            nav.IsActive = ReferenceEquals(nav, item);
        }

        SelectedNavigation = item;
        CurrentPage = item.Page;
        PageTitle = item.Label;
        PageSubtitle = item.Page switch
        {
            OverviewViewModel => "FastFlowLM 运行时、模型与服务的集中控制台",
            ModelsViewModel => "浏览目录、下载与更新本地模型",
            TranscriptionViewModel => "把音频转成文本，支持流式输出",
            ChatViewModel => "直接与已加载的模型对话",
            ServerViewModel => "服务模式配置、端点与实时状态",
            StorageViewModel => "模型目录、磁盘占用与 FLM Core 安装",
            SettingsViewModel => "更新、下载源、应用行为与诊断",
            _ => string.Empty,
        };

        try
        {
            await item.Page.ActivateAsync(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Window closing.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to activate the {Page} page", item.Key);
            _notifications.Error("页面加载失败", ex.Message);
        }
    }

    [RelayCommand]
    private void ToggleTheme() => _theme.Toggle();

    [RelayCommand]
    private void ToggleRail() => IsRailExpanded = !IsRailExpanded;

    [RelayCommand]
    private void DismissToast(ToastMessage? toast)
    {
        if (toast is not null)
        {
            Toasts.Remove(toast);
        }
    }

    // ---------------------------------------------------------------- lifecycle

    public async Task InitializeAsync()
    {
        UpdateFooter();
        await NavigateAsync(Navigation[0]).ConfigureAwait(true);
        _deviceTimer.Start();
    }

    private async Task PollDevicesAsync()
    {
        if (!IsServerRunning)
        {
            IsNpuAvailable = false;
            NpuPercent = 0;
            NpuChipText = "—";
            ClearPerfReadings();
            return;
        }

        var snapshot = await _client.GetDevicesAsync(_lifetime.Token).ConfigureAwait(true);
        if (snapshot is null)
        {
            IsNpuAvailable = false;
            NpuPercent = 0;
            NpuChipText = "—";
            ClearPerfReadings();
            PerfValue = "—";
            PerfSub = "设备读数不可用";
            Overview.ApplyDeviceSnapshot(null);
            return;
        }

        var npu = snapshot.Npu;
        if (npu?.UtilizationPercent is { } percent)
        {
            IsNpuAvailable = true;
            NpuPercent = percent;
            NpuChipText = $"{percent:0}%";
        }
        else
        {
            // v1.0.14 reports availability, not a utilization percentage.
            IsNpuAvailable = snapshot.NpuAvailable;
            NpuPercent = 0;
            NpuChipText = snapshot.NpuAvailable
                ? snapshot.ActiveRequests > 0 ? "占用" : "可用"
                : "—";
        }

        Overview.ApplyDeviceSnapshot(snapshot);
        ApplyDeviceSnapshot(snapshot);
    }

    private void OnServerStateChanged(object? sender, ServerState state)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(
                new Action(() => OnServerStateChanged(sender, state)),
                DispatcherPriority.DataBind);
            return;
        }

        IsServerRunning = state == ServerState.Running;
        ServerStatusText = state switch
        {
            ServerState.Stopped => "已停止",
            ServerState.Starting => "启动中",
            ServerState.Running => "运行中",
            ServerState.Stopping => "停止中",
            ServerState.Failed => "启动失败",
            _ => "未知",
        };

        var serverNav = Navigation.FirstOrDefault(n => n.Key == "server");
        if (serverNav is not null)
        {
            serverNav.Badge = state switch
            {
                ServerState.Running => "ON",
                ServerState.Starting => "…",
                ServerState.Stopping => "…",
                _ => "OFF",
            };
            serverNav.IsBadgeAccent = state == ServerState.Running;
        }

        UpdateFooter();
        Overview.SyncServerState(state, Server.CurrentSettings);
        Server.SyncServerState(state);
        Chat.SyncServerState(state);
        Transcription.SyncServerState(state);
    }

    private void OnToastRaised(object? sender, ToastMessage message)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(
                new Action(() => OnToastRaised(sender, message)),
                DispatcherPriority.DataBind);
            return;
        }

        Toasts.Add(message);

        // Auto-dismiss after a few seconds; the newest messages are the useful ones.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(message.Kind == ToastKind.Error ? 8 : 4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Toasts.Remove(message);
        };
        timer.Start();
    }

    private void OnDownloadProgress(object? sender, DownloadProgress progress)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(
                new Action(() => OnDownloadProgress(sender, progress)),
                DispatcherPriority.DataBind);
            return;
        }

        Models.ApplyDownloadProgress(progress);
    }

    private void UpdateFooter()
    {
        var path = _modelPath.CurrentPath;
        FooterText = IsServerRunning
            ? $"服务运行中 · {_client.Options.ApiBaseUrl}"
            : $"服务未运行 · 模型目录 {path}";
    }

    [RelayCommand]
    private void CyclePerfMetric()
    {
        PerfMetric = PerfMetric switch
        {
            PerfMetric.Npu => PerfMetric.Gpu,
            PerfMetric.Gpu => PerfMetric.Memory,
            _ => PerfMetric.Npu,
        };

        // Relabel immediately; the values follow when a sample arrives.
        RenderPerfMetric();
    }

    private DeviceSnapshot? _lastSnapshot;
    private bool _hasNpuUtilization;

    /// <summary>
    /// Records a device sample and refreshes the rail card. Called by the shell
    /// every couple of seconds while the server runs.
    /// </summary>
    private void ApplyDeviceSnapshot(DeviceSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        _lastSnapshot = snapshot;

        // Only record a series for a device FLM actually reported. Defaulting a
        // missing reading to zero would draw a flat 0% line and claim the NPU
        // is idle when the endpoint does not exist at all.
        if (snapshot.Npu?.UtilizationPercent is { } npu)
        {
            Append(_npuSamples, npu);
            _hasNpuUtilization = true;
        }

        if (snapshot.Gpu?.UtilizationPercent is { } gpu)
        {
            Append(_gpuSamples, gpu);
        }

        // Memory has no percentage from FLM, only "available bytes"; express it
        // as used share of the machine's RAM so the card stays comparable.
        if (EstimateMemoryUsedPercent(snapshot) is { } used)
        {
            Append(_memSamples, used);
        }

        RenderPerfMetric();

        static void Append(List<double> series, double value)
        {
            series.Add(Math.Clamp(value, 0, 100));
            while (series.Count > PerfHistoryLength)
            {
                series.RemoveAt(0);
            }
        }
    }

    private static double? _totalMemoryGb;

    /// <summary>
    /// FLM reports only available system memory, so the used share comes from
    /// the machine's total RAM, read once.
    /// </summary>
    private static double? EstimateMemoryUsedPercent(DeviceSnapshot snapshot)
    {
        if (snapshot.SystemMemoryAvailableBytes is not { } available)
        {
            return null;
        }

        _totalMemoryGb ??= GetTotalPhysicalMemoryBytes() / 1_000_000_000d;
        if (_totalMemoryGb is not { } total || total <= 0)
        {
            return null;
        }

        var usedGb = total - available / 1_000_000_000d;
        return Math.Clamp(usedGb / total * 100, 0, 100);
    }

    private static double GetTotalPhysicalMemoryBytes()
    {
        try
        {
            return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void RenderPerfMetric()
    {
        var samples = PerfMetric switch
        {
            PerfMetric.Gpu => _gpuSamples,
            PerfMetric.Memory => _memSamples,
            _ => _npuSamples,
        };

        PerfLabel = PerfMetric switch
        {
            PerfMetric.Gpu => "iGPU 负载",
            PerfMetric.Memory => "内存占用",
            _ => "NPU 负载",
        };

        var latest = samples.Count > 0 ? samples[^1] : (double?)null;
        PerfValue = latest is { } value ? $"{value:0}%" : "—";

        PerfSub = latest is not { } current
            ? "设备读数不可用"
            : PerfMetric switch
            {
                PerfMetric.Gpu => "含其他应用占用",
                PerfMetric.Memory => $"可用 {(100 - current):0}%",
                _ => $"本进程 {_lastSnapshot?.Npu?.OwnUtilizationPercent ?? current:0}%",
            };

        // FLM v1.0.14 only reports whether the NPU is available and how many
        // requests it is running. Show that instead of inventing a percentage.
        if (PerfMetric == PerfMetric.Npu
            && !_hasNpuUtilization
            && _lastSnapshot is { NpuAvailable: true } status)
        {
            PerfLabel = "NPU 状态";
            PerfValue = status.ActiveRequests > 0 ? "占用" : "空闲";
            PerfSub = $"活动请求 {status.ActiveRequests}";
            HasPerfReadings = false;
            PerfHistory.Clear();
            return;
        }

        HasPerfReadings = samples.Count > 1;
        PerfHistory.Clear();
        foreach (var sample in samples)
        {
            PerfHistory.Add(sample);
        }
    }

    private void ClearPerfReadings()
    {
        _npuSamples.Clear();
        _gpuSamples.Clear();
        _memSamples.Clear();
        PerfHistory.Clear();
        _lastSnapshot = null;
        _hasNpuUtilization = false;
        HasPerfReadings = false;
        PerfValue = "—";
        PerfSub = "未运行";
        PerfLabel = PerfMetric switch
        {
            PerfMetric.Gpu => "iGPU 负载",
            PerfMetric.Memory => "内存占用",
            _ => "NPU 负载",
        };
    }

    public async ValueTask DisposeAsync()
    {
        _deviceTimer.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        await _serverHost.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Which device reading the rail card shows.</summary>
public enum PerfMetric
{
    Npu,
    Gpu,
    Memory,
}
