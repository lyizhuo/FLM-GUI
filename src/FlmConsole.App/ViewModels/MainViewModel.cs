using System.ComponentModel;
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
    private readonly ISystemMetricsSampler _metrics;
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
        ISystemMetricsSampler metrics,
        ILogger<MainViewModel> logger)
    {
        _theme = theme;
        _notifications = notifications;
        _serverHost = serverHost;
        _client = client;
        _downloads = downloads;
        _modelPath = modelPath;
        _metrics = metrics;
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
        _serverHost.LogReceived += OnServerLogReceived;
        Transcription.PropertyChanged += OnTranscriptionPropertyChanged;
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

    // ---- top-bar transcription chip ----

    [ObservableProperty]
    private bool _isTranscriptionChipVisible;

    [ObservableProperty]
    private string _transcriptionChipText = "转录中";

    [ObservableProperty]
    private bool _transcriptionChipDone;

    [ObservableProperty]
    private bool _transcriptionChipFailed;

    private DispatcherTimer? _chipTimer;
    private bool _lastTranscribing;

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
    private readonly List<double> _cpuSamples = [];
    private readonly List<double> _memSamples = [];
    private SystemMetrics? _lastMetrics;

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
        RecordActivity("应用启动");
        UpdateFooter();
        await NavigateAsync(Navigation[0]).ConfigureAwait(true);
        _deviceTimer.Start();
    }

    private bool _sampling;

    private async Task PollDevicesAsync()
    {
        // The timer keeps sampling while the server is stopped: CPU, memory and
        // the NPU exist whether or not FLM is running.
        if (_sampling)
        {
            return;
        }

        _sampling = true;
        try
        {
            var metrics = await Task.Run(_metrics.Sample, _lifetime.Token).ConfigureAwait(true);
            _lastMetrics = metrics;
            ApplySystemMetrics(metrics);
            Overview.ApplySystemMetrics(metrics);
            Transcription.UpdateNpuLoad(metrics.NpuPercent);

            IsNpuAvailable = metrics.NpuPresent;
            NpuChipText = metrics.NpuPercent is { } percent
                ? $"{percent:0}%"
                : metrics.NpuPresent ? "可用" : "—";

            if (!IsServerRunning)
            {
                _lastSnapshot = null;
                Overview.ApplyDeviceSnapshot(null);
                return;
            }

            // A transcription owns the NPU; /api/npu/status polling only adds
            // one request log line every two seconds and tells us nothing new.
            if (Transcription.IsTranscribing)
            {
                _lastSnapshot = null;
                Overview.ApplyDeviceSnapshot(null);
                return;
            }

            var snapshot = await _client.GetDevicesAsync(_lifetime.Token).ConfigureAwait(true);
            Overview.ApplyDeviceSnapshot(snapshot);
            ApplyDeviceSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Device poll failed");
        }
        finally
        {
            _sampling = false;
        }
    }

    /// <summary>Records the Windows readings and refreshes the rail card.</summary>
    private void ApplySystemMetrics(SystemMetrics metrics)
    {
        if (metrics.NpuPercent is { } npu)
        {
            Append(_npuSamples, npu);
        }

        _hasNpuUtilization = metrics.NpuPercent is not null;

        if (metrics.GpuPercent is { } gpu)
        {
            Append(_gpuSamples, gpu);
        }

        if (metrics.CpuPercent is { } cpu)
        {
            Append(_cpuSamples, cpu);
        }

        if (metrics.MemoryUsedPercent is { } memory)
        {
            Append(_memSamples, memory);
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
        _logger.LogInformation("Server state: {State}", state);
        RecordServerState(state);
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
        if (progress.State is DownloadState.Completed or DownloadState.Failed)
        {
            RecordActivity(progress.State == DownloadState.Completed
                ? $"下载完成 · {progress.Tag}"
                : $"下载失败 · {progress.Tag}");
        }
    }

    private void RecordServerState(ServerState state)
    {
        switch (state)
        {
            case ServerState.Starting:
                RecordActivity("服务启动中");
                break;
            case ServerState.Running:
                RecordActivity(_serverHost.CurrentSettings is { } settings
                    ? $"服务已启动 · {settings.ToCommandLine()}"
                    : "服务已启动");
                break;
            case ServerState.Stopping:
                RecordActivity("服务停止中");
                break;
            case ServerState.Stopped:
                RecordActivity("服务已停止");
                break;
            case ServerState.Failed:
                RecordActivity("服务启动失败");
                break;
        }
    }

    /// <summary>Model lifecycle lines from flm's stdout that belong in the feed.</summary>
    private void OnServerLogReceived(object? sender, FlmOutputLine line)
    {
        var text = line.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text.Contains("Transforming audio", StringComparison.OrdinalIgnoreCase))
        {
            RecordActivity("转写请求处理中");
        }
        else if (text.Contains("Loading model", StringComparison.OrdinalIgnoreCase))
        {
            var detail = text[(text.IndexOf(':') + 1)..].Trim();
            RecordActivity($"模型加载 · {Shorten(detail, 60)}");
        }
        else if (text.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            RecordActivity($"服务警告 · {Shorten(text, 60)}");
        }
    }

    private void OnTranscriptionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TranscriptionViewModel.IsTranscribing) or nameof(TranscriptionViewModel.StatusText))
        {
            UpdateTranscriptionChip();
        }
    }

    private void UpdateTranscriptionChip()
    {
        if (Transcription.IsTranscribing)
        {
            if (!_lastTranscribing)
            {
                _lastTranscribing = true;
                ShowTranscriptionChip("转录中", done: false, failed: false, hideAfter: null);
                RecordActivity($"转写开始 · {Transcription.SelectedModel?.Tag} · {Transcription.AudioFileName}");
            }

            return;
        }

        if (!_lastTranscribing)
        {
            return;
        }

        _lastTranscribing = false;
        switch (Transcription.StatusText)
        {
            case "完成":
                ShowTranscriptionChip("转录完成", done: true, failed: false, hideAfter: TimeSpan.FromSeconds(8));
                RecordActivity(Transcription.TranscriptionElapsed is { } elapsed
                    ? $"转写完成 · {Transcription.Transcript.Length} 字符 · {elapsed.TotalSeconds:0}s"
                    : $"转写完成 · {Transcription.Transcript.Length} 字符");
                break;
            case "失败" or "转换失败" or "启动失败":
                ShowTranscriptionChip("转录失败", done: false, failed: true, hideAfter: TimeSpan.FromSeconds(8));
                RecordActivity($"转写失败 · {Transcription.SelectedModel?.Tag}");
                break;
            case "已取消":
                HideTranscriptionChip();
                RecordActivity("转写已取消");
                break;
            default:
                HideTranscriptionChip();
                break;
        }
    }

    private void ShowTranscriptionChip(string text, bool done, bool failed, TimeSpan? hideAfter)
    {
        _chipTimer?.Stop();
        TranscriptionChipText = text;
        TranscriptionChipDone = done;
        TranscriptionChipFailed = failed;
        IsTranscriptionChipVisible = true;

        if (hideAfter is { } delay)
        {
            _chipTimer = new DispatcherTimer { Interval = delay };
            _chipTimer.Tick += (_, _) =>
            {
                _chipTimer.Stop();
                IsTranscriptionChipVisible = false;
            };
            _chipTimer.Start();
        }
    }

    private void HideTranscriptionChip()
    {
        _chipTimer?.Stop();
        IsTranscriptionChipVisible = false;
    }

    private void RecordActivity(string line)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => Overview.RecordActivity(line)), DispatcherPriority.DataBind);
            return;
        }

        Overview.RecordActivity(line);
    }

    private static string Shorten(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";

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
            PerfMetric.Gpu => PerfMetric.Cpu,
            PerfMetric.Cpu => PerfMetric.Memory,
            _ => PerfMetric.Npu,
        };

        // Relabel immediately; the values follow when a sample arrives.
        RenderPerfMetric();
    }

    private DeviceSnapshot? _lastSnapshot;
    private bool _hasNpuUtilization;

    /// <summary>
    /// Stores FLM's snapshot. Percentages are only taken from it when the
    /// Windows sampler could not read them (for example when PDH is disabled);
    /// the snapshot's job is otherwise availability and queue counts.
    /// </summary>
    private void ApplyDeviceSnapshot(DeviceSnapshot? snapshot)
    {
        _lastSnapshot = snapshot;
        if (snapshot is null)
        {
            RenderPerfMetric();
            return;
        }

        if (snapshot.Npu?.UtilizationPercent is { } npu && _lastMetrics?.NpuPercent is null)
        {
            Append(_npuSamples, npu);
            _hasNpuUtilization = true;
        }

        if (snapshot.Gpu?.UtilizationPercent is { } gpu && _lastMetrics?.GpuPercent is null)
        {
            Append(_gpuSamples, gpu);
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

    private void RenderPerfMetric()
    {
        var samples = PerfMetric switch
        {
            PerfMetric.Gpu => _gpuSamples,
            PerfMetric.Cpu => _cpuSamples,
            PerfMetric.Memory => _memSamples,
            _ => _npuSamples,
        };

        PerfLabel = PerfMetric switch
        {
            PerfMetric.Gpu => "iGPU 负载",
            PerfMetric.Cpu => "CPU 负载",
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
                PerfMetric.Cpu => $"{Environment.ProcessorCount} 个逻辑处理器",
                PerfMetric.Memory => $"可用 {(100 - current):0}%",
                _ => _lastSnapshot?.Npu?.OwnUtilizationPercent is { } own
                    ? $"本进程 {own:0}%"
                    : _lastSnapshot is { ActiveRequests: > 0 } busy
                        ? $"活动请求 {busy.ActiveRequests}"
                        : "含其他应用占用",
            };

        if (PerfMetric == PerfMetric.Npu && !_hasNpuUtilization)
        {
            PerfLabel = "NPU 状态";
            PerfValue = _lastSnapshot is { ActiveRequests: > 0 }
                ? "占用"
                : _lastMetrics?.NpuPresent is true ? "可用" : "—";
            PerfSub = _lastMetrics?.NpuName ?? "设备读数不可用";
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
    Cpu,
    Memory,
}
