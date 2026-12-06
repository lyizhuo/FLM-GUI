using System.Windows;
using System.Windows.Media;

namespace FlmConsole.App.Theme;

/// <summary>
/// The two palettes the app supports, mirroring the prototype's design tokens.
/// </summary>
public enum AppTheme
{
    Light,
    Dark,
}

/// <summary>
/// Swaps the resource dictionary that holds the palette and the derived brushes.
/// </summary>
public interface IThemeService
{
    AppTheme Current { get; }

    event EventHandler<AppTheme>? ThemeChanged;

    void Apply(AppTheme theme);

    void Toggle();
}

public sealed class ThemeService : IThemeService
{
    private const string LightUri = "Theme/Palette.Light.xaml";
    private const string DarkUri = "Theme/Palette.Dark.xaml";

    public AppTheme Current { get; private set; } = AppTheme.Light;

    public event EventHandler<AppTheme>? ThemeChanged;

    public void Apply(AppTheme theme)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;

        // The palette is always the first merged dictionary, so replacing it
        // keeps every Style that uses DynamicResource pointed at the new colours.
        var uri = new Uri(theme == AppTheme.Dark ? DarkUri : LightUri, UriKind.Relative);
        var palette = new ResourceDictionary { Source = uri };

        if (dictionaries.Count > 0)
        {
            dictionaries[0] = palette;
        }
        else
        {
            dictionaries.Add(palette);
        }

        Current = theme;
        ThemeChanged?.Invoke(this, theme);
    }

    public void Toggle() => Apply(Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);
}
