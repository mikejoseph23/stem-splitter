using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using StemSplitter.App.Theme;
using StemSplitter.ViewModels.Display;

namespace StemSplitter.App.Controls;

/// <summary>
/// A console fader drawn by hand: a printed dB scale, a dark groove with a fill in the strip's color, and a ridged cap
/// with a lit index line. Drag it (Shift for fine moves, a soft detent at 0 dB), click the groove to jump, double-click
/// to reset to 0 dB, scroll, or use the arrow, Page and Home/End keys. The law is <see cref="FaderLaw"/>, the same as
/// the web version's.
/// </summary>
public sealed class FaderControl : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<FaderControl, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<Color> AccentProperty =
        AvaloniaProperty.Register<FaderControl, Color>(nameof(Accent), StemPalette.Ink);

    public static readonly StyledProperty<double> CapHeightProperty =
        AvaloniaProperty.Register<FaderControl, double>(nameof(CapHeight), 34);

    public static readonly StyledProperty<double> CapWidthProperty =
        AvaloniaProperty.Register<FaderControl, double>(nameof(CapWidth), 62);

    public static readonly StyledProperty<double> ScaleFontSizeProperty =
        AvaloniaProperty.Register<FaderControl, double>(nameof(ScaleFontSize), 11);

    /// <summary>The cap's drawn position, 0 to 1. Animated when the value jumps; follows the pointer while dragging.</summary>
    public static readonly StyledProperty<double> DisplayPositionProperty =
        AvaloniaProperty.Register<FaderControl, double>(nameof(DisplayPosition), FaderLaw.DbToPosition(0));

    private static readonly IBrush GrooveBrush = new SolidColorBrush(Color.Parse("#0a0b0d")).ToImmutable();
    private static readonly IPen GrooveHighlight = new Pen(new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)), 1).ToImmutable();
    private static readonly IBrush CapBody = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#6b727b"), 0),
            new GradientStop(Color.Parse("#474d55"), 0.46),
            new GradientStop(Color.Parse("#30353b"), 0.54),
            new GradientStop(Color.Parse("#4a5058"), 1),
        },
    }.ToImmutable();
    private static readonly IPen RidgePen = new Pen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), 1).ToImmutable();
    private static readonly IPen CapTopEdge = new Pen(new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)), 1).ToImmutable();
    private static readonly IPen CapBottomEdge = new Pen(new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)), 1).ToImmutable();
    private static readonly IPen FocusPen = new Pen(new SolidColorBrush(Color.Parse("#a9d2ff")), 2).ToImmutable();
    private static readonly BoxShadows CapShadow = BoxShadows.Parse("0 4 8 0 #99000000, 0 1 2 0 #80000000");
    private static readonly BoxShadows CapShadowLifted = BoxShadows.Parse("0 7 14 0 #A6000000, 0 1 2 0 #80000000");

    private readonly Transitions _jumpTransitions =
    [
        new DoubleTransition { Property = DisplayPositionProperty, Duration = TimeSpan.FromMilliseconds(240), Easing = new CubicEaseOut() },
    ];


    private (double Y, double Pos, double Travel)? _drag;
    private bool _changingFromInput;
    private bool _changedWhileHeld;
    private long _lastPressAt = long.MinValue / 2;
    private Point _lastPressPoint;
    private bool _focusFromKeyboard;
    private FormattedText[]? _scaleText;
    private double _scaleTextSize;

    static FaderControl()
    {
        FocusableProperty.OverrideDefaultValue<FaderControl>(true);
        AffectsRender<FaderControl>(DisplayPositionProperty, AccentProperty, CapHeightProperty, CapWidthProperty, ScaleFontSizeProperty, IsPointerOverProperty, IsFocusedProperty);
        Avalonia.Automation.AutomationProperties.ControlTypeOverrideProperty.OverrideDefaultValue<FaderControl>(Avalonia.Automation.Peers.AutomationControlType.Slider);
    }

    public FaderControl()
    {
        // Double-click resets. ClickCount covers most platforms; the gesture covers the ones that report it only there.
        DoubleTapped += (_, e) =>
        {
            _drag = null;
            Change(0, glide: true);
            e.Handled = true;
        };
    }

    /// <summary>Two presses closer together than this reset the fader (when the platform does not count clicks).</summary>
    public TimeSpan DoubleClickTime { get; set; } = TimeSpan.FromMilliseconds(450);

    /// <summary>Gain in dB, from <see cref="FaderLaw.MinDb"/> to <see cref="FaderLaw.MaxDb"/>.</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The strip's color: the fill and the cap's index line.</summary>
    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public double CapHeight
    {
        get => GetValue(CapHeightProperty);
        set => SetValue(CapHeightProperty, value);
    }

    public double CapWidth
    {
        get => GetValue(CapWidthProperty);
        set => SetValue(CapWidthProperty, value);
    }

    public double ScaleFontSize
    {
        get => GetValue(ScaleFontSizeProperty);
        set => SetValue(ScaleFontSizeProperty, value);
    }

    public double DisplayPosition
    {
        get => GetValue(DisplayPositionProperty);
        set => SetValue(DisplayPositionProperty, value);
    }

    /// <summary>True while the cap is held.</summary>
    public bool IsDragging => _drag is not null;

    private const double ScaleWidth = 34;

    private double Travel => Math.Max(1, Bounds.Height - CapHeight);

    private double YOf(double pos) => CapHeight / 2 + (1 - pos) * Travel;

    private double PosOfY(double y) => Math.Clamp(1 - (y - CapHeight / 2) / Travel, 0, 1);

    private Rect CapRect()
    {
        var trackX = ScaleWidth;
        var trackW = Math.Max(0, Bounds.Width - trackX);
        var capW = Math.Min(CapWidth, trackW);
        var cy = YOf(DisplayPosition);
        return new Rect(trackX + (trackW - capW) / 2, cy - CapHeight / 2, capW, CapHeight);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty)
        {
            var text = Value <= FaderLaw.MinDb ? "Silent" : Format.Db(Value) + " dB";
            Avalonia.Automation.AutomationProperties.SetHelpText(this, text);
            // While the cap is held it follows the pointer and nothing else: a value arriving from outside then (the
            // player echoing an older gain) must not pull it back. It is taken up when the cap is let go.
            if (_drag is not null && !_changingFromInput)
            {
                _changedWhileHeld = true;
                return;
            }
            DisplayPosition = FaderLaw.DbToPosition(Value);
        }
    }

    /// <summary>Sets the value with the cap gliding to it, as a click or a reset does.</summary>
    public void Glide(double db)
    {
        Transitions = _jumpTransitions;
        Value = FaderLaw.Snap(db);
    }

    private void Change(double db, bool glide)
    {
        var v = FaderLaw.Snap(db);
        if (glide) Transitions = _jumpTransitions;
        else Transitions = null;
        if (Math.Abs(v - Value) <= 1e-9) return;
        _changingFromInput = true;
        try { Value = v; }
        finally { _changingFromInput = false; }
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        Focus(NavigationMethod.Pointer);
        _focusFromKeyboard = false;

        // Double-click resets to 0 dB. The press count comes from the platform where it reports one; the fader also
        // times its own presses, so a platform that never reports a count (the headless test platform) still works.
        var p = point.Position;
        var now = Environment.TickCount64;
        var second = e.ClickCount >= 2
            || (now - _lastPressAt < DoubleClickTime.TotalMilliseconds && Math.Abs(p.Y - _lastPressPoint.Y) < 6 && Math.Abs(p.X - _lastPressPoint.X) < 6);
        _lastPressAt = second ? long.MinValue / 2 : now;
        _lastPressPoint = p;
        if (second)
        {
            _drag = null;
            Change(0, glide: true);
            return;
        }

        if (!CapRect().Inflate(new Thickness(0, 2)).Contains(p) && p.X >= ScaleWidth - 6)
        {
            Change(FaderLaw.PositionToDb(PosOfY(p.Y)), glide: true);
        }
        _drag = (p.Y, FaderLaw.DbToPosition(Value), Travel);
        _changedWhileHeld = false;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } drag) return;
        var y = e.GetPosition(this).Y;
        var fine = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var pos = Math.Clamp(drag.Pos - (y - drag.Y) / drag.Travel * (fine ? 0.2 : 1), 0, 1);
        _drag = (y, pos, drag.Travel);
        var db = FaderLaw.PositionToDb(pos);
        if (!fine && Math.Abs(db) < 0.6) db = 0; // a soft detent at unity
        Change(db, glide: false);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag is null) return;
        _drag = null;
        SettleOnValue();
    }

    private void EndDrag(IPointer pointer)
    {
        if (_drag is null) return;
        _drag = null;
        pointer.Capture(null);
        SettleOnValue();
    }

    /// <summary>After a drag: if the value was changed from outside while the cap was held, the cap takes it up now.</summary>
    private void SettleOnValue()
    {
        if (_changedWhileHeld)
        {
            _changedWhileHeld = false;
            Transitions = _jumpTransitions;
            DisplayPosition = FaderLaw.DbToPosition(Value);
        }
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 0.5;
        Change(Value + (e.Delta.Y > 0 ? step : -step), glide: false);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var fine = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1;
        double? next = e.Key switch
        {
            Key.Up => Value + fine,
            Key.Down => Value - fine,
            Key.PageUp => Value + 6,
            Key.PageDown => Value - 6,
            Key.Home => 0,
            Key.End => FaderLaw.MinDb,
            _ => null,
        };
        if (next is null) return;
        _focusFromKeyboard = true;
        Change(next.Value, glide: e.Key is Key.Home or Key.End or Key.PageUp or Key.PageDown);
        e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _focusFromKeyboard = e.NavigationMethod == NavigationMethod.Tab;
    }

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= CapHeight) return;

        DrawScale(ctx);

        var trackX = ScaleWidth;
        var cx = trackX + (w - trackX) / 2;
        var top = CapHeight / 2;
        var bottom = h - CapHeight / 2;
        var pos = Math.Clamp(DisplayPosition, 0, 1);
        var capY = YOf(pos);

        // Groove: a slot cut into the panel.
        var groove = new Rect(cx - 3, top, 6, bottom - top);
        ctx.DrawRectangle(GrooveBrush, null, new RoundedRect(groove, 3));
        ctx.DrawLine(GrooveHighlight, new Point(groove.Left + 0.5, groove.Bottom + 1), new Point(groove.Right - 0.5, groove.Bottom + 1));

        // Fill below the cap, in the strip's color.
        if (capY < bottom)
        {
            var fill = new Rect(groove.X, capY, groove.Width, bottom - capY);
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(StemPalette.WithAlpha(Accent, 0.22), 0),
                    new GradientStop(StemPalette.WithAlpha(Accent, 0.72), 1),
                },
            };
            ctx.DrawRectangle(brush, null, new RoundedRect(fill, 3));
        }

        // The cap: lifted shadow while held, brighter on hover.
        var cap = CapRect();
        var lifted = IsDragging;
        ctx.DrawRectangle(CapBody, null, new RoundedRect(cap, 6), lifted ? CapShadowLifted : CapShadow);
        if (lifted || IsPointerOver)
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(lifted ? 36 : 20), 255, 255, 255)), null, new RoundedRect(cap, 6));
        }
        ctx.DrawLine(CapTopEdge, new Point(cap.Left + 4, cap.Top + 0.5), new Point(cap.Right - 4, cap.Top + 0.5));
        ctx.DrawLine(CapBottomEdge, new Point(cap.Left + 4, cap.Bottom - 0.5), new Point(cap.Right - 4, cap.Bottom - 0.5));

        // Ridges: three grip lines near each edge.
        for (var i = 0; i < 3; i++)
        {
            var yTop = cap.Top + 4.5 + i * 3;
            var yBot = cap.Bottom - 4.5 - i * 3;
            ctx.DrawLine(RidgePen, new Point(cap.Left + 5, yTop), new Point(cap.Right - 5, yTop));
            ctx.DrawLine(RidgePen, new Point(cap.Left + 5, yBot), new Point(cap.Right - 5, yBot));
        }

        // The index line, lit in the strip's color with a soft glow.
        var line = new Rect(cap.Left + 7, cap.Center.Y - 1.5, cap.Width - 14, 3);
        ctx.DrawRectangle(new SolidColorBrush(StemPalette.WithAlpha(Accent, 0.28)), null, new RoundedRect(line.Inflate(new Thickness(2, 3)), 4));
        ctx.DrawRectangle(new SolidColorBrush(StemPalette.Mix(Accent, Colors.White, 0.2)), null, new RoundedRect(line, 1.5));

        if (IsFocused && _focusFromKeyboard)
        {
            ctx.DrawRectangle(null, FocusPen, new RoundedRect(cap.Inflate(3), 8));
        }
    }

    private FormattedText[] EnsureScaleText()
    {
        var scale = FaderLaw.Scale;
        if (_scaleText is null || Math.Abs(_scaleTextSize - ScaleFontSize) > 0.01)
        {
            _scaleTextSize = ScaleFontSize;
            var face = new Typeface(this.TryFindResource("GearFont", out var f) && f is FontFamily ff ? ff : FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
            _scaleText = scale.Select(s => new FormattedText(
                s.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, ScaleFontSize,
                new SolidColorBrush(s.Db == 0 ? Color.Parse("#b6b4ae") : Color.Parse("#6a6f76")))).ToArray();
        }
        return _scaleText;
    }

    private void DrawScale(DrawingContext ctx)
    {
        var scale = FaderLaw.Scale;
        var labels = EnsureScaleText();
        foreach (var (i, y, _) in ScaleLayout())
        {
            var text = labels[i];
            ctx.DrawText(text, new Point(ScaleWidth - 12 - text.Width, y - text.Height / 2));
            var tickPen = scale[i].Db == 0 ? ZeroTick : Tick;
            ctx.DrawLine(tickPen, new Point(ScaleWidth - 9, Math.Round(y) + 0.5), new Point(ScaleWidth - 3, Math.Round(y) + 0.5));
        }
    }

    /// <summary>
    /// The scale marks that are printed, top to bottom, as an index into <see cref="FaderLaw.Scale"/> and a y. A label that
    /// would touch the one above, or the 0 dB one, is left out, so a short fader on a laptop still reads cleanly; 0 dB
    /// always prints.
    /// </summary>
    public IReadOnlyList<(int Index, double Y, double Height)> ScaleLayout()
    {
        var scale = FaderLaw.Scale;
        var result = new List<(int, double, double)>();
        var labels = EnsureScaleText();
        var lastY = double.NegativeInfinity;
        var zeroY = YOf(FaderLaw.DbToPosition(0));
        for (var i = 0; i < scale.Count; i++)
        {
            var y = YOf(FaderLaw.DbToPosition(scale[i].Db));
            var h = labels[i].Height;
            var nextY = i + 1 < scale.Count ? YOf(FaderLaw.DbToPosition(scale[i + 1].Db)) : double.PositiveInfinity;
            var crowded = y - lastY < h + 2 || (scale[i].Db != 0 && Math.Abs(y - zeroY) < h + 2)
                || (i + 1 == scale.Count - 1 && nextY - y < h + 2);
            if (scale[i].Db != 0 && crowded) continue;
            lastY = y;
            result.Add((i, y, h));
        }
        return result;
    }

    private static readonly IPen Tick = new Pen(new SolidColorBrush(Color.Parse("#585d63")), 1).ToImmutable();
    private static readonly IPen ZeroTick = new Pen(new SolidColorBrush(Color.Parse("#b6b4ae")), 1).ToImmutable();
}
