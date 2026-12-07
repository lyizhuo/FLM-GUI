using System.Windows;
using FlmConsole.App.Controls;

namespace FlmConsole.App;

/// <summary>
/// The shell window. Uses a borderless chrome with a self-drawn caption so the
/// app reads as one continuous surface.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ChromeHelper.Apply(this);
        StateChanged += (_, _) => SyncMaximizeVisual();

    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnToggleMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Keeps the edge radius off when maximised, so the window does not show
    /// rounded corners floating over the desktop.
    /// </summary>
    private void SyncMaximizeVisual()
    {
        if (RootSurface is null)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        RootSurface.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(8);
        RootSurface.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);

        // A maximized borderless window overhangs the work area by the resize
        // border on each side; drop the resize frame so no edge is clipped.
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.ResizeBorderThickness = maximized
                ? new Thickness(0)
                : new Thickness(Padding.Left > 0 ? 6 : 6);
        }
    }
}
