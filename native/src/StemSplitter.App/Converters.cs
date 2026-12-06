using System.Globalization;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using StemSplitter.App.Theme;
using StemSplitter.Core.Platform;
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

/// <summary>Looks up an application resource by its key (a view model names a line icon, the view draws it).</summary>
public sealed class ResourceKeyConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Avalonia.Application.Current is { } app && app.TryFindResource(key, out var found) ? found : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>An app's icon (premultiplied BGRA pixels from the platform) as a bitmap; null stays null.</summary>
public sealed class AppIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is AppIcon icon ? ToBitmap(icon) : null;

    public static Bitmap ToBitmap(AppIcon icon)
    {
        // The bitmap copies the pixels; they are pinned only while it does.
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(icon.Bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pin.AddrOfPinnedObject(), new PixelSize(icon.Width, icon.Height), new Vector(96, 96), icon.Width * 4);
        }
        finally
        {
            pin.Free();
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A stem in the Export sheet as the brush of its strip's color.</summary>
public sealed class StemBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ExportStemChoice stem ? new SolidColorBrush(StemPalette.For(stem.Name, stem.Index)) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Shared converter instances for XAML.</summary>
public static class Conv
{
    public static AppIconConverter AppIcon { get; } = new();
    public static StemBrushConverter StemBrush { get; } = new();
    public static StatusLampConverter Lamp { get; } = new();
    public static FractionToWidthConverter Fraction { get; } = new();
    public static ResourceKeyConverter Resource { get; } = new();
}
