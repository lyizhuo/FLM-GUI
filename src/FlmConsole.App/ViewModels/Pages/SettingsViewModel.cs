using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.App.Theme;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Server;
using FlmConsole.Core.Update;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// Updates, download preferences, application behaviour and diagnostics.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly IUpdateService _updates;
    private readonly IFlmLocator _locator;
    private readonly IThemeService _theme;
    private readonly INotificationService _notifications;
    private readonly IFlmCli _cli;
    private readonly IFlmServerHost _serverHost;
    private readonly IAppSettingsStore _settingsStore;
    private readonly INpuValidationCache _validation;
    private readonly AppSettings _settings;
    private readonly ILogger<SettingsViewModel> _logger;

    /// <summary>
    /// Suppresses persistence and theme application while the constructor
    /// copies the stored values into the switches. App has already applied the
    /// startup theme; re-applying it here would undo a forced snapshot palette
    /// and cause several pointless settings writes before the window exists.
    /// </summary>
    private bool _initializing;

    public SettingsViewModel(
        IUpdateService updates,
        IFlmLocator locator,
        IThemeService theme,
        INotificationService notifications,
        IFlmCli cli,
        IFlmServerHost serverHost,
        IAppSettingsStore settingsStore,
        INpuValidationCache validation,
        ILogger<SettingsViewModel> logger)
    {
        _updates = updates;
        _locator = locator;
        _theme = theme;
        _notifications = notifications;
        _cli = cli;
        _serverHost = serverHost;
        _settingsStore = settingsStore;
        _validation = validation;
        _settings = settingsStore.Load();
        _logger = logger;

        // Bring the switches in line with what is persisted.
        _initializing = true;
        IsDarkTheme = _settings.ThemeDark;
        MinimizeToTray = _settings.MinimizeToTray;
        UseModelScope = _settings.UseModelScope;
        CheckForUpdatesOnStart = _settings.CheckForUpdatesOnStart;
        StopServerBeforeUpdate = _settings.StopServerBeforeUpdate;
        _initializing = false;

        // The title-bar button can change the theme too; keep this switch in
        // sync without writing the setting back through the setter twice.
        _theme.ThemeChanged += (_, appTheme) => IsDarkTheme = appTheme == AppTheme.Dark;
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        if ((_theme.Current == AppTheme.Dark) != value)
        {
            _theme.Apply(value ? AppTheme.Dark : AppTheme.Light);
        }

        _settings.ThemeDark = value;
        _settingsStore.Save(_settings);
    }

    partial void OnUseModelScopeChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        _settings.UseModelScope = value;
        _settingsStore.Save(_settings);
    }

    partial void OnCheckForUpdatesOnStartChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        _settings.CheckForUpdatesOnStart = value;
        _settingsStore.Save(_settings);
    }

    partial void OnStopServerBeforeUpdateChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        _settings.StopServerBeforeUpdate = value;
        _settingsStore.Save(_settings);
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        _settings.MinimizeToTray = value;
        _settingsStore.Save(_settings);
    }

    // ---------------------------------------------------------------- update

    /// <summary>The FLM runtime version, read from flm.exe.</summary>
    [ObservableProperty]
    private string _installedVersion = "—";

    /// <summary>This application's own version, from the assembly.</summary>
    public string AppVersion { get; } =
        "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "0.0.0");

    [ObservableProperty]
    private string? _latestVersion;

    [ObservableProperty]
    private string? _releaseNotes;

    [ObservableProperty]
    private bool _hasUpdate;

    [ObservableProperty]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private double _installProgress;

    [ObservableProperty]
    private string _updateStatusText = "尚未检查";

    private FlmRelease? _pendingRelease;

    // ---------------------------------------------------------------- preferences

    [ObservableProperty]
    private bool _useModelScope;

    [ObservableProperty]
    private bool _isDarkTheme;

    /// <summary>Closing the window hides it to the tray; persisted immediately.</summary>
    [ObservableProperty]
    private bool _minimizeToTray = true;

    /// <summary>Run an update check when the app starts; persisted.</summary>
    [ObservableProperty]
    private bool _checkForUpdatesOnStart = true;

    /// <summary>Stop the serve process before installing an update; persisted.</summary>
    [ObservableProperty]
    private bool _stopServerBeforeUpdate = true;

    /// <summary>Where the durable log lives, shown in the diagnostics card.</summary>
    public string LogDirectory => AppLog.Directory;

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        IsCheckingUpdate = true;
        UpdateStatusText = "检查中…";

        try
        {
            var check = await _updates.CheckAsync().ConfigureAwait(true);

            if (check.Error is not null)
            {
                UpdateStatusText = check.Error;
                _notifications.Warning("检查更新失败", check.Error);
                return;
            }

            InstalledVersion = check.InstalledVersion is { } v ? $"v{v}" : "未检测到";
            HasUpdate = check.UpdateAvailable;
            _pendingRelease = check.Latest;

            if (check.UpdateAvailable && check.Latest is { } release)
            {
                LatestVersion = $"v{release.Version}";
                ReleaseNotes = release.Notes;
                UpdateStatusText = $"发现新版本 v{release.Version}";
                _notifications.Warning($"发现新版本 v{release.Version}", $"当前 v{check.InstalledVersion}");
            }
            else
            {
                LatestVersion = check.InstalledVersion is { } current ? $"v{current}" : null;
                UpdateStatusText = "已是最新版本";
                _notifications.Success("已是最新版本", $"v{check.InstalledVersion}");
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallUpdateAsync()
    {
        if (_pendingRelease is null)
        {
            return;
        }

        IsInstalling = true;
        InstallProgress = 0;

        // The installer cannot replace files a running server has open.
        var wasRunning = _serverHost.State == ServerState.Running;
        var runningSettings = _serverHost.CurrentSettings;
        if (wasRunning && StopServerBeforeUpdate)
        {
            await _serverHost.StopAsync().ConfigureAwait(true);
        }

        try
        {
            var progress = new Progress<double>(p => InstallProgress = p);
            var result = await _updates.InstallAsync(_pendingRelease, progress).ConfigureAwait(true);

            if (result.Success)
            {
                _notifications.Success("FLM Core 已更新", result.Message);
                UpdateStatusText = result.Message;
                HasUpdate = false;

                // The installer replaced flm.exe in place. The locator caches
                // the path, and the version label would otherwise still show
                // the version that was just replaced.
                _locator.Refresh();
                var installed = await _updates.GetInstalledVersionAsync().ConfigureAwait(true);
                InstalledVersion = installed is null ? "未检测到" : $"v{installed}";
            }
            else
            {
                _notifications.Error("更新失败", result.Message);
                UpdateStatusText = result.Message;
            }
        }
        finally
        {
            if (wasRunning && StopServerBeforeUpdate && runningSettings is not null)
            {
                // Bring the user's server back with the same settings, even if
                // the installer failed.
                await _serverHost.StartAsync(runningSettings).ConfigureAwait(true);
            }

            IsInstalling = false;
            InstallUpdateCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanInstall() => HasUpdate && !IsInstalling;

    partial void OnHasUpdateChanged(bool value) => InstallUpdateCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private async Task RunDiagnosticsAsync()
    {
        // A user-triggered check forces a fresh reading and refreshes the cache
        // the dashboard and storage pages read from.
        var report = await _validation.GetAsync(force: true).ConfigureAwait(true);

        if (report is not null)
        {
            _notifications.Success("硬件自检通过", $"NPU {report.Platform ?? "—"} · 驱动正常");
            _logger.LogInformation("Diagnostics: {Output}", report.Raw);
        }
        else
        {
            _notifications.Error("硬件自检失败", "flm validate 未返回可用报告");
        }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppLog.Directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _notifications.Error("无法打开日志目录", ex.Message);
        }
    }

    [RelayCommand]
    private void ToggleTheme() => _theme.Toggle();

    [RelayCommand]
    private void ExportDiagnostics()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出诊断包",
            FileName = $"flm-console-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.txt",
            Filter = "文本文件|*.txt",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var report = string.Join(Environment.NewLine,
                $"FLM Console 诊断报告 {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"操作系统: {Environment.OSVersion}",
                $".NET: {Environment.Version}",
                $"FLM 版本: {InstalledVersion}",
                $"FLM_MODEL_PATH: {Environment.GetEnvironmentVariable("FLM_MODEL_PATH") ?? "(未设置)"}",
                $"FLM_SERVE_PORT: {Environment.GetEnvironmentVariable("FLM_SERVE_PORT") ?? "(未设置)"}");

            System.IO.File.WriteAllText(dialog.FileName, report);
            _notifications.Success("诊断包已导出", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Error("导出失败", ex.Message);
        }
    }

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        IsDarkTheme = _theme.Current == AppTheme.Dark;

        var version = await _updates.GetInstalledVersionAsync(cancellationToken).ConfigureAwait(true);
        InstalledVersion = version is null ? "未检测到" : $"v{version}";
        UpdateStatusText = "尚未检查";
    }
}
