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
        _logger = logger;

        // Bring the switches in line with what is persisted.
        var settings = settingsStore.Load();
        _initializing = true;
        IsDarkTheme = settings.ThemeDark;
        MinimizeToTray = settings.MinimizeToTray;
        UseModelScope = settings.UseModelScope;
        CheckForUpdatesOnStart = settings.CheckForUpdatesOnStart;
        StopServerBeforeUpdate = settings.StopServerBeforeUpdate;
        _initializing = false;

        // The title-bar button can change the theme too; keep this switch in
        // sync without writing the setting back through the setter twice.
        _theme.ThemeChanged += (_, appTheme) =>
        {
            var wanted = appTheme == AppTheme.Dark;
            if (IsDarkTheme == wanted)
            {
                return;
            }

            // Going through the property setter persists the new theme.
            IsDarkTheme = wanted;
        };
    }

    /// <summary>
    /// Applies a single preference to the latest on-disk settings so saving
    /// from this page never clobbers values changed by another page.
    /// </summary>
    private void Persist(Action<AppSettings> mutate)
    {
        var settings = _settingsStore.Load();
        mutate(settings);
        _settingsStore.Save(settings);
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

        Persist(s => s.ThemeDark = value);
    }

    partial void OnUseModelScopeChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        Persist(s => s.UseModelScope = value);
    }

    partial void OnCheckForUpdatesOnStartChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        Persist(s => s.CheckForUpdatesOnStart = value);
    }

    partial void OnStopServerBeforeUpdateChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        Persist(s => s.StopServerBeforeUpdate = value);
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        Persist(s => s.MinimizeToTray = value);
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
    private bool _isInstallProgressIndeterminate;

    [ObservableProperty]
    private string _installProgressDetail = string.Empty;

    [ObservableProperty]
    private bool _isInstallStatusVisible;

    [ObservableProperty]
    private bool _isInstallFailed;

    [ObservableProperty]
    private string _updateStatusText = "尚未检查";

    private FlmRelease? _pendingRelease;
    private bool _acceptInstallProgress;

    /// <summary>Version being replaced and the version being installed.</summary>
    public (string? From, string? To) UpdateVersions =>
        (_pendingRelease is null ? null : InstalledVersion.TrimStart('v'),
         _pendingRelease?.Version);

    /// <summary>Feeds a representative progress state to the off-screen renderer.</summary>
    internal void SimulateUpdateProgress(UpdateInstallProgress progress)
    {
        IsInstallStatusVisible = true;
        IsInstalling = true;
        _acceptInstallProgress = true;
        _pendingRelease = new FlmRelease { Version = "1.0.16" };
        InstalledVersion = "v1.0.15";
        ApplyInstallProgress(progress);
    }

    /// <summary>
    /// Clears the sample state left behind by <see cref="SimulateUpdateProgress"/>
    /// so an off-screen snapshot pass does not leak fake update state.
    /// </summary>
    internal void ResetSimulatedUpdateState()
    {
        _pendingRelease = null;
        HasUpdate = false;
        LatestVersion = null;
        ReleaseNotes = null;
        IsInstalling = false;
        _acceptInstallProgress = false;
        IsCheckingUpdate = false;
        IsInstallStatusVisible = false;
        IsInstallFailed = false;
        IsInstallProgressIndeterminate = false;
        InstallProgress = 0;
        InstallProgressDetail = string.Empty;
        UpdateStatusText = "尚未检查";
        InstalledVersion = "—";
    }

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

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        IsCheckingUpdate = true;
        UpdateStatusText = "检查中…";
        if (!IsInstalling)
        {
            IsInstallStatusVisible = false;
            IsInstallFailed = false;
        }

        try
        {
            UpdateCheckResult check;
            try
            {
                check = await _updates.CheckAsync().ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                UpdateStatusText = "尚未检查";
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The FLM Core update check threw unexpectedly");
                HasUpdate = false;
                _pendingRelease = null;
                LatestVersion = null;
                ReleaseNotes = null;
                UpdateStatusText = "检查更新失败";
                _notifications.Warning("检查更新失败", ex.Message);
                return;
            }

            if (check.Error is not null)
            {
                HasUpdate = false;
                _pendingRelease = null;
                LatestVersion = null;
                ReleaseNotes = null;
                UpdateStatusText = check.Error;
                _notifications.Warning("检查更新失败", check.Error);
                return;
            }

            InstalledVersion = check.InstalledVersion is { } v ? $"v{v}" : "未检测到";
            HasUpdate = check.UpdateAvailable;

            if (check.UpdateAvailable && check.Latest is { } release)
            {
                _pendingRelease = release;
                LatestVersion = $"v{release.Version}";
                ReleaseNotes = release.Notes;
                UpdateStatusText = $"发现新版本 v{release.Version}";
                _notifications.Warning($"发现新版本 v{release.Version}", $"当前 v{check.InstalledVersion}");
            }
            else
            {
                _pendingRelease = null;
                LatestVersion = check.InstalledVersion is { } current ? $"v{current}" : null;
                ReleaseNotes = null;
                UpdateStatusText = "已是最新版本";
                _notifications.Success(
                    "已是最新版本",
                    check.InstalledVersion is { } installed ? $"v{installed}" : null);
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
        if (_pendingRelease is not { } release)
        {
            return;
        }

        IsInstalling = true;
        InstallProgress = 0;
        IsInstallStatusVisible = true;
        IsInstallProgressIndeterminate = true;
        IsInstallFailed = false;
        UpdateStatusText = "正在更新…";
        InstallProgressDetail = $"正在准备 v{release.Version}";

        // The installer cannot replace files a running server has open.
        var wasRunning = _serverHost.State is ServerState.Running or ServerState.Starting;
        var runningSettings = _serverHost.CurrentSettings;
        var shouldStop = wasRunning && StopServerBeforeUpdate;
        var cancelledByUser = false;
        _acceptInstallProgress = true;

        try
        {
            if (shouldStop)
            {
                await _serverHost.StopAsync().ConfigureAwait(true);
            }

            UpdateInstallResult result;
            try
            {
                var progress = new UiProgress<UpdateInstallProgress>(ApplyInstallProgress);
                result = await _updates.InstallAsync(release, progress).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                cancelledByUser = true;
                result = new UpdateInstallResult(false, "更新已取消。");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The FLM Core update threw unexpectedly");
                result = new UpdateInstallResult(false, ex.Message);
            }
            finally
            {
                // Late Progress callbacks must not touch the result state.
                _acceptInstallProgress = false;
            }

            if (result.Success)
            {
                IsInstallFailed = false;
                _notifications.Success("FLM Core 已更新", result.Message);
                UpdateStatusText = result.Message;
                HasUpdate = false;
                _pendingRelease = null;
                IsInstallProgressIndeterminate = false;
                InstallProgress = 100;
                InstallProgressDetail = $"已更新到 v{release.Version}";

                // The installer replaced flm.exe in place. The locator caches
                // the path, and the version label would otherwise still show
                // the version that was just replaced.
                _locator.Refresh();
                try
                {
                    var installed = await _updates.GetInstalledVersionAsync().ConfigureAwait(true);
                    InstalledVersion = installed is null ? "未检测到" : $"v{installed}";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not read the installed FLM version after update");
                }
            }
            else
            {
                IsInstallFailed = true;
                if (!cancelledByUser)
                {
                    _notifications.Error("更新失败", result.Message);
                }

                UpdateStatusText = result.Message;
                IsInstallProgressIndeterminate = false;
                InstallProgress = 0;
                InstallProgressDetail = result.Message;
            }
        }
        catch (OperationCanceledException)
        {
            IsInstallFailed = true;
            IsInstallProgressIndeterminate = false;
            InstallProgress = 0;
            UpdateStatusText = "更新已取消。";
            InstallProgressDetail = "更新已取消。";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The FLM Core update could not be prepared");
            IsInstallFailed = true;
            IsInstallProgressIndeterminate = false;
            InstallProgress = 0;
            UpdateStatusText = "更新失败";
            InstallProgressDetail = ex.Message;
            _notifications.Error("更新失败", ex.Message);
        }
        finally
        {
            _acceptInstallProgress = false;
            if (shouldStop && runningSettings is not null)
            {
                // Bring the user's server back with the same settings, even if
                // the installer failed.
                try
                {
                    var restarted = await _serverHost.StartAsync(runningSettings).ConfigureAwait(true);
                    if (!restarted)
                    {
                        _logger.LogWarning("The server could not be restarted after updating FLM Core");
                        _notifications.Warning("服务未能自动恢复", "请到「总览」或「服务与 API」重新启动服务");
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not restart the server after updating FLM Core");
                    _notifications.Warning("服务未能自动恢复", "请到「总览」或「服务与 API」重新启动服务");
                }
            }

            IsInstalling = false;
            InstallUpdateCommand.NotifyCanExecuteChanged();
        }
    }

    private void ApplyInstallProgress(UpdateInstallProgress progress)
    {
        // A queued Progress callback can arrive after the install finished.
        if (!IsInstalling || !_acceptInstallProgress)
        {
            return;
        }

        InstallProgress = Math.Clamp(progress.Percent, 0, 100);
        IsInstallProgressIndeterminate = progress.Stage is
            UpdateInstallStage.Preparing or UpdateInstallStage.Installing;

        InstallProgressDetail = progress.Stage switch
        {
            UpdateInstallStage.Preparing => $"正在准备 v{_pendingRelease?.Version}",
            UpdateInstallStage.Downloading when progress.BytesTotal > 0 =>
                $"{FormatBytes(progress.BytesDownloaded)} / {FormatBytes(progress.BytesTotal)}",
            UpdateInstallStage.Downloading => "正在下载安装包",
            UpdateInstallStage.Installing => "正在安装，可能需要管理员授权",
            _ => InstallProgressDetail,
        };
    }

    /// <summary>
    /// Like <see cref="Progress{T}"/>, but executes synchronously when there is
    /// no synchronization context (headless tests); otherwise posts to the UI
    /// context so bound properties are only changed on the dispatcher thread.
    /// </summary>
    private sealed class UiProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value)
        {
            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            {
                if (dispatcher.CheckAccess())
                {
                    handler(value);
                }
                else
                {
                    dispatcher.BeginInvoke(
                        new Action(() => handler(value)),
                        System.Windows.Threading.DispatcherPriority.DataBind);
                }

                return;
            }

            handler(value);
        }
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024L * 1024 * 1024
            ? $"{bytes / 1024d / 1024d / 1024d:0.0} GB"
            : $"{bytes / 1024d / 1024d:0} MB";

    private bool CanInstall() => HasUpdate && !IsInstalling;

    private bool CanCheckForUpdates() => !IsInstalling && !IsCheckingUpdate;

    partial void OnHasUpdateChanged(bool value)
    {
        InstallUpdateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InstallButtonText));
    }

    partial void OnIsInstallingChanged(bool value)
    {
        InstallUpdateCommand.NotifyCanExecuteChanged();
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InstallButtonText));
    }

    partial void OnIsCheckingUpdateChanged(bool value) =>
        CheckForUpdatesCommand.NotifyCanExecuteChanged();

    public string InstallButtonText => IsInstalling ? "更新中…" : "更新";

    [RelayCommand]
    private async Task RunDiagnosticsAsync()
    {
        // A user-triggered check forces a fresh reading and refreshes the cache
        // the dashboard and storage pages read from.
        try
        {
            var report = await _validation.GetAsync(force: true).ConfigureAwait(true);

            if (report is null)
            {
                _notifications.Error("硬件自检失败", "flm validate 未返回可用报告");
                return;
            }

            var platform = report.Platform ?? "—";
            if (report.Ready && report.NpuDriverOk is not false)
            {
                var detail = report.NpuDriverOk is true
                    ? $"NPU {platform} · 驱动正常"
                    : $"NPU {platform}";
                _notifications.Success("硬件自检通过", detail);
                _logger.LogInformation("Diagnostics: {Output}", report.Raw);
            }
            else
            {
                var reason = report.NpuDriverOk is false
                    ? $"驱动异常 · {report.Summary}"
                    : report.Summary;
                _notifications.Error("硬件自检失败", reason);
                _logger.LogWarning("Diagnostics failed: {Output}", report.Raw);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The diagnostics check threw unexpectedly");
            _notifications.Error("硬件自检失败", ex.Message);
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

    /// <summary>
    /// Mirrors the active theme into the switch. A forced snapshot palette is
    /// applied by App before the page exists, so this must never persist it.
    /// </summary>
    private void SyncThemeFromService(bool persist)
    {
        var wanted = _theme.Current == AppTheme.Dark;
        if (IsDarkTheme == wanted)
        {
            return;
        }

        if (persist)
        {
            IsDarkTheme = wanted;
            return;
        }

        _initializing = true;
        try
        {
            IsDarkTheme = wanted;
        }
        finally
        {
            _initializing = false;
        }
    }

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        // A forced --light/--dark palette must only affect this process.
        SyncThemeFromService(persist: false);

        try
        {
            var version = await _updates.GetInstalledVersionAsync(cancellationToken).ConfigureAwait(true);
            InstalledVersion = version is null ? "未检测到" : $"v{version}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the installed FLM version");
            InstalledVersion = "未检测到";
        }

        UpdateStatusText = "尚未检查";
    }
}
