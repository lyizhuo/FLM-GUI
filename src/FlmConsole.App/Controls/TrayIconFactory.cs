using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FlmConsole.App.Controls;

/// <summary>
/// Builds the tray icon in code so no binary asset is checked in.
/// </summary>
/// <remarks>
/// Drawn with WPF's own rendering stack rather than System.Drawing: pulling in
/// WinForms for one icon would add a whole toolkit to the app, and WPF can
/// rasterise straight to a bitmap. The mark mirrors the caption's — a rounded
/// tile in the accent gradient with an "F".
/// </remarks>
public static class TrayIconFactory
{
    /// <summary>
    /// Renders the icon at <paramref name="size"/> pixels. The caller owns it.
    /// </summary>
    public static System.Drawing.Icon Create(int size = 32)
    {
        var bitmap = Render(size);

        // The hardcodet tray library wants a System.Drawing.Icon, so the
        // rendered bitmap is written into an ICO container and loaded from bytes.
        var iconBytes = BuildIconFile(bitmap);
        return new System.Drawing.Icon(new MemoryStream(iconBytes));
    }

    private static BitmapSource Render(int size)
    {
        var accent = Color.FromRgb(0xC9, 0x64, 0x42);
        var accentStrong = Color.FromRgb(0xB4, 0x5A, 0x3B);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var inset = size / 16d;
            var tile = new Rect(inset, inset, size - inset * 2, size - inset * 2);
            var radius = tile.Width / 5;

            var gradient = new LinearGradientBrush(accent, accentStrong, 45);
            dc.DrawRoundedRectangle(gradient, null, tile, radius, radius);

            var text = new FormattedText(
                "F",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                tile.Height * 0.62,
                Brushes.White,
                1.0);

            var origin = new Point(
                tile.X + (tile.Width - text.Width) / 2,
                tile.Y + (tile.Height - text.Height) / 2);

            dc.DrawText(text, origin);
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// Wraps a bitmap in the ICO container so the icon owns its bytes.
    /// </summary>
    private static byte[] BuildIconFile(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var pngStream = new MemoryStream();
        encoder.Save(pngStream);
        var png = pngStream.ToArray();

        var header = new byte[22];

        // ICONDIR
        header[2] = 1;                      // type: icon
        header[4] = 1;                      // one image

        // ICONDIRENTRY
        header[6] = (byte)(bitmap.PixelWidth >= 256 ? 0 : bitmap.PixelWidth);
        header[7] = (byte)(bitmap.PixelHeight >= 256 ? 0 : bitmap.PixelHeight);
        header[10] = 1;                     // colour planes
        header[12] = 32;                    // bits per pixel
        BitConverter.GetBytes(png.Length).CopyTo(header, 14);
        BitConverter.GetBytes(22).CopyTo(header, 18);

        var bytes = new byte[22 + png.Length];
        header.CopyTo(bytes, 0);
        png.CopyTo(bytes, 22);
        return bytes;
    }
}
