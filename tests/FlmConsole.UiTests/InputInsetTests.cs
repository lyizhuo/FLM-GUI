using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace FlmConsole.UiTests;

/// <summary>
/// Every input puts its first glyph at the same distance from its own edge.
/// The old styles applied Padding to both the border and the content host, so
/// text boxes started 14 DIP right of combo boxes on the very same row.
/// </summary>
public class InputInsetTests
{
    /// <summary>Design inset from an input's outer edge to its first glyph.</summary>
    private const double SharedInset = 12;

    [Fact]
    public void SingleLineInputs_ShareTheSameInsetAsSelects() => RunOnSta(() =>
    {
        var theme = LoadTheme();

        var boxes = new (string StyleKey, double Expected)[]
        {
            ("TextInput", SharedInset),
            ("MonoInput", SharedInset),
            ("ParameterNumberInput", SharedInset),
            ("MultiLineInput", SharedInset),
            // Borderless editor inside a card: the container margin owns the
            // inset, so the caret must land exactly on the control origin.
            ("PlainMultiLineInput", 0),
        };

        var panel = new StackPanel { Width = 400 };
        var host = new Grid { Width = 400, Height = 800 };
        host.Children.Add(panel);

        var controls = new List<(string Key, double Expected, TextBox Box)>();
        foreach (var (styleKey, expected) in boxes)
        {
            var box = new TextBox
            {
                Style = (Style)theme[styleKey],
                Text = "Hx",
                Height = 40,
                Margin = new Thickness(0, 0, 0, 8),
            };
            panel.Children.Add(box);
            controls.Add((styleKey, expected, box));
        }

        var combo = new ComboBox { Style = (Style)theme["SelectInput"] };
        combo.Items.Add(new ComboBoxItem { Content = "Hx" });
        combo.SelectedIndex = 0;
        panel.Children.Add(combo);

        host.Measure(new Size(400, 800));
        host.Arrange(new Rect(0, 0, 400, 800));
        host.UpdateLayout();

        foreach (var (styleKey, expected, box) in controls)
        {
            var caret = box.GetRectFromCharacterIndex(0, false);
            Assert.True(
                Math.Abs(caret.X - expected) < 0.5,
                $"{styleKey}: first glyph starts at {caret.X:0.00}, expected {expected:0.00}");
        }

        var site = combo.Template.FindName("ContentSite", combo) as FrameworkElement;
        Assert.NotNull(site);
        var siteX = site!.TransformToAncestor(combo).Transform(new Point(0, 0)).X;
        Assert.True(
            Math.Abs(siteX - SharedInset) < 0.5,
            $"SelectInput: first glyph starts at {siteX:0.00}, expected {SharedInset:0.00}");
    });

    /// <summary>
    /// The placeholders in the pages are plain TextBlocks overlaid on the
    /// inputs at Margin 12; that only lines up while the shared inset is 12.
    /// </summary>
    [Fact]
    public void SharedInsetIsTheValuePlaceholdersUse()
    {
        var styles = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "FlmConsole.App", "Theme", "Styles.xaml"));
        Assert.Contains($"<Thickness x:Key=\"InputPadding\">9,0</Thickness>", styles);
        Assert.Contains($"<Thickness x:Key=\"SelectPadding\">11,0</Thickness>", styles);
    }

    private static ResourceDictionary LoadTheme()
    {
        var root = FindRepositoryRoot();
        var theme = Path.Combine(root, "src", "FlmConsole.App", "Theme");
        var merged = new ResourceDictionary();
        merged.MergedDictionaries.Add(Parse(Path.Combine(theme, "Palette.Light.xaml")));
        merged.MergedDictionaries.Add(Parse(Path.Combine(theme, "Styles.xaml")));
        return merged;
    }

    private static ResourceDictionary Parse(string path) =>
        (ResourceDictionary)XamlReader.Parse(File.ReadAllText(path));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FlmConsole.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find FlmConsole.sln from the test output directory.");
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
