using Avalonia.Controls;
using Avalonia.Media;
using StemSplitter.App.Theme;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

/// <summary>A stem's channel strip. Its color comes from the stem name; everything else is bound.</summary>
public sealed partial class StripView : UserControl
{
    private StripViewModel? _vm;

    public StripView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
            _vm = DataContext as StripViewModel;
            if (_vm is null) return;
            var color = StemPalette.For(_vm.Name, _vm.Index);
            StripColors.Apply(this, color, Fader, Meter);
            _glow = new DropShadowEffect { BlurRadius = 14, OffsetX = 0, OffsetY = 0, Color = color, Opacity = 0.7 };
            _vm.PropertyChanged += OnVmChanged;
            UpdateGlow();
        };
    }

    private DropShadowEffect? _glow;

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StripViewModel.IsMuted)) UpdateGlow();
    }

    /// <summary>The scribble strip's name glows in the stem's color, and goes dark when the stem is muted.</summary>
    private void UpdateGlow() => NameText.Effect = _vm is { IsMuted: false } ? _glow : null;
}

/// <summary>Puts a strip's color, and the tints made from it, into the strip's resources.</summary>
internal static class StripColors
{
    private static readonly Color Lcd = Color.Parse("#101215");

    /// <summary>A dark LCD with diagonal hatching: the strip is switched off.</summary>
    private static readonly IBrush MutedHatch = new LinearGradientBrush
    {
        StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Absolute),
        EndPoint = new Avalonia.RelativePoint(6, 6, Avalonia.RelativeUnit.Absolute),
        SpreadMethod = GradientSpreadMethod.Repeat,
        GradientStops =
        {
            new GradientStop(Color.Parse("#1B1D21"), 0), new GradientStop(Color.Parse("#1B1D21"), 0.5),
            new GradientStop(Color.Parse("#121417"), 0.5), new GradientStop(Color.Parse("#121417"), 1),
        },
    }.ToImmutable();

    public static void Apply(Control strip, Color stem, Controls.FaderControl? fader, Controls.MeterControl? meter)
    {
        var r = strip.Resources;
        r["StemColor"] = stem;
        r["StemScribble"] = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(StemPalette.Mix(StemPalette.Mix(stem, Lcd, 0.83), Colors.White, 0.05), 0),
                new GradientStop(StemPalette.Mix(stem, Lcd, 0.83), 0.45),
                new GradientStop(StemPalette.Mix(stem, Lcd, 0.86), 1),
            },
        };
        r["StemScribbleEdge"] = new SolidColorBrush(StemPalette.WithAlpha(stem, 0.4));
        r["StemNameBrush"] = new SolidColorBrush(StemPalette.Mix(stem, Colors.White, 0.48));
        r["StemKeyText"] = new SolidColorBrush(StemPalette.Mix(stem, Colors.White, 0.3));
        r["StemKeyFace"] = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
            GradientStops = { new GradientStop(StemPalette.Mix(stem, Colors.White, 0.18), 0), new GradientStop(stem, 1) },
        };
        r["StemKeyEdge"] = new SolidColorBrush(StemPalette.Mix(stem, Colors.White, 0.3));
        r["StemKeyGlow"] = BoxShadows.Parse(
            $"inset 0 1 0 0 #80FFFFFF, 0 3 0 0 {Hex(StemPalette.Mix(stem, Colors.Black, 0.65))}, 0 0 22 0 {Hex(StemPalette.WithAlpha(stem, 0.55))}");
        r["MutedScribble"] = MutedHatch;
        if (fader is not null) fader.Accent = stem;
        if (meter is not null) meter.Accent = stem;
    }

    private static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
