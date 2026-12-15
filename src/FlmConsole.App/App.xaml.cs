using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using FlmConsole.App.Services;
using FlmConsole.App.Theme;
using FlmConsole.App.ViewModels;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;
using FlmConsole.Core.Update;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        // A failing command (a timeout, a missing flm.exe, an unexpected
        // response) must never take the whole process down. Log it and show a
        // toast instead of showing Windows' crash dialog.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogUnhandled(ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogUnhandled(args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);

        var services = new ServiceCollection();
        ConfigureServices(services);
        _services = services.BuildServiceProvider();
        _services.GetRequiredService<ILogger<App>>().LogInformation(
            "FLM Console {Version} starting; log file: {LogPath}",
            typeof(App).Assembly.GetName().Version?.ToString(3),
            AppLog.FilePath);

        // The palette must be in place before any window renders.
        var theme = _services.GetRequiredService<IThemeService>();
        var settings = _services.GetRequiredService<IAppSettingsStore>().Load();
        theme.Apply(settings.ThemeDark ? AppTheme.Dark : AppTheme.Light);

        // Headless snapshot runs may force either palette without touching the
        // user's persisted theme: --render-snapshots <dir> --light|--dark.
        if (e.Args.Contains("--light", StringComparer.OrdinalIgnoreCase))
        {
            theme.Apply(AppTheme.Light);
        }
        else if (e.Args.Contains("--dark", StringComparer.OrdinalIgnoreCase))
        {
            theme.Apply(AppTheme.Dark);
        }

        // Headless mode: render the pages to PNG and exit without ever showing a
        // window. Used for layout verification without disturbing the desktop.
        if (e.Args.Length > 0 && e.Args[0] == "--render-snapshots")
        {
            var outputDirectory = e.Args.Length > 1
                ? e.Args[1]
                : Path.Combine(Path.GetTempPath(), "flm-snapshots");
            await RenderSnapshotsAndExitAsync(outputDirectory).ConfigureAwait(true);
            return;
        }

        var window = new MainWindow
        {
            DataContext = _services.GetRequiredService<MainViewModel>(),
        };

        // Load after the window is visible so slow I/O never delays first paint.
        window.Loaded += async (_, _) =>
        {
            if (window.DataContext is MainViewModel vm)
            {
                await vm.InitializeAsync().ConfigureAwait(true);
            }
        };

        // Fit before showing: the old fixed 1240x820 size was larger than a
        // 1280x800 desktop once DPI scaling was taken into account.
        Controls.WindowSizing.Apply(window, settings.WindowWidth, settings.WindowHeight);

        MainWindow = window;

        // Closing fires even when minimize-to-tray cancels it; storing the
        // size there means a later tray exit has a valid value to keep.
        window.Closing += (_, _) => SaveWindowSize(window);

        // A Windows logoff/shutdown must close the window even when
        // minimize-to-tray is on; otherwise Closing would cancel it.
        SessionEnding += (_, _) => _isShuttingDown = true;
        window.Show();

        // Opt-in background check; it must not delay first paint or fail the
        // launch when GitHub is unreachable.
        _ = CheckForUpdatesOnStartAsync(_services, settings);

        // The tray icon is created once the window exists so it can restore it.
        var tray = _services.GetRequiredService<ITrayService>();

        // "Minimize to tray" persisted in settings decides whether the close
        // button hides the window or exits; the tray menu's Exit always quits.
        if (settings.MinimizeToTray)
        {
            // Hiding the only window must not end the process; the tray keeps
            // the app alive and its Exit menu item shuts it down explicitly.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            tray.Initialize(window);
            tray.ShutdownRequested += (_, _) => _isShuttingDown = true;

            window.Closing += (sender, args) =>
            {
                // A real shutdown (tray Exit, WM_ENDSESSION) must go through.
                if (_isShuttingDown)
                {
                    return;
                }

                args.Cancel = true;
                ((Window)sender!).Hide();
                tray.Notify("FLM Console 仍在运行", "双击托盘图标可以重新打开窗口。");
            };
        }
    }

    /// <summary>Set once a real shutdown begins so Closing stops hiding.</summary>
    private bool _isShuttingDown;

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogUnhandled(e.Exception);
        try
        {
            _services?.GetService<INotificationService>()?.Error("发生未处理的错误", e.Exception.Message);
        }
        catch (Exception)
        {
            // Reporting must never throw again.
        }

        // The shell keeps running; the affected operation has already failed.
        e.Handled = true;
    }

    private void LogUnhandled(Exception exception)
    {
        try
        {
            var logger = _services?.GetService<ILogger<App>>();
            if (logger is not null)
            {
                logger.LogError(exception, "Unhandled exception");
                return;
            }
        }
        catch (Exception)
        {
            // Fall through to the file append below.
        }

        try
        {
            Directory.CreateDirectory(AppLog.Directory);
            File.AppendAllText(
                AppLog.FilePath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [ERR] Unhandled: {exception}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }

    /// <summary>
    /// Stores the normal (not maximized) window size so the next launch can
    /// restore it. The startup path still validates it against the work area.
    /// </summary>
    private void SaveWindowSize(Window window)
    {
        if (_services is null)
        {
            return;
        }

        var bounds = window.RestoreBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var store = _services.GetService<IAppSettingsStore>();
        if (store is null)
        {
            return;
        }

        // Reload first: the settings page may have saved newer preferences than
        // the snapshot loaded at startup.
        var settings = store.Load();
        settings.WindowWidth = bounds.Width;
        settings.WindowHeight = bounds.Height;
        store.Save(settings);
    }

    /// <summary>
    /// Runs the opt-in update check after the shell is on screen, then surfaces
    /// a toast if GitHub has a newer FLM Core. Failures are silent: a missing
    /// network must not turn into a startup error dialog.
    /// </summary>
    private static async Task CheckForUpdatesOnStartAsync(IServiceProvider services, Services.AppSettings settings)
    {
        if (!settings.CheckForUpdatesOnStart)
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            var updates = services.GetRequiredService<IUpdateService>();
            var check = await updates.CheckAsync().ConfigureAwait(false);

            if (!check.UpdateAvailable || check.Latest is not { } latest || Current is null)
            {
                return;
            }

            var notifications = services.GetRequiredService<INotificationService>();
            await Current.Dispatcher.InvokeAsync(() => notifications.Warning(
                $"FLM Core 有新版本 v{latest.Version}",
                $"当前 v{check.InstalledVersion}，可在「设置」页更新"));
        }
        catch (Exception)
        {
            // Best effort only.
        }
    }

    /// <summary>
    /// Initialises the view models and writes page snapshots, then shuts down.
    /// Never creates or shows a window.
    /// </summary>
    private async Task RenderSnapshotsAndExitAsync(string outputDirectory)
    {
        try
        {
            var viewModel = _services!.GetRequiredService<MainViewModel>();
            await viewModel.InitializeAsync().ConfigureAwait(true);

            var files = await Rendering.SnapshotRenderer.RenderAllAsync(viewModel, outputDirectory).ConfigureAwait(true);

            foreach (var file in files)
            {
                Console.WriteLine(file);
            }

            Console.WriteLine($"RENDERED {files.Count} -> {outputDirectory}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
            return;
        }

        Shutdown(0);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder =>
        {
            builder.AddDebug();
            builder.AddProvider(new FileLoggerProvider());
            builder.SetMinimumLevel(LogLevel.Information);
        });

        // ---- infrastructure ----

        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IAppSettingsStore, AppSettingsStore>();
        services.AddSingleton<ITrayService, TrayService>();

        // Unsupported audio (m4a/aac/wma) is converted through Media
        // Foundation before upload; the converter is stateless.
        services.AddSingleton<IAudioPreprocessor, AudioPreprocessor>();

        // CPU/memory/iGPU/NPU load from Windows' own counters; the app polls
        // this whether or not flm serve is running.
        services.AddSingleton<ISystemMetricsSampler, SystemMetricsSampler>();

        services.AddSingleton<IFlmLocator, FlmLocator>();
        services.AddSingleton<IFlmCli, FlmCli>();

        services.AddSingleton<IModelPathService, ModelPathService>();

        // One shared catalogue: 'flm list' spawns a process, so pages must not
        // each run their own copy on first activation.
        services.AddSingleton<IModelCatalog, ModelCatalog>();

        // Same reasoning as the catalogue: 'flm validate' spawns a process, so
        // the dashboard and the storage page share one cached report.
        services.AddSingleton<INpuValidationCache, NpuValidationCache>();
        services.AddSingleton<IModelDownloadService, ModelDownloadService>();
        services.AddSingleton<IUpdateService>(sp => new UpdateService(
            sp.GetRequiredService<IFlmCli>(),
            CreateHttpClient(TimeSpan.FromMinutes(10)),
            sp.GetRequiredService<ILogger<UpdateService>>()));

        // Transcription is the one call that can legitimately take tens of
        // minutes: FLM answers only when the file is finished. Give it its own
        // client without a timeout; the user can still stop it, and all other
        // calls keep the short one.
        services.AddSingleton<IFlmServerClient>(_ => new FlmServerClient(
            CreateHttpClient(TimeSpan.FromMinutes(10)),
            CreateHttpClient(Timeout.InfiniteTimeSpan)));
        services.AddSingleton<IFlmServerHost, FlmServerHost>();

        // ---- pages ----

        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<ModelsViewModel>();
        services.AddSingleton<TranscriptionViewModel>();
        services.AddSingleton<TranslationViewModel>();
        services.AddSingleton<ChatViewModel>();
        services.AddSingleton<ServerViewModel>();
        services.AddSingleton<StorageViewModel>();
        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton<MainViewModel>();
    }

    /// <summary>
    /// A client with an explicit timeout: local inference on a large model can
    /// take minutes, and streaming requests are bounded by their own token.
    /// </summary>
    private static HttpClient CreateHttpClient(TimeSpan timeout) => new()
    {
        BaseAddress = new Uri("http://127.0.0.1:52625"),
        Timeout = timeout,
        DefaultRequestHeaders =
        {
            { "User-Agent", "FlmConsole/0.1" },
        },
    };

    protected override void OnExit(ExitEventArgs e)
    {
        _isShuttingDown = true;
        try
        {
            if (MainWindow is { } window)
            {
                SaveWindowSize(window);
            }

            if (_services is not null)
            {
                var logger = _services.GetService<ILogger<App>>();

                // Release the tray icon on the UI thread before any blocking
                // shutdown wait.
                if (_services.GetService<ITrayService>() is { } tray)
                {
                    try
                    {
                        (tray as IDisposable)?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Could not dispose the tray icon");
                    }
                }

                // Stop the child process before the app exits; a server left
                // running would keep the NPU busy for the next launch. OnExit
                // is called on the UI thread while the dispatcher is winding
                // down, so an async void handler would return at the first
                // await and let the process exit before the cleanup finished.
                // All awaits inside these calls use ConfigureAwait(false), so
                // blocking here cannot deadlock the UI thread.
                try
                {
                    var main = _services.GetService<MainViewModel>();
                    if (main is not null)
                    {
                        main.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Failed to stop the server while exiting");
                }

                try
                {
                    _services.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Failed to dispose services while exiting");
                }

                _services = null;
            }
        }
        finally
        {
            base.OnExit(e);
        }
    }
}
