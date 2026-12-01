using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace StemSplitter.App.Controls;

/// <summary>
/// A line icon drawn from path data on a 24-unit grid (the web version's SVG icons), stroked in the inherited
/// foreground color with round caps, or filled when <see cref="Filled"/> is set.
/// </summary>
public sealed class StrokeIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<StrokeIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<StrokeIcon, double>(nameof(StrokeThickness), 1.8);

    public static readonly StyledProperty<bool> FilledProperty =
        AvaloniaProperty.Register<StrokeIcon, bool>(nameof(Filled));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<StrokeIcon>();

    static StrokeIcon()
    {
        AffectsRender<StrokeIcon>(DataProperty, StrokeThicknessProperty, FilledProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<StrokeIcon>(20);
        HeightProperty.OverrideDefaultValue<StrokeIcon>(20);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public bool Filled { get => GetValue(FilledProperty); set => SetValue(FilledProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        if (Data is null || Bounds.Width <= 0) return;
        var s = Math.Min(Bounds.Width, Bounds.Height) / 24;
        var brush = Foreground ?? Brushes.White;
        using (ctx.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation((Bounds.Width - 24 * s) / 2, (Bounds.Height - 24 * s) / 2)))
        {
            if (Filled) ctx.DrawGeometry(brush, null, Data);
            else ctx.DrawGeometry(null, new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Data);
        }
    }
}
