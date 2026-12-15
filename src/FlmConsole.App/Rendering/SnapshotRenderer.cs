using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlmConsole.App.ViewModels;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Update;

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
        // Cover the real window range: wide desktop, default window, the
        // minimum width, and the point where the navigation rail collapses.
        var targets = sizes ?? [(1600, 900), (1280, 800), (1100, 760), (900, 700)];

        var pages = new (string Name, PageViewModel Page)[]
        {
            ("overview", viewModel.Overview),
            ("models", viewModel.Models),
            ("asr", viewModel.Transcription),
            ("translate", viewModel.Translation),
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

        RenderTranslationDetails(viewModel.Translation, outputDirectory, targets, written);
        RenderUpdateActivity(viewModel, outputDirectory, written);

        // Restore the page to its normal empty state so this debug pass does
        // not leak sample history into a later real capture.
        viewModel.Translation.ClearHistoryCommand.Execute(null);

        return written;
    }

    /// <summary>
    /// The top-bar update card only exists while an update runs. Reproduce
    /// both phases off-screen so its layout and progress can be inspected
    /// without downloading a real installer.
    /// </summary>
    private static void RenderUpdateActivity(
        MainViewModel viewModel,
        string outputDirectory,
        IReadOnlyList<string> written)
    {
        // The shell's top bar lives in MainWindow and cannot be detached before
        // Show() without losing its bindings. Render the settings status strip,
        // which uses the same update state and is the page users see after the
        // top-bar card sends them here.
        var states = new (string Name, UpdateInstallProgress Progress)[]
        {
            ("update-download", new UpdateInstallProgress(
                UpdateInstallStage.Downloading, 42, 16_000_000, 38_000_000)),
            ("update-install", new UpdateInstallProgress(UpdateInstallStage.Installing)),
        };

        foreach (var (name, progress) in states)
        {
            viewModel.Settings.SimulateUpdateProgress(progress);
            var path = Path.Combine(outputDirectory, $"{name}.png");
            try
            {
                RenderPage(viewModel.Settings, 1100, 760, path);
                ((List<string>)written).Add(path);
            }
            catch (Exception ex)
            {
                File.WriteAllText(path + ".error.txt", ex.ToString());
            }
        }

        // The simulated progress is debug-only; restore the page so a later
        // capture (or anything that keeps the process alive) does not show a
        // permanent fake 42% download.
        viewModel.Settings.ResetSimulatedUpdateState();
    }

    /// <summary>
    /// The translation page has three interaction surfaces a plain page shot
    /// cannot show: the language picker, the sampling popover and a populated
    /// history row with its delete affordance. Render these states off-screen.
    /// </summary>
    private static void RenderTranslationDetails(
        TranslationViewModel translation,
        string outputDirectory,
        IReadOnlyList<(int Width, int Height)> targets,
        IReadOnlyList<string> written)
    {
        var states = new (string Name, Action Prepare)[]
        {
            ("translate-language", () =>
            {
                translation.OpenLanguageListCommand.Execute(null);
                translation.IsParametersOpen = false;
            }),
            ("translate-settings", () =>
            {
                translation.CloseLanguageListCommand.Execute(null);
                translation.IsParametersOpen = true;
            }),
            ("translate-history", () =>
            {
                translation.CloseLanguageListCommand.Execute(null);
                translation.IsParametersOpen = false;
                if (translation.History.Count == 0)
                {
                    translation.History.Add(new TranslationHistoryRow
                    {
                        Source = "清晨的光落在桌上，笔记本风扇开始转动。今天我们在 NPU 上测试翻译质量。",
                        Result = "The morning light falls on the desk, and the laptop fans begin to spin. " +
                                 "Today we are testing translation quality on the NPU.",
                        TargetLanguage = "英语",
                        TargetAbbreviation = "en",
                        Model = "hy-mt3-flash:1.8b",
                        Time = "14:32",
                    });
                    translation.History.Add(new TranslationHistoryRow
                    {
                        Source = "本地推理不应该依赖云端。",
                        Result = "Local inference should not depend on the cloud.",
                        TargetLanguage = "英语",
                        TargetAbbreviation = "en",
                        Model = "hy-mt3-flash:1.8b",
                        Time = "14:35",
                    });
                }
            }),
        };

        foreach (var (stateName, prepare) in states)
        {
            prepare();
            foreach (var (width, height) in targets)
            {
                var path = Path.Combine(outputDirectory, $"{stateName}-{width}.png");
                try
                {
                    RenderPage(translation, width, height, path);
                    ((List<string>)written).Add(path);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(path + ".error.txt", ex.ToString());
                }
            }
        }

        translation.CloseLanguageListCommand.Execute(null);
        translation.CloseParametersCommand.Execute(null);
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
        // The page templates are direct entries of Application.Resources (the
        // merged dictionaries hold only the palette and the styles), so a single
        // resource lookup is what finds them. Returning null still works because
        // the ContentPresenter falls back to the implicit DataTemplate, but the
        // explicit lookup keeps the intent visible and survives template moves.
        return Application.Current?.TryFindResource(new DataTemplateKey(viewModel.GetType())) as DataTemplate;
    }
}
