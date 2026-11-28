using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Cadence.Core;

namespace Cadence.Controls;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is Visibility.Visible) ^ Invert;
}

public sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasValue = value != null && (value is not string s || s.Length > 0);
        return hasValue ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Two-way enum ↔ bool for segmented RadioButtons: ConverterParameter is the enum member name.</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value != null && string.Equals(value.ToString(), parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true && parameter is string name ? Enum.Parse(targetType, name) : Binding.DoNothing;
}

/// <summary>Visible when the enum equals ConverterParameter (or one of a comma-separated list).</summary>
public sealed class EnumToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool match = false;
        if (value != null && parameter is string list)
            foreach (var part in list.Split(','))
                if (string.Equals(value.ToString(), part.Trim(), StringComparison.Ordinal)) { match = true; break; }
        return match ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var brush = new SolidColorBrush(ColorUtil.Parse(value as string, Colors.White));
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Formats a number with the format in ConverterParameter; NaN renders as an em dash.</summary>
public sealed class NumberFormatConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string format = parameter as string ?? "0";
        return value switch
        {
            double d when double.IsNaN(d) => "—",
            double d => d.ToString(format, CultureInfo.InvariantCulture),
            long l => l.ToString(format, CultureInfo.InvariantCulture),
            int i => i.ToString(format, CultureInfo.InvariantCulture),
            _ => value?.ToString() ?? string.Empty,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>value × factor (ConverterParameter, default 100) — e.g. 0.62 → 62 for percentage sliders.</summary>
public sealed class ScaleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double d ? d * Factor(parameter) : 0.0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double d ? d / Factor(parameter) : Binding.DoNothing;

    private static double Factor(object p) => p is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 100.0;
}

/// <summary>Intensity (0..1) × base milliseconds (ConverterParameter) → animation duration.</summary>
public sealed class IntensityToDurationConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double ms = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) ? b : 400;
        return value is double d ? d * ms : 0.0;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class DoubleToCornerRadiusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => new CornerRadius(value is double d ? d : 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Ratio (0..1) × the width given by the second binding → bar fill width.</summary>
public sealed class RatioWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double ratio || values[1] is not double width) return 0.0;
        return Math.Max(0, Math.Min(1, ratio)) * width;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Picks a status colour for a StatusKind.</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    public Brush Ready { get; set; } = Brushes.Gray;
    public Brush Clicking { get; set; } = Brushes.Green;
    public Brush Paused { get; set; } = Brushes.Orange;
    public Brush Disarmed { get; set; } = Brushes.Red;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value?.ToString() switch
    {
        "Clicking" => Clicking,
        "Paused" => Paused,
        "Disarmed" => Disarmed,
        _ => Ready,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// CPS ↔ slider position (0..1000) on a log scale spanning 1–1000 CPS, so low rates stay precise
/// while the top of the track reaches the 1 ms interval.
/// </summary>
public sealed class LogCpsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double cps && cps > 0 ? Math.Log10(Math.Clamp(cps, 1, 1000)) / 3.0 * 1000.0 : 0.0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double pos) return Binding.DoNothing;
        double cps = Math.Pow(10, Math.Clamp(pos, 0, 1000) / 1000.0 * 3.0);
        double step = cps < 20 ? 0.5 : cps < 100 ? 1 : cps < 300 ? 5 : 10;
        return Math.Clamp(Math.Round(cps / step) * step, 1, 1000);
    }
}

/// <summary>Hex string → Color, with optional alpha (0..1) in ConverterParameter. For gradient stops.</summary>
public sealed class HexToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var c = ColorUtil.Parse(value as string, Colors.White);
        if (parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var a))
            c.A = (byte)Math.Round(Math.Clamp(a, 0, 1) * 255);
        return c;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visible when the bound number is above the threshold in ConverterParameter.</summary>
public sealed class AboveToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double threshold = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0;
        return value is double d && d > threshold ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>True when both bound values are the same object (e.g. a list item and the selected item).</summary>
public sealed class SameItemConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values.Length == 2 && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Activation mode → localized label.</summary>
public sealed class ModeTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Loc.T(value?.ToString() == "Hold" ? "S.HoldToClick" : "S.Toggle");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class FileNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && s.Length > 0 ? System.IO.Path.GetFileName(s) : Loc.T("C.NoImage");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
