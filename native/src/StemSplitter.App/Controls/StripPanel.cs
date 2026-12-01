using Avalonia;
using Avalonia.Controls;

namespace StemSplitter.App.Controls;

/// <summary>
/// Lays channel strips out like a console: equal widths, as wide as the room allows between a minimum and a maximum,
/// centered when there is room to spare. Works for any number of strips.
/// </summary>
public sealed class StripPanel : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<StripPanel, double>(nameof(MinItemWidth), 116);

    public static readonly StyledProperty<double> MaxItemWidthProperty =
        AvaloniaProperty.Register<StripPanel, double>(nameof(MaxItemWidth), 214);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<StripPanel, double>(nameof(Spacing), 14);

    static StripPanel()
    {
        AffectsMeasure<StripPanel>(MinItemWidthProperty, MaxItemWidthProperty, SpacingProperty);
    }

    public double MinItemWidth { get => GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public double MaxItemWidth { get => GetValue(MaxItemWidthProperty); set => SetValue(MaxItemWidthProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    private double ItemWidth(double available, int n)
    {
        if (n == 0) return 0;
        var each = double.IsInfinity(available) ? MaxItemWidth : (available - Spacing * (n - 1)) / n;
        return Math.Clamp(each, MinItemWidth, MaxItemWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var n = Children.Count;
        var width = ItemWidth(availableSize.Width, n);
        double height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        var total = n == 0 ? 0 : width * n + Spacing * (n - 1);
        return new Size(total, double.IsInfinity(availableSize.Height) ? height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var n = Children.Count;
        var width = ItemWidth(finalSize.Width, n);
        var total = n == 0 ? 0 : width * n + Spacing * (n - 1);
        var x = Math.Max(0, (finalSize.Width - total) / 2);
        foreach (var child in Children)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + Spacing;
        }
        return finalSize;
    }
}
