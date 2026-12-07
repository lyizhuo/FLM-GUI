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

    [ObservableProperty]
    private bool _isNpuAvailable;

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
            return;
        }

        var snapshot = await _client.GetDevicesAsync(_lifetime.Token).ConfigureAwait(true);
        var npu = snapshot?.Npu;

        if (npu?.UtilizationPercent is { } percent)
        {
            IsNpuAvailable = true;
            NpuPercent = percent;
        }
        else
        {
            IsNpuAvailable = false;
            NpuPercent = 0;
        }

        Overview.ApplyDeviceSnapshot(snapshot);
    }

    private void OnServerStateChanged(object? sender, ServerState state)
    {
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
        Models.ApplyDownloadProgress(progress);
    }

    private void UpdateFooter()
    {
        var path = _modelPath.CurrentPath;
        FooterText = IsServerRunning
            ? $"服务运行中 · {_client.Options.ApiBaseUrl}"
            : $"服务未运行 · 模型目录 {path}";
    }

    public async ValueTask DisposeAsync()
    {
        _deviceTimer.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        await _serverHost.DisposeAsync().ConfigureAwait(false);
    }
}
