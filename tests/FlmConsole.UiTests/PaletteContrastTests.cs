using System.IO;
using System.Xml.Linq;

namespace FlmConsole.UiTests;

/// <summary>
/// Keeps the Magpie/WinUI-derived palette above WCAG AA for normal text. The
/// old faint/soft tones were 2.1/2.8:1 in light mode and 3.5:1 in dark mode.
/// </summary>
public class PaletteContrastTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] TextColors =
    [
        "TextColor", "TextStrongColor", "TextMutedColor", "TextSoftColor", "TextFaintColor",
    ];

    private static readonly string[] Surfaces =
    [
        "BgColor", "BgPanelColor", "BgSubtleColor", "BgMutedColor", "BgElevatedColor",
    ];

    [Theory]
    [InlineData("Palette.Light.xaml")]
    [InlineData("Palette.Dark.xaml")]
    public void ReadableText_MeetsWcagAaOnEverySurface(string paletteFile)
    {
        var palette = LoadPalette(paletteFile);

        foreach (var textKey in TextColors)
        {
            foreach (var surfaceKey in Surfaces)
            {
                var ratio = Contrast(palette[textKey], palette[surfaceKey]);
                Assert.True(ratio >= 4.5,
                    $"{paletteFile}: {textKey} on {surfaceKey} is {ratio:0.00}:1");
            }
        }
    }

    [Theory]
    [InlineData("Palette.Light.xaml")]
    [InlineData("Palette.Dark.xaml")]
    public void FilledPrimaryButton_MeetsWcagAa(string paletteFile)
    {
        var palette = LoadPalette(paletteFile);

        var ratio = Contrast(palette["OnAccentButtonColor"], palette["AccentButtonColor"]);
        Assert.True(ratio >= 4.5,
            $"{paletteFile}: on-accent text is {ratio:0.00}:1");
    }

    [Theory]
    [InlineData("Palette.Light.xaml")]
    [InlineData("Palette.Dark.xaml")]
    public void SemanticText_MeetsWcagAa(string paletteFile)
    {
        var palette = LoadPalette(paletteFile);

        var pairs = new[]
        {
            ("GreenColor", "GreenBgColor"),
            ("BlueColor", "BlueBgColor"),
            ("PurpleColor", "PurpleBgColor"),
            ("RedColor", "RedBgColor"),
            ("AmberColor", "AmberBgColor"),
        };

        foreach (var (foreground, background) in pairs)
        {
            var ratio = Contrast(palette[foreground], palette[background]);
            Assert.True(ratio >= 4.5,
                $"{paletteFile}: {foreground} on {background} is {ratio:0.00}:1");
        }
    }

    private static Dictionary<string, Rgba> LoadPalette(string file)
    {
        var root = FindRepositoryRoot();
        var path = Path.Combine(root, "src", "FlmConsole.App", "Theme", file);
        var document = XDocument.Load(path);

        return document.Descendants(Presentation + "Color")
            .Select(element => new
            {
                Key = (string?)element.Attribute(Xaml + "Key"),
                Text = element.Value.Trim(),
            })
            .Where(item => item.Key is not null)
            .ToDictionary(item => item.Key!, item => Parse(item.Text));
    }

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

    private static Rgba Parse(string value)
    {
        var hex = value.TrimStart('#');
        if (hex.Length == 6)
        {
            return new Rgba(
                255,
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }

        if (hex.Length == 8)
        {
            return new Rgba(
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16),
                Convert.ToByte(hex.Substring(6, 2), 16));
        }

        throw new FormatException($"Unsupported palette colour {value}");
    }

    private static double Contrast(Rgba foreground, Rgba background)
    {
        // Composite translucent text over its surface the way WPF does.
        var alpha = foreground.A / 255d;
        var composited = new Rgba(
            255,
            (byte)Math.Round(alpha * foreground.R + (1 - alpha) * background.R),
            (byte)Math.Round(alpha * foreground.G + (1 - alpha) * background.G),
            (byte)Math.Round(alpha * foreground.B + (1 - alpha) * background.B));

        var first = Luminance(composited);
        var second = Luminance(background);
        var light = Math.Max(first, second);
        var dark = Math.Min(first, second);
        return (light + 0.05) / (dark + 0.05);
    }

    private static double Luminance(Rgba color)
    {
        static double Channel(byte value)
        {
            var channel = value / 255d;
            return channel <= 0.04045
                ? channel / 12.92
                : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R)
               + 0.7152 * Channel(color.G)
               + 0.0722 * Channel(color.B);
    }

    private readonly record struct Rgba(byte A, byte R, byte G, byte B);
}
