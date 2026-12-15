using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;

namespace FlmConsole.App.Controls;

/// <summary>
/// A borderless window that keeps the native resize border, snap layouts and
/// dragging, but draws no system caption.
/// </summary>
/// <remarks>
/// <para>
/// Keeping <see cref="WindowChrome"/> rather than <c>WindowStyle=None</c> matters:
/// a plain borderless window loses window snapping, the resize frame and the
/// Windows 11 maximise behaviour. This class keeps them and only removes the
/// caption, which is what modern desktop apps do.
/// </para>
/// <para>
/// The title bar area is marked with the attached property
/// <see cref="IsDragAreaProperty"/>; controls placed inside it stay clickable
/// because hit testing is arranged per element.
/// </para>
/// </remarks>
public static class ChromeHelper
{
    private const double ResizeBorder = 6;
    private const double CaptionHeight = 40;

    /// <summary>
    /// Applies the borderless-with-native-behaviour chrome.
    /// </summary>
    public static void Apply(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        window.WindowStyle = WindowStyle.SingleBorderWindow;
        window.AllowsTransparency = false;
        window.ResizeMode = ResizeMode.CanResize;

        // An opaque background: the rounded shape comes from the compositor
        // below, not from a Border inside the window. A transparent window
        // background would show an opaque square behind the corner radii.
        // Keep the DynamicResource lookup so the surface follows theme changes;
        // assigning TryFindResource's current brush would pin the startup
        // palette. Fall back to white only when no palette is loaded at all.
        if (window.TryFindResource("BgBrush") is null)
        {
            window.Background = System.Windows.Media.Brushes.White;
        }
        else
        {
            window.SetResourceReference(Window.BackgroundProperty, "BgBrush");
        }

        // Windows 11 rounds and clips the window itself, so the corner arcs are
        // real rather than painted decoration.
        window.SourceInitialized += (_, _) => DwmCorners.Apply(window);

        // WindowChrome is an attached property, not a Window member.
        // CaptionHeight must be non-negative; 0 removes the system caption
        // entirely. Aero Snap still works because ResizeBorderThickness is set
        // and the app calls DragMove from its own drag surface.
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(ResizeBorder),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
    }

    /// <summary>
    /// Marks an element as part of the draggable title bar.
    /// </summary>
    public static void SetIsDragArea(DependencyObject element, bool value) =>
        element.SetValue(IsDragAreaProperty, value);

    public static bool GetIsDragArea(DependencyObject element) =>
        (bool)element.GetValue(IsDragAreaProperty);

    /// <summary>
    /// True when the element belongs to the window's drag area.
    /// </summary>
    public static readonly DependencyProperty IsDragAreaProperty =
        DependencyProperty.RegisterAttached(
            "IsDragArea",
            typeof(bool),
            typeof(ChromeHelper),
            new FrameworkPropertyMetadata(false, OnIsDragAreaChanged));

    private static void OnIsDragAreaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        if (e.NewValue is true)
        {
            element.MouseLeftButtonDown += OnDragAreaMouseDown;
        }
        else
        {
            element.MouseLeftButtonDown -= OnDragAreaMouseDown;
        }
    }

    private static void OnDragAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        // Do not steal the click from an interactive child (button, text box).
        var source = e.OriginalSource as DependencyObject;
        while (source is not null && source != element)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox)
            {
                return;
            }

            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }

        if (Window.GetWindow(element) is not { } window)
        {
            return;
        }

        // A custom caption no longer gets the system double-click behaviour.
        if (e.ClickCount == 2)
        {
            window.WindowState = window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 1)
        {
            try
            {
                window.DragMove();
            }
            catch (InvalidOperationException)
            {
                // The mouse was released before the drag could start.
            }

            e.Handled = true;
        }
    }
}
