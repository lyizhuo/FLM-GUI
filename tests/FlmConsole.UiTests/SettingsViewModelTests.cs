using FlmConsole.App.Services;
using FlmConsole.App.Theme;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Server;
using FlmConsole.Core.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Settings page behaviour that does not need a window: non-clobbering
/// persistence, forced-palette snapshots, update state transitions and the
/// diagnostics verdict.
/// </summary>
public class SettingsViewModelTests
{
    private sealed record TestEnvironment(
        SettingsViewModel Vm,
        DeepCopyStore Store,
        FakeUpdates Updates,
        FakeTheme Theme,
        FakeLocator Locator,
        FakeServerHost Host,
        FakeValidation Validation,
        RecordingNotifications Notifications);

    private static TestEnvironment Create(
        AppSettings? initial = null,
        AppTheme theme = AppTheme.Light,
        UpdateCheckResult? check = null)
    {
        var store = new DeepCopyStore(initial ?? new AppSettings());
        var updates = new FakeUpdates
        {
            CheckResult = check ?? new UpdateCheckResult("1.0.14", null, false, null),
        };
        var fixedTheme = new FakeTheme(theme);
        var host = new FakeServerHost();
        var validation = new FakeValidation();
        var notifications = new RecordingNotifications();
        var locator = new FakeLocator();
        var vm = new SettingsViewModel(
            updates,
            locator,
            fixedTheme,
            notifications,
            new FakeCli(),
            host,
            store,
            validation,
            NullLogger<SettingsViewModel>.Instance);
        return new TestEnvironment(vm, store, updates, fixedTheme, locator, host, validation, notifications);
    }

    [Fact]
    public void TogglePreference_PreservesSettingsSavedByOtherPages()
    {
        var initial = new AppSettings
        {
            TranscriptionOutputDirectory = "D:\\transcripts",
            AudioConversionDirectory = "D:\\conversion",
            WindowWidth = 1111,
            WindowHeight = 777,
            MinimizeToTray = true,
        };
        var env = Create(initial);

        env.Vm.UseModelScope = true;
        env.Vm.StopServerBeforeUpdate = false;

        Assert.True(env.Store.Current.UseModelScope);
        Assert.False(env.Store.Current.StopServerBeforeUpdate);
        Assert.Equal("D:\\transcripts", env.Store.Current.TranscriptionOutputDirectory);
        Assert.Equal("D:\\conversion", env.Store.Current.AudioConversionDirectory);
        Assert.Equal(1111, env.Store.Current.WindowWidth);
        Assert.Equal(777, env.Store.Current.WindowHeight);
        Assert.Equal(2, env.Store.SaveCount);
    }

    [Fact]
    public void TitleBarThemeToggle_PersistsTheme()
    {
        var env = Create(theme: AppTheme.Light);

        env.Theme.Toggle();

        Assert.True(env.Vm.IsDarkTheme);
        Assert.True(env.Store.Current.ThemeDark);
        Assert.Equal(1, env.Store.SaveCount);
    }

    [Fact]
    public async Task FirstActivate_ForcedPalette_DoesNotPersistTheme()
    {
        var env = Create(new AppSettings { ThemeDark = false }, theme: AppTheme.Dark);

        await env.Vm.ActivateAsync();

        Assert.True(env.Vm.IsDarkTheme);
        Assert.False(env.Store.Current.ThemeDark);
        Assert.Equal(0, env.Store.SaveCount);
    }

    [Fact]
    public async Task CheckForUpdates_Error_ClearsStaleUpdate()
    {
        var env = Create(check: new UpdateCheckResult(
            "1.0.14",
            new FlmRelease { Version = "1.0.16", Notes = "notes" },
            true,
            null));

        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(env.Vm.HasUpdate);
        Assert.Equal("v1.0.16", env.Vm.LatestVersion);
        Assert.Equal("notes", env.Vm.ReleaseNotes);

        env.Updates.CheckResult = new UpdateCheckResult("1.0.14", null, false, "GitHub 返回 500");
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.False(env.Vm.HasUpdate);
        Assert.Null(env.Vm.LatestVersion);
        Assert.Null(env.Vm.ReleaseNotes);
        Assert.Equal("GitHub 返回 500", env.Vm.UpdateStatusText);
        Assert.False(env.Vm.InstallUpdateCommand.CanExecute(null));
        Assert.Contains(env.Notifications.Messages, m => m.Kind == "warning" && m.Title == "检查更新失败");
    }

    [Fact]
    public async Task CheckForUpdates_Exception_ReportsFailureAndResetsBusy()
    {
        var env = Create();
        env.Updates.CheckException = new InvalidOperationException("boom");

        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.False(env.Vm.IsCheckingUpdate);
        Assert.False(env.Vm.HasUpdate);
        Assert.Equal("检查更新失败", env.Vm.UpdateStatusText);
        var warning = Assert.Single(env.Notifications.Messages, m => m.Kind == "warning");
        Assert.Equal("boom", warning.Detail);
    }

    [Fact]
    public void CheckCommand_DisabledWhileInstallingOrChecking()
    {
        var env = Create();
        Assert.True(env.Vm.CheckForUpdatesCommand.CanExecute(null));

        env.Vm.IsInstalling = true;
        Assert.False(env.Vm.CheckForUpdatesCommand.CanExecute(null));

        env.Vm.IsInstalling = false;
        env.Vm.IsCheckingUpdate = true;
        Assert.False(env.Vm.CheckForUpdatesCommand.CanExecute(null));

        env.Vm.IsCheckingUpdate = false;
        Assert.True(env.Vm.CheckForUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task Install_StopFailure_ResetsStateAndRestartsServer()
    {
        var env = Create(check: UpdateAvailable());
        env.Host.State = ServerState.Running;
        env.Host.CurrentSettings = new ServeSettings { ChatModel = "qwen3:0.6b" };
        env.Host.StopException = new InvalidOperationException("stop boom");
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await env.Vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, env.Host.StopCalls);
        Assert.Equal(1, env.Host.StartCalls);
        Assert.Equal(0, env.Updates.InstallCalls);
        Assert.False(env.Vm.IsInstalling);
        Assert.True(env.Vm.IsInstallFailed);
        Assert.False(env.Vm.IsInstallProgressIndeterminate);
        Assert.Equal(0, env.Vm.InstallProgress);
        Assert.Contains(env.Notifications.Messages, m => m.Kind == "error" && m.Title == "更新失败");
        Assert.Equal("qwen3:0.6b", env.Host.LastStartSettings?.ChatModel);
    }

    [Fact]
    public async Task Install_Success_StopsRestartsAndClearsUpdate()
    {
        var env = Create(check: UpdateAvailable());
        env.Host.State = ServerState.Running;
        env.Host.CurrentSettings = new ServeSettings { ChatModel = "qwen3:0.6b" };
        env.Updates.InstallResult = new UpdateInstallResult(true, "安装完成。");
        env.Updates.InstalledVersion = "1.0.16";
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await env.Vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, env.Updates.InstallCalls);
        Assert.Equal(1, env.Host.StopCalls);
        Assert.Equal(1, env.Host.StartCalls);
        Assert.False(env.Vm.IsInstalling);
        Assert.False(env.Vm.IsInstallFailed);
        Assert.False(env.Vm.HasUpdate);
        Assert.Equal(100, env.Vm.InstallProgress);
        Assert.Equal("v1.0.16", env.Vm.InstalledVersion);
        Assert.Equal(1, env.Locator.RefreshCount);
        Assert.Contains(env.Notifications.Messages, m => m.Kind == "success" && m.Title == "FLM Core 已更新");
    }

    [Fact]
    public async Task Install_CancelledByCore_ShowsCancelledWithoutErrorToast()
    {
        var env = Create(check: UpdateAvailable());
        env.Host.State = ServerState.Stopped;
        env.Updates.InstallException = new OperationCanceledException();
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await env.Vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.True(env.Vm.IsInstallFailed);
        Assert.Equal("更新已取消。", env.Vm.UpdateStatusText);
        Assert.Equal(0, env.Vm.InstallProgress);
        Assert.False(env.Vm.IsInstalling);
        Assert.DoesNotContain(env.Notifications.Messages, m => m.Kind == "error");
    }

    [Fact]
    public async Task Install_LateProgressCallback_IsIgnored()
    {
        var env = Create(check: UpdateAvailable());
        env.Host.State = ServerState.Stopped;
        env.Updates.InstallHandler = (_, progress, _) =>
        {
            env.Updates.LastProgress = progress;
            return Task.FromResult(new UpdateInstallResult(true, "安装完成。"));
        };
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await env.Vm.InstallUpdateCommand.ExecuteAsync(null);
        env.Updates.LastProgress!.Report(new UpdateInstallProgress(
            UpdateInstallStage.Downloading, 42, 1_000_000, 2_000_000));

        Assert.Equal(100, env.Vm.InstallProgress);
        Assert.Equal("已更新到 v1.0.16", env.Vm.InstallProgressDetail);
        Assert.False(env.Vm.IsInstalling);
    }

    [Fact]
    public async Task Install_VersionReadFailureAfterSuccess_StillSucceeds()
    {
        var env = Create(check: UpdateAvailable());
        env.Host.State = ServerState.Stopped;
        env.Updates.InstalledVersionException = new TimeoutException("version timed out");
        await env.Vm.CheckForUpdatesCommand.ExecuteAsync(null);

        await env.Vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.False(env.Vm.IsInstalling);
        Assert.False(env.Vm.IsInstallFailed);
        Assert.False(env.Vm.HasUpdate);
        Assert.Equal("安装完成。", env.Vm.UpdateStatusText);
        Assert.Contains(env.Notifications.Messages, m => m.Kind == "success" && m.Title == "FLM Core 已更新");
    }

    [Fact]
    public async Task RunDiagnostics_NotReady_ReportsFailure()
    {
        var env = Create();
        env.Validation.Report = new ValidationReport
        {
            Ready = false,
            Platform = "aie2p",
            HostPlatform = "windows",
            NpuDriverOk = false,
            Raw = "{}",
        };

        await env.Vm.RunDiagnosticsCommand.ExecuteAsync(null);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Equal("硬件自检失败", error.Title);
        Assert.Contains("aie2p", error.Detail);
        Assert.DoesNotContain(env.Notifications.Messages, m => m.Kind == "success");
    }

    [Fact]
    public async Task RunDiagnostics_ReadyAndDriverOk_ReportsSuccess()
    {
        var env = Create();
        env.Validation.Report = new ValidationReport
        {
            Ready = true,
            Platform = "aie2p",
            HostPlatform = "windows",
            NpuDriverOk = true,
            Raw = "{}",
        };

        await env.Vm.RunDiagnosticsCommand.ExecuteAsync(null);

        var success = Assert.Single(env.Notifications.Messages, m => m.Kind == "success");
        Assert.Equal("硬件自检通过", success.Title);
        Assert.Contains("驱动正常", success.Detail);
        Assert.DoesNotContain(env.Notifications.Messages, m => m.Kind == "error");
    }

    [Fact]
    public async Task RunDiagnostics_NullReport_ReportsFailure()
    {
        var env = Create();
        env.Validation.Report = null;

        await env.Vm.RunDiagnosticsCommand.ExecuteAsync(null);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Equal("硬件自检失败", error.Title);
        Assert.Equal("flm validate 未返回可用报告", error.Detail);
    }

    [Fact]
    public async Task RunDiagnostics_Exception_ReportsFailure()
    {
        var env = Create();
        env.Validation.Exception = new InvalidOperationException("validate exploded");

        await env.Vm.RunDiagnosticsCommand.ExecuteAsync(null);

        var error = Assert.Single(env.Notifications.Messages, m => m.Kind == "error");
        Assert.Equal("validate exploded", error.Detail);
    }

    private static UpdateCheckResult UpdateAvailable() => new(
        "1.0.15",
        new FlmRelease { Version = "1.0.16", Notes = "notes" },
        true,
        null);

    // ---- test doubles ----

    private sealed class DeepCopyStore : IAppSettingsStore
    {
        private AppSettings _current;

        public DeepCopyStore(AppSettings initial)
        {
            _current = Clone(initial);
        }

        public AppSettings Current => Clone(_current);

        public int SaveCount { get; private set; }

        public AppSettings Load() => Clone(_current);

        public void Save(AppSettings settings)
        {
            _current = Clone(settings);
            SaveCount++;
        }

        private static AppSettings Clone(AppSettings source) => new()
        {
            MinimizeToTray = source.MinimizeToTray,
            WindowWidth = source.WindowWidth,
            WindowHeight = source.WindowHeight,
            ThemeDark = source.ThemeDark,
            UseModelScope = source.UseModelScope,
            CheckForUpdatesOnStart = source.CheckForUpdatesOnStart,
            TranscriptionOutputDirectory = source.TranscriptionOutputDirectory,
            AudioConversionDirectory = source.AudioConversionDirectory,
            KeepConvertedAudio = source.KeepConvertedAudio,
            StopServerBeforeUpdate = source.StopServerBeforeUpdate,
        };
    }

    private sealed class FakeTheme(AppTheme initial) : IThemeService
    {
        public AppTheme Current { get; private set; } = initial;

        public event EventHandler<AppTheme>? ThemeChanged;

        public void Apply(AppTheme theme)
        {
            Current = theme;
            ThemeChanged?.Invoke(this, theme);
        }

        public void Toggle() => Apply(Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);
    }

    private sealed class FakeUpdates : IUpdateService
    {
        public UpdateCheckResult CheckResult { get; set; } = new(null, null, false, null);

        public Exception? CheckException { get; set; }

        public string? InstalledVersion { get; set; } = "1.0.14";

        public Exception? InstalledVersionException { get; set; }

        public UpdateInstallResult InstallResult { get; set; } = new(true, "安装完成。");

        public Exception? InstallException { get; set; }

        public Func<FlmRelease, IProgress<UpdateInstallProgress>?, CancellationToken, Task<UpdateInstallResult>>? InstallHandler { get; set; }

        public IProgress<UpdateInstallProgress>? LastProgress { get; set; }

        public int InstallCalls { get; private set; }

        public Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default)
        {
            if (InstalledVersionException is not null)
            {
                throw InstalledVersionException;
            }

            return Task.FromResult(InstalledVersion);
        }

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            if (CheckException is not null)
            {
                throw CheckException;
            }

            return Task.FromResult(CheckResult);
        }

        public Task<UpdateInstallResult> InstallAsync(
            FlmRelease release,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            InstallCalls++;
            LastProgress = progress;
            if (InstallException is not null)
            {
                throw InstallException;
            }

            return InstallHandler is { } handler
                ? handler(release, progress, cancellationToken)
                : Task.FromResult(InstallResult);
        }
    }

    private sealed class FakeLocator : IFlmLocator
    {
        public string? ExecutablePath => "flm.exe";

        public bool IsAvailable => true;

        public int RefreshCount { get; private set; }

        public string? Refresh()
        {
            RefreshCount++;
            return ExecutablePath;
        }
    }

    private sealed class FakeCli : IFlmCli
    {
        public Task<FlmProcessResult> RunAsync(
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IFlmProcess Start(
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment = null) =>
            throw new NotSupportedException();
    }

    private sealed class FakeServerHost : IFlmServerHost
    {
        public ServerState State { get; set; } = ServerState.Stopped;

        public IReadOnlyList<string> Arguments => [];

        public ServeSettings? CurrentSettings { get; set; }

        public int StartCalls { get; private set; }

        public int StopCalls { get; private set; }

        public ServeSettings? LastStartSettings { get; private set; }

        public Exception? StopException { get; set; }

        public Exception? StartException { get; set; }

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

        public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
        {
            StartCalls++;
            LastStartSettings = settings;
            if (StartException is not null)
            {
                throw StartException;
            }

            CurrentSettings = settings;
            State = ServerState.Running;
            return Task.FromResult(true);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            if (StopException is not null)
            {
                throw StopException;
            }

            State = ServerState.Stopped;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeValidation : INpuValidationCache
    {
        public ValidationReport? Report { get; set; }

        public Exception? Exception { get; set; }

        public ValidationReport? Last => Report;

        public DateTimeOffset? LoadedAt => null;

        public string? Platform => Report?.Platform;

        public Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default)
        {
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Report);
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

        public void Info(string title, string? detail = null) => Messages.Add(("info", title, detail));

        public void Success(string title, string? detail = null) => Messages.Add(("success", title, detail));

        public void Warning(string title, string? detail = null) => Messages.Add(("warning", title, detail));

        public void Error(string title, string? detail = null) => Messages.Add(("error", title, detail));
    }
}
