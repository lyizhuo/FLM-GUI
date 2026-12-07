using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace FlmConsole.App.Controls;

/// <summary>
/// Places the tray context menu above the taskbar instead of at the cursor.
/// </summary>
/// <remarks>
/// Hardcodet opens the menu at <c>PlacementMode.AbsolutePoint</c> using the
/// cursor position. At the bottom-right tray corner the menu therefore starts
/// at the icon and WPF clamps it into the low-right corner of the screen.
/// Native tray menus open upward, so this moves the popup window itself in
/// physical pixels after it is created; the WPF and Hardcodet placement code
/// stays untouched.
/// </remarks>
public static class TrayMenuPositioner
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static bool PlaceAboveTray(ContextMenu menu)
    {
        var source = PresentationSource.FromVisual(menu) as HwndSource;
        if (source is null)
        {
            return false;
        }

        var hwnd = source.Handle;
        if (!GetWindowRect(hwnd, out var windowRect))
        {
            return false;
        }

        var width = windowRect.Right - windowRect.Left;
        var height = windowRect.Bottom - windowRect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if (!GetPhysicalCursorPos(out var cursor) && !GetCursorPos(out cursor))
        {
            return false;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        var placement = ComputePosition(
            cursor.X, cursor.Y, width, height,
            ToScreenRect(info.Monitor), ToScreenRect(info.Work));

        return SetWindowPos(
            hwnd, IntPtr.Zero, placement.X, placement.Y, 0, 0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// Calculates the menu's top-left in physical pixels. Work area excludes
    /// the taskbar, so its inset edge tells us which side the tray is on.
    /// </summary>
    public static MenuPlacement ComputePosition(
        int cursorX,
        int cursorY,
        int menuWidth,
        int menuHeight,
        ScreenRect monitor,
        ScreenRect work)
    {
        const int gap = 8;
        const int cursorAnchor = 12;

        int x;
        int y;

        if (work.Bottom < monitor.Bottom)
        {
            // Bottom taskbar (Windows 11 default): right-align near the icon
            // and put the menu's bottom edge above the taskbar.
            x = cursorX + cursorAnchor - menuWidth;
            y = work.Bottom - menuHeight - gap;
        }
        else if (work.Right < monitor.Right)
        {
            x = work.Right - menuWidth - gap;
            y = cursorY + cursorAnchor - menuHeight;
        }
        else if (work.Top > monitor.Top)
        {
            x = cursorX + cursorAnchor - menuWidth;
            y = work.Top + gap;
        }
        else if (work.Left > monitor.Left)
        {
            x = work.Left + gap;
            y = cursorY + cursorAnchor - menuHeight;
        }
        else
        {
            // Auto-hide taskbar: work area and monitor match. Open just above
            // the cursor, which is on the tray icon.
            x = cursorX + cursorAnchor - menuWidth;
            y = cursorY - menuHeight - gap;
        }

        x = Math.Clamp(x, monitor.Left, Math.Max(monitor.Left, monitor.Right - menuWidth));
        y = Math.Clamp(y, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - menuHeight));

        return new MenuPlacement(x, y);
    }

    private static ScreenRect ToScreenRect(NativeRect rect) =>
        new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom);

    public readonly record struct MenuPlacement(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetPhysicalCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
