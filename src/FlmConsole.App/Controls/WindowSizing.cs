using System.Windows;

namespace FlmConsole.App.Controls;

/// <summary>
/// Chooses the initial window size and keeps it inside the monitor's work area.
/// </summary>
/// <remarks>
/// WPF sizes are device-independent pixels. On a 200% display the old
/// 1240x820 window was really 2480x1640 physical pixels, taller than the
/// screen, so it opened with its top and bottom outside the desktop. This
/// mirrors Magpie's approach: use a sane default, restore a saved size only if
/// it still fits, and shrink proportionally as a last resort on tiny screens.
/// </remarks>
public static class WindowSizing
{
    /// <summary>
    /// The normal first-run size. Wider than Magpie's 980x690 because the
    /// shell has a 232px rail and the pages were laid out for a dense console.
    /// </summary>
    public static readonly Size DefaultSize = new(1100, 720);

    /// <summary>The design minimum; lowered only when the screen itself is smaller.</summary>
    public static readonly Size DefaultMinSize = new(900, 600);

    /// <summary>
    /// Resolves the startup size from the available work area and an optional
    /// saved size. A saved size that no longer fits is discarded in favour of
    /// the default, just as Magpie does.
    /// </summary>
    public static Size Resolve(Size workArea, Size? saved)
    {
        var hasWorkArea = double.IsFinite(workArea.Width) && double.IsFinite(workArea.Height)
                          && workArea.Width > 0 && workArea.Height > 0;
        if (!hasWorkArea)
        {
            return saved is { } fallback && IsUsableSavedSize(fallback, DefaultMinSize)
                ? fallback
                : DefaultSize;
        }

        // On a screen smaller than the design minimum, the effective minimum
        // shrinks with the work area so the window can still fit.
        var minimum = new Size(
            Math.Min(DefaultMinSize.Width, workArea.Width),
            Math.Min(DefaultMinSize.Height, workArea.Height));

        // Restore the user's size only when it is still usable: a saved size
        // larger than this monitor would open half off-screen, and a tiny or
        // corrupt value (e.g. 200x150 in settings.json) is ignored so the
        // window never opens below the design minimum and shrinks its own
        // MinWidth/MinHeight to match.
        if (saved is { } restored
            && IsUsableSavedSize(restored, minimum)
            && restored.Width >= minimum.Width
            && restored.Height >= minimum.Height
            && restored.Width <= workArea.Width
            && restored.Height <= workArea.Height)
        {
            return restored;
        }

        if (DefaultSize.Width <= workArea.Width && DefaultSize.Height <= workArea.Height)
        {
            return DefaultSize;
        }

        // Too small for the normal window: use 80% of the work area while
        // preserving the default aspect ratio.
        var width = workArea.Width * 0.8;
        var height = width * DefaultSize.Height / DefaultSize.Width;
        if (height > workArea.Height)
        {
            height = workArea.Height * 0.8;
            width = height * DefaultSize.Width / DefaultSize.Height;
        }

        return new Size(width, height);
    }

    private static bool IsUsableSavedSize(Size size, Size minimum) =>
        double.IsFinite(size.Width) && double.IsFinite(size.Height)
        && size.Width > 0 && size.Height > 0
        && size.Width >= minimum.Width && size.Height >= minimum.Height;

    /// <summary>
    /// Applies the resolved size and lowers the minimum only if the display
    /// cannot accommodate the design minimum. Leaves placement to
    /// <see cref="Window.WindowStartupLocation"/>.
    /// </summary>
    public static void Apply(Window window, double savedWidth = 0, double savedHeight = 0)
    {
        var workArea = SystemParameters.WorkArea.Size;
        var saved = savedWidth > 0 && savedHeight > 0
            ? new Size(savedWidth, savedHeight)
            : (Size?)null;
        var size = Resolve(workArea, saved);

        // A min size larger than the screen would undo all of the above.
        if (workArea.Width > 0)
        {
            window.MinWidth = Math.Min(DefaultMinSize.Width, workArea.Width);
        }

        if (workArea.Height > 0)
        {
            window.MinHeight = Math.Min(DefaultMinSize.Height, workArea.Height);
        }

        // On a very small display the resolved size may be below the design
        // minimum; never let WPF grow it back past the work area.
        if (double.IsFinite(size.Width) && size.Width > 0)
        {
            window.MinWidth = Math.Min(window.MinWidth, size.Width);
        }

        if (double.IsFinite(size.Height) && size.Height > 0)
        {
            window.MinHeight = Math.Min(window.MinHeight, size.Height);
        }

        window.Width = Math.Max(size.Width, window.MinWidth);
        window.Height = Math.Max(size.Height, window.MinHeight);

        // Center inside the work area rather than the raw screen, so the
        // taskbar cannot cover the bottom of the window. Manual placement is
        // also what lets the clamp below actually take effect.
        var area = SystemParameters.WorkArea;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = Math.Clamp(
            area.Left + (area.Width - window.Width) / 2,
            area.Left,
            Math.Max(area.Left, area.Right - window.Width));
        window.Top = Math.Clamp(
            area.Top + (area.Height - window.Height) / 2,
            area.Top,
            Math.Max(area.Top, area.Bottom - window.Height));
    }
}
