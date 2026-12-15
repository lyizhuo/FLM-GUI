using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using FlmConsole.Core.Models;

namespace FlmConsole.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

/// <summary>
/// Blurs the page behind the model-detail drawer, matching the prototype's
/// scrim. False means no Effect at all, so idle pages keep their text crisp.
/// </summary>
public sealed class BoolToBlurEffectConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true
            ? new BlurEffect { Radius = 2.5, KernelType = KernelType.Gaussian }
            : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        false;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class KindToBadgeTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        FlmModelKind.Llm => "LLM",
        FlmModelKind.Vlm => "VLM",
        FlmModelKind.Asr => "ASR",
        FlmModelKind.Embedding => "EMB",
        FlmModelKind.Decision => "D3",
        _ => "—",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Maps a 0–1 ratio onto a width in pixels. The second binding supplies the
/// track width, so the bar follows the container as the window resizes.
/// </summary>
public sealed class RatioToWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double ratio || values[1] is not double trackWidth)
        {
            return 0d;
        }

        // The installed-model bar passes a 0–1 ratio; live load cards pass
        // percentages (0–100). Demand the unit explicitly so a real 1% load
        // cannot be mistaken for a full bar.
        var fraction = parameter is "percent" ? ratio / 100 : ratio;
        return Math.Clamp(fraction, 0, 1) * trackWidth;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        [Binding.DoNothing, Binding.DoNothing];
}

/// <summary>
/// Shows an element only when a numeric count is zero. Used for empty states.
/// </summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var count = value switch
        {
            int i => i,
            System.Collections.ICollection c => c.Count,
            _ => -1,
        };

        return count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// True when the bound value equals the converter parameter. Used for
/// radio-like chips and segmented controls.
/// </summary>
public sealed class EqualityToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is not null ? parameter : Binding.DoNothing;
}

/// <summary>
/// Turns a 0-100 sample series into a polyline point collection for a
/// sparkline. The converter parameter carries the target width and height as
/// "w,h"; the view supplies them so the curve fills the card.
/// </summary>
public sealed class SamplesToPointsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[0] is not System.Collections.IEnumerable samples)
        {
            return new PointCollection();
        }

        var width = values[1] is double w && w > 0 ? w : 180d;
        var height = values[2] is double h && h > 0 ? h : 28d;

        var points = new List<double>();
        foreach (var item in samples)
        {
            if (item is double value)
            {
                points.Add(value);
            }
        }

        if (points.Count < 2)
        {
            return new PointCollection();
        }

        var collection = new PointCollection(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var x = i / (points.Count - 1d) * width;
            // Inset by a pixel so the stroke is not clipped at the edges.
            var y = height - 1 - Math.Clamp(points[i], 0, 100) / 100d * (height - 2);
            collection.Add(new Point(x, y));
        }

        return collection;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        [Binding.DoNothing, Binding.DoNothing, Binding.DoNothing];
}
