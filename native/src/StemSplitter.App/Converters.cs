using System.Globalization;
using Avalonia.Data.Converters;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>
/// Maps a <see cref="StatusKind"/> to the status lamp's style classes. The parameter names the class: a color
/// (<c>amber</c>, <c>green</c>, <c>red</c>, <c>tally</c>) or a pulse speed (<c>slow</c>, <c>quick</c>, <c>fast</c>).
/// </summary>
public sealed class StatusLampConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not StatusKind kind) return false;
        return (parameter as string) switch
        {
            "amber" => kind is StatusKind.Busy or StatusKind.Loading or StatusKind.Splitting or StatusKind.Buffering,
            "green" => kind is StatusKind.Separating or StatusKind.Done,
            "red" => kind is StatusKind.Error,
            "tally" => kind is StatusKind.Live,
            "slow" => kind is StatusKind.Separating or StatusKind.Splitting or StatusKind.Live,
            "quick" => kind is StatusKind.Busy or StatusKind.Loading,
            "fast" => kind is StatusKind.Buffering,
            _ => false,
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Turns 0..1 into a width fraction of the parameter's pixel width ("380").</summary>
public sealed class FractionToWidthConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var full = double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? w : 100;
        return value is double d ? Math.Clamp(d, 0, 1) * full : 0.0;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Shared converter instances for XAML.</summary>
public static class Conv
{
    public static StatusLampConverter Lamp { get; } = new();
    public static FractionToWidthConverter Fraction { get; } = new();
}
