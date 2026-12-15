using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Hardcodet.Wpf.TaskbarNotification;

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
    private static TaskbarIcon? _icon;

    /// <summary>Raised when a placement attempt fails or for a successful
    /// placement diagnostic. TrayService writes it to the application log.</summary>
    public static event Action<string>? Diagnosed;

    /// <summary>
    /// Registers the live notification icon for rectangle lookup, or clears the
    /// registration when the owner disposes the icon (<c>null</c>).
    /// </summary>
    public static void Register(TaskbarIcon? icon) => _icon = icon;

    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static bool PlaceAboveTray(ContextMenu menu)
    {
        var source = PresentationSource.FromVisual(menu) as HwndSource;
        if (source is null)
        {
            Diagnosed?.Invoke("Tray menu: popup has no window yet");
            return false;
        }

        var hwnd = source.Handle;
        if (!GetWindowRect(hwnd, out var windowRect))
        {
            Diagnosed?.Invoke("Tray menu: GetWindowRect failed");
            return false;
        }

        var width = windowRect.Right - windowRect.Left;
        var height = windowRect.Bottom - windowRect.Top;
        if (width <= 0 || height <= 0)
        {
            Diagnosed?.Invoke($"Tray menu: empty window rect {width}x{height}");
            return false;
        }

        var anchor = FindTrayIconRect(out var sourceDescription);
        if (anchor is null)
        {
            if (!GetPhysicalCursorPos(out var cursor) && !GetCursorPos(out cursor))
            {
                Diagnosed?.Invoke("Tray menu: no icon rect and no cursor position");
                return false;
            }

            anchor = new NativeRect
            {
                Left = cursor.X - 16,
                Top = cursor.Y - 16,
                Right = cursor.X + 16,
                Bottom = cursor.Y + 16,
            };
            sourceDescription = "cursor fallback";
        }

        var point = new NativePoint { X = anchor.Value.Left, Y = anchor.Value.Top };
        var monitor = MonitorFromPoint(point, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            Diagnosed?.Invoke("Tray menu: GetMonitorInfo failed");
            return false;
        }

        var placement = ComputePosition(
            anchor.Value.Left, anchor.Value.Top,
            anchor.Value.Right, anchor.Value.Bottom,
            width, height,
            ToScreenRect(info.Monitor), ToScreenRect(info.Work));

        // WPF may clamp the popup at its source. Move it directly in physical
        // pixels after it is open; GetWindowRect above is on the same scale.
        // TrayService calls this again after the render pass because a menu
        // that has only just opened may not have its final measured size yet.
        Diagnosed?.Invoke(
            $"Tray menu: icon=({anchor.Value.Left},{anchor.Value.Top})-({anchor.Value.Right},{anchor.Value.Bottom}) " +
            $"{sourceDescription} menu={width}x{height} -> ({placement.X},{placement.Y})");

        return SetWindowPos(
            hwnd, IntPtr.Zero, placement.X, placement.Y, 0, 0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// Asks the shell for the tray icon rectangle. Hardcodet does not expose
    /// its NOTIFYICONDATA, so reconstruct the same identifier (the same window
    /// and callback message, no GUID) and use Shell_NotifyIconGetRect. Without
    /// this, the menu can only be guessed from the mouse position, which is
    /// wrong when the icon sits inside the overflow flyout.
    /// </summary>
    private static NativeRect? FindTrayIconRect(out string sourceDescription)
    {
        sourceDescription = "Shell_NotifyIconGetRect";
        if (!TryGetTaskbarIconData(out var windowHandle, out var callbackMessageId))
        {
            return null;
        }

        var identifier = new NotifyIconIdentifier
        {
            // Shell_NotifyIconGetRect rejects a wrong cbSize. The native
            // NOTIFYICONIDENTIFIER is 40 bytes on x64 (the struct includes
            // padding around HWND and GUID), so never hard-code 16 here.
            Size = Marshal.SizeOf<NotifyIconIdentifier>(),
            WindowHandle = windowHandle,
            IconId = 0,
            Guid = Guid.Empty,
        };

        return Shell_NotifyIconGetRect(ref identifier, out var rect) == 0 ? rect : null;
    }

    /// <summary>
    /// Reads the two fields Hardcodet uses to register the icon. The library
    /// keeps this struct private, but it is a stable part of its implementation
    /// and there is no public icon-bounds API.
    /// </summary>
    private static bool TryGetTaskbarIconData(out IntPtr windowHandle, out uint callbackMessageId)
    {
        windowHandle = IntPtr.Zero;
        callbackMessageId = 0;

        var icon = FindTaskbarIcon();
        if (icon is null)
        {
            return false;
        }

        var field = typeof(TaskbarIcon).GetField(
            "iconData",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (field?.GetValue(icon) is not { } data)
        {
            return false;
        }

        var type = data.GetType();
        windowHandle = type.GetField("WindowHandle")?.GetValue(data) is IntPtr handle
            ? handle
            : IntPtr.Zero;
        callbackMessageId = type.GetField("CallbackMessageId")?.GetValue(data) is uint message
            ? message
            : 0;
        return windowHandle != IntPtr.Zero && callbackMessageId != 0;
    }

    private static TaskbarIcon? FindTaskbarIcon()
    {
        // Hardcodet does not add TaskbarIcon to a window's visual tree, so the
        // owning service registers the instance when it creates the icon.
        return _icon;
    }


    /// <summary>
    /// Calculates the menu top-left in physical pixels. The shell's tray rect
    /// is the source of truth; work area is only used for taskbar detection
    /// and final clamping. Opening above the taskbar rather than above the
    /// actual icon caused the old large vertical gap.
    /// </summary>
    public static MenuPlacement ComputePosition(
        int iconLeft,
        int iconTop,
        int iconRight,
        int iconBottom,
        int menuWidth,
        int menuHeight,
        ScreenRect monitor,
        ScreenRect work)
    {
        const int gap = 8;

        int x;
        int y;

        if (work.Bottom < monitor.Bottom)
        {
            // Bottom taskbar: anchor to the shell's tray button rect. Its
            // bottom is the taskbar's outer edge, not the small icon glyph,
            // so the menu must sit just above the button's top edge.
            x = iconRight - menuWidth;
            y = iconTop - menuHeight - gap;
        }
        else if (work.Right < monitor.Right)
        {
            x = work.Right - menuWidth - gap;
            y = iconTop - menuHeight;
        }
        else if (work.Top > monitor.Top)
        {
            x = iconRight - menuWidth;
            y = work.Top + gap;
        }
        else if (work.Left > monitor.Left)
        {
            x = work.Left + gap;
            y = iconTop - menuHeight;
        }
        else
        {
            // Auto-hide taskbar: work area and monitor match. Open just above
            // the icon.
            x = iconRight - menuWidth;
            y = iconTop - menuHeight - gap;
        }

        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - menuWidth));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - menuHeight));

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
    private struct NotifyIconIdentifier
    {
        public int Size;
        public IntPtr WindowHandle;
        public uint IconId;
        public Guid Guid;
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

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(
        ref NotifyIconIdentifier identifier,
        out NativeRect iconLocation);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
