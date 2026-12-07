using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FlmConsole.App.Controls;

/// <summary>
/// Asks the Windows 11 compositor to round and clip the window corners.
/// </summary>
/// <remarks>
/// This is the correct way to get rounded corners on Windows 11: DWM clips the
/// window to the arc, so nothing opaque shows through the corners. Drawing the
/// radius with a Border inside an opaque window leaves the window's own square
/// background visible behind it, which reads as dark square corners.
/// </remarks>
public static class DwmCorners
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    /// <summary>
    /// Applies rounded corners. No-op on Windows 10, where the attribute is
    /// unknown and the call simply fails.
    /// </summary>
    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // dwmapi is always present on Windows; nothing to do if it is not.
        }
        catch (EntryPointNotFoundException)
        {
            // Older builds lack this attribute; the window stays square.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);
}
