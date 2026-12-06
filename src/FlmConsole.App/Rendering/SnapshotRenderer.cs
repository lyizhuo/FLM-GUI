using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlmConsole.App.ViewModels;
using FlmConsole.App.ViewModels.Pages;

namespace FlmConsole.App.Rendering;

/// <summary>
/// Renders pages to PNG files without showing a window.
/// </summary>
/// <remarks>
/// This exists so page layout can be checked without putting a window on screen:
/// it measures and arranges the real views in an off-screen container, then
/// rasterises them. Nothing appears on the desktop and no window takes focus.
/// Usage: <c>FlmConsole.exe --render-snapshots &lt;outputDir&gt;</c>.
/// </remarks>
public static class SnapshotRenderer
{
    /// <summary>
    /// Renders every page at the given sizes into <paramref name="outputDirectory"/>.
    /// </summary>
    /// <remarks>
    /// Each page is activated first: a page view model only fills its collections
    /// when shown, so rendering without activating would capture empty lists.
    /// </remarks>
    public static async Task<IReadOnlyList<string>> RenderAllAsync(
        MainViewModel viewModel,
        string outputDirectory,
        IReadOnlyList<(int Width, int Height)>? sizes = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);

        var written = new List<string>();
        var targets = sizes ?? [(1440, 900), (1100, 760)];

        var pages = new (string Name, PageViewModel Page)[]
        {
            ("overview", viewModel.Overview),
            ("models", viewModel.Models),
            ("asr", viewModel.Transcription),
            ("chat", viewModel.Chat),
            ("server", viewModel.Server),
            ("storage", viewModel.Storage),
            ("settings", viewModel.Settings),
        };

        foreach (var (name, page) in pages)
        {
            try
            {
                // Fill the page's collections exactly as navigating to it would.
                await page.ActivateAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(outputDirectory, $"{name}.activate-error.txt"), ex.ToString());
            }

            foreach (var (width, height) in targets)
            {
                var path = Path.Combine(outputDirectory, $"{name}-{width}.png");
                try
                {
                    RenderPage(page, width, height, path);
                    written.Add(path);
                }
                catch (Exception ex)
                {
                    // A broken page must not stop the other snapshots.
                    File.WriteAllText(path + ".error.txt", ex.ToString());
                }
            }
        }

        return written;
    }

    private static void RenderPage(PageViewModel page, int width, int height, string path)
    {
        var content = new ContentControl
        {
            Content = page,
            Width = width,
            Height = height,
        };

        // Pick the DataTemplate registered in App.xaml for this view model.
        content.ContentTemplate = FindTemplate(page);
        content.ApplyTemplate();

        // Lay it out at the target size; no window, no visible surface.
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);

        // Draw the page background first, since the control is transparent.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(
                Application.Current.TryFindResource("BgBrush") as Brush ?? Brushes.White,
                null,
                new Rect(0, 0, width, height));
        }

        bitmap.Render(visual);
        bitmap.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static DataTemplate? FindTemplate(object viewModel)
    {
        // The templates live in the window's ContentControl resources; look them
        // up by data type from the application resources instead.
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            var key = new DataTemplateKey(viewModel.GetType());
            if (dictionary.Contains(key) && dictionary[key] is DataTemplate template)
            {
                return template;
            }
        }

        // Fall back to a fresh instance so the snapshot still shows something.
        return null;
    }
}
