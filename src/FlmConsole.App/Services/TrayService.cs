using System.Windows;
using FlmConsole.App.Controls;
using Hardcodet.Wpf.TaskbarNotification;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.Services;

/// <summary>
/// Owns the notification-area icon: close-to-tray, restore, and a menu.
/// </summary>
public interface ITrayService
{
    /// <summary>True when the window is hidden and the app lives in the tray.</summary>
    bool IsInTray { get; }

    /// <summary>Creates the tray icon. Safe to call once.</summary>
    void Initialize(Window window);

    /// <summary>Hides the window and keeps the app running in the tray.</summary>
    void HideToTray();

    /// <summary>Restores and focuses the window.</summary>
    void ShowWindow();

    /// <summary>Removes the icon and exits the application.</summary>
    void Exit();

    /// <summary>Shows a balloon notification.</summary>
    void Notify(string title, string message, bool isWarning = false);

    /// <summary>
    /// Raised just before a deliberate exit, so the shell can tell the window's
    /// Closing handler that this close is real and not a hide-to-tray.
    /// </summary>
    event EventHandler? ShutdownRequested;
}

public sealed class TrayService(ILogger<TrayService> logger) : ITrayService, IDisposable
{
    private TaskbarIcon? _icon;
    private Window? _window;
    private System.Drawing.Icon? _generatedIcon;
    private Action<string>? _diagnosticHandler;
    private bool _disposed;

    public bool IsInTray { get; private set; }

    public void Initialize(Window window)
    {
        if (_icon is not null)
        {
            return;
        }

        _window = window;

        // Rendering the icon needs the UI thread and a live dispatcher.
        _generatedIcon = TrayIconFactory.Create(32);

        _icon = new TaskbarIcon
        {
            Icon = _generatedIcon,
            ToolTipText = "FLM Console",
        };
        TrayMenuPositioner.Register(_icon);

        _icon.TrayMouseDoubleClick += (_, _) => ShowWindow();
        _icon.ContextMenu = BuildMenu();
        _icon.TrayBalloonTipClicked += (_, _) => ShowWindow();

        _diagnosticHandler = message => logger.LogInformation("{Message}", message);
        TrayMenuPositioner.Diagnosed += _diagnosticHandler;

        logger.LogInformation("Tray icon created");
    }

    private System.Windows.Controls.ContextMenu BuildMenu()
    {
        var menu = new System.Windows.Controls.ContextMenu();

        // Hardcodet only knows the cursor point. Reposition after WPF has
        // created and measured the popup, then once more after Render because
        // the first pass may still contain a zero/temporary menu size.
        menu.Opened += (_, _) =>
        {
            TrayMenuPositioner.PlaceAboveTray(menu);
            menu.Dispatcher.BeginInvoke(
                () => TrayMenuPositioner.PlaceAboveTray(menu),
                System.Windows.Threading.DispatcherPriority.Render);
        };

        var open = new System.Windows.Controls.MenuItem { Header = "打开窗口" };
        open.Click += (_, _) => ShowWindow();
        menu.Items.Add(open);

        menu.Items.Add(new System.Windows.Controls.Separator());

        var exit = new System.Windows.Controls.MenuItem { Header = "退出" };
        exit.Click += (_, _) => Exit();
        menu.Items.Add(exit);

        return menu;
    }

    public void HideToTray()
    {
        if (_window is null)
        {
            return;
        }

        _window.Hide();
        IsInTray = true;
        logger.LogInformation("Window hidden to tray");
    }

    public void ShowWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();

        // Restoring a minimised window needs both calls to come back focused.
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
        IsInTray = false;
    }

    public void Exit()
    {
        IsInTray = false;

        // Announce the shutdown before closing, so the window's Closing handler
        // lets it through instead of hiding to the tray again.
        ShutdownRequested?.Invoke(this, EventArgs.Empty);
        Application.Current.Shutdown();
    }

    /// <summary>Raised just before a deliberate exit.</summary>
    public event EventHandler? ShutdownRequested;

    public void Notify(string title, string message, bool isWarning = false)
    {
        if (_icon is null)
        {
            return;
        }

        try
        {
            _icon.ShowBalloonTip(
                title,
                message,
                isWarning ? BalloonIcon.Warning : BalloonIcon.Info);
        }
        catch (Exception ex)
        {
            // Notifications are best-effort; a disabled tray must not crash.
            logger.LogDebug(ex, "Could not show a tray notification");
        }
    }

    /// <summary>
    /// Releases the icon. The generated <see cref="System.Drawing.Icon"/> is
    /// disposed here because nothing else owns it.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Hardcodet's TaskbarIcon is a DispatcherObject and removes the notify
        // icon through the UI dispatcher. App.OnExit can reach here on a
        // thread-pool thread after an async await, so marshal the release when
        // a dispatcher is still available.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            try
            {
                dispatcher.Invoke(DisposeOnUiThread);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                // The dispatcher is already shutting down; the process is
                // exiting and the OS reclaims the icon.
            }

            return;
        }

        DisposeOnUiThread();
    }

    private void DisposeOnUiThread()
    {
        if (_diagnosticHandler is not null)
        {
            TrayMenuPositioner.Diagnosed -= _diagnosticHandler;
            _diagnosticHandler = null;
        }

        _icon?.Dispose();
        _icon = null;
        TrayMenuPositioner.Register(null);

        _generatedIcon?.Dispose();
        _generatedIcon = null;
        _window = null;
    }
}
