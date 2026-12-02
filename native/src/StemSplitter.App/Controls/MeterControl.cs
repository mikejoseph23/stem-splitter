using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using StemSplitter.App.Theme;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Display;

namespace StemSplitter.App.Controls;

/// <summary>
/// An LED segment meter. The UI thread hands it the latest peak once a frame (<see cref="Push"/>); attack, release and
/// peak hold are computed there from the clock, and the control redraws only when a lit segment or the peak marker would
/// move, and not at all once it is silent and settled. Segments follow the fader law, so the fader's printed scale reads
/// on the meter beside it. Colors as the web version: the stem color, a hot tint above -6 dB, red at 0 dBFS.
/// </summary>
/// <remarks>
/// It is an ordinary control, not a composition custom visual. The earlier custom visual asked the compositor for an
/// animation frame every frame and cost 50 percent of the Mac Studio's GPU for six meters (the same window with the
/// meters removed: 6 percent), whether or not anything changed; as a plain control it costs a few percent.
/// </remarks>
public sealed class MeterControl : Control
{
    public static readonly StyledProperty<IMeterSource?> SourceProperty =
        AvaloniaProperty.Register<MeterControl, IMeterSource?>(nameof(Source));

    public static readonly StyledProperty<Color> AccentProperty =
        AvaloniaProperty.Register<MeterControl, Color>(nameof(Accent), StemPalette.Ink);

    private const double Floor = -60;
    private const double ReleaseDbPerSecond = 28;
    private const double PeakFallDbPerSecond = 20;
    private const double PeakHoldSeconds = 1.3;
    private const double MinSecondsBetweenUpdates = 1.0 / 30 - 0.004;
    private const double Pitch = 6;
    private const double Seg = 4;

    private static readonly IImmutableBrush OverOn = new ImmutableSolidColorBrush(Color.Parse("#ff5b4f"));
    private static readonly IImmutableBrush OverOff = new ImmutableSolidColorBrush(Color.FromArgb(34, 255, 107, 94));

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private IImmutableBrush _on = new ImmutableSolidColorBrush(StemPalette.Ink);
    private IImmutableBrush _hot = new ImmutableSolidColorBrush(Colors.White);
    private IImmutableBrush _off = new ImmutableSolidColorBrush(StemPalette.WithAlpha(StemPalette.Ink, 0.11));
    private TopLevel? _topLevel;
    private bool _looping;
    private double _target = double.NegativeInfinity;
    private double _db = double.NegativeInfinity;
    private double _peak = double.NegativeInfinity;
    private double _peakAt;
    private double _last;
    private int _lit = -1, _peakSeg = -2; // what was last drawn

    static MeterControl()
    {
        AccentProperty.Changed.AddClassHandler<MeterControl>((m, _) => m.RestyleAndRedraw());
    }

    /// <summary>What to read each frame.</summary>
    public IMeterSource? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>The segment color.</summary>
    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RestyleAndRedraw();
        _topLevel = TopLevel.GetTopLevel(this);
        _looping = true;
        _topLevel?.RequestAnimationFrame(OnFrame);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _looping = false;
        _topLevel = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) InvalidateVisual();
    }

    private void RestyleAndRedraw()
    {
        _on = new ImmutableSolidColorBrush(Accent);
        _hot = new ImmutableSolidColorBrush(StemPalette.Mix(Accent, Colors.White, 0.55));
        _off = new ImmutableSolidColorBrush(StemPalette.WithAlpha(Accent, 0.11));
        InvalidateVisual();
    }

    /// <summary>Reads the source's level and moves the meter on by the time since the last call (also called every frame).</summary>
    public void Push()
    {
        var peak = Source?.Level ?? 0;
        _target = peak > 0 ? 20 * Math.Log10(peak) : double.NegativeInfinity;
        var now = _clock.Elapsed.TotalSeconds;
        var dt = _last == 0 ? 0 : Math.Min(0.1, now - _last);
        _last = now;

        // A silent meter that has settled has nothing to redraw.
        if (_target <= Floor && _db <= Floor && _peak <= Floor) return;

        if (_target >= _db) _db = _target; // instant attack
        else _db = Math.Max(_target, _db - ReleaseDbPerSecond * dt);
        if (_db >= _peak) { _peak = _db; _peakAt = now; }
        else if (now - _peakAt > PeakHoldSeconds) _peak = Math.Max(_db, _peak - PeakFallDbPerSecond * dt);

        var n = Segments(Bounds.Height);
        if (Lit(n) != _lit || PeakSegment(n) != _peakSeg) InvalidateVisual();
    }

    private void OnFrame(TimeSpan _)
    {
        if (!_looping) return;
        // 30 updates a second is plenty for a meter, and every redraw repaints the recessed well and the bay under it.
        if (_clock.Elapsed.TotalSeconds - _last >= MinSecondsBetweenUpdates) Push();
        _topLevel?.RequestAnimationFrame(OnFrame);
    }

    private static int Segments(double h) => Math.Max(8, (int)Math.Floor((h + (Pitch - Seg)) / Pitch));

    private int Lit(int n) => (int)Math.Round(Frac(_db) * n);

    private int PeakSegment(int n) => _peak > Floor ? Math.Clamp((int)Math.Round(Frac(_peak) * n) - 1, 0, n - 1) : -1;

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        var n = Segments(h);
        var lit = Lit(n);
        var peakSeg = PeakSegment(n);
        _lit = lit;
        _peakSeg = peakSeg;

        var used = n * Pitch - (Pitch - Seg);
        var y0 = h - (h - used) / 2;
        for (var i = 0; i < n; i++)
        {
            var segDb = FaderLaw.PositionToDb((i + 0.5) / n);
            var over = segDb > -0.5; // the 0 dBFS lamp and the headroom above it
            var on = i < lit || i == peakSeg;
            var brush = !on ? (over ? OverOff : _off) : over ? OverOn : segDb > -6 ? _hot : _on;
            ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(0, y0 - (i + 1) * Pitch + (Pitch - Seg), w, Seg), 1));
        }
    }

    private static double Frac(double db) => db > Floor ? FaderLaw.DbToPosition(Math.Min(FaderLaw.MaxDb, db)) : 0;
}
