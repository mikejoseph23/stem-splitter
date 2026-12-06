using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using StemSplitter.App.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Controls;

/// <summary>
/// The seek bar: the mix's waveform peaks, with the separated regions shown over it. Regions still separating are dim
/// and hatched, separated ones are bright, played ones are full ink; a ribbon underneath shows every chunk. The bar
/// geometry and the hatch are built once per track and size and reused on every frame; only the playhead, the clip
/// regions and the ribbon change. Click or drag to seek; the hover readout says when a spot is not separated yet.
/// The A/B loop shows as a tinted band with an edge at each end: Shift-drag across the bar to set it, drag an edge to
/// move it. Edges snap to the beat grid while they are dragged (the core's rule, through <see cref="BeatGuide"/>) unless
/// the bypass key is held (<see cref="SnapBypass"/>). Where the grid is trusted, short notches in the strip above the
/// ribbon mark groups of bars (or beats, when there is room); their geometry is cached like the bars'.
/// </summary>
public sealed class WaveformControl : Control
{
    public static readonly StyledProperty<PeaksData?> PeaksProperty =
        AvaloniaProperty.Register<WaveformControl, PeaksData?>(nameof(Peaks));

    public static readonly StyledProperty<IReadOnlyList<bool>?> ChunksReadyProperty =
        AvaloniaProperty.Register<WaveformControl, IReadOnlyList<bool>?>(nameof(ChunksReady));

    public static readonly StyledProperty<double> ChunkSecondsProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(ChunkSeconds), 10);

    public static readonly StyledProperty<double> DurationProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(Duration));

    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(Position));

    public static readonly StyledProperty<bool> IsBufferingProperty =
        AvaloniaProperty.Register<WaveformControl, bool>(nameof(IsBuffering));

    public static readonly StyledProperty<bool> HasLoopProperty =
        AvaloniaProperty.Register<WaveformControl, bool>(nameof(HasLoop));

    public static readonly StyledProperty<bool> IsLoopOnProperty =
        AvaloniaProperty.Register<WaveformControl, bool>(nameof(IsLoopOn));

    public static readonly StyledProperty<double> LoopStartProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(LoopStart));

    public static readonly StyledProperty<double> LoopEndProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(LoopEnd));

    public static readonly StyledProperty<BeatGuide?> GridProperty =
        AvaloniaProperty.Register<WaveformControl, BeatGuide?>(nameof(Grid));

    public static readonly StyledProperty<LoopSnap> SnapModeProperty =
        AvaloniaProperty.Register<WaveformControl, LoopSnap>(nameof(SnapMode), LoopSnap.Beat);

    private static readonly Color Ink = Color.Parse("#ece7dd");
    private static readonly IBrush Played = new SolidColorBrush(Ink).ToImmutable();
    private static readonly IBrush Unplayed = new SolidColorBrush(Color.FromArgb(110, 236, 231, 221)).ToImmutable();
    private static readonly IBrush Pending = new SolidColorBrush(Color.FromArgb(34, 236, 231, 221)).ToImmutable();
    private static readonly IPen HatchPen = new Pen(new SolidColorBrush(Color.FromArgb(20, 236, 231, 221)), 2).ToImmutable();
    private static readonly IBrush RibbonOn = new SolidColorBrush(Color.Parse("#8fdcae")).ToImmutable();
    private static readonly IBrush RibbonOff = new SolidColorBrush(Color.Parse("#2b3036")).ToImmutable();
    private static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#f2c65c")).ToImmutable();
    private static readonly IBrush HoverBack = new SolidColorBrush(Color.FromArgb(224, 10, 11, 13)).ToImmutable();
    private static readonly IBrush LoopBand = new SolidColorBrush(Color.FromArgb(40, 169, 210, 255)).ToImmutable();
    private static readonly IBrush LoopBandOff = new SolidColorBrush(Color.FromArgb(16, 169, 210, 255)).ToImmutable();
    private static readonly IBrush LoopEdge = new SolidColorBrush(Color.Parse("#a9d2ff")).ToImmutable();
    private static readonly IBrush LoopEdgeOff = new SolidColorBrush(Color.FromArgb(110, 169, 210, 255)).ToImmutable();
    private static readonly IBrush MarkMinor = new SolidColorBrush(Color.FromArgb(70, 236, 231, 221)).ToImmutable();
    private static readonly IBrush MarkMajor = new SolidColorBrush(Color.FromArgb(150, 236, 231, 221)).ToImmutable();

    private StreamGeometry? _bars;
    private StreamGeometry? _hatch;
    private Size _builtFor;
    private PeaksData? _builtFrom;
    private double? _scrub;
    private double? _hover;
    private TopLevel? _pulseHost;
    private LoopDrag? _loopDrag;   // a Shift-drag, or an edge being moved
    private bool _free;            // the bypass key is held: edges follow the pointer
    private StreamGeometry? _minorMarks;
    private StreamGeometry? _majorMarks;
    private (Size Size, BeatGuide? Grid, double Duration) _marksFor;

    /// <summary>A loop being set by hand, in seconds as the pointer put it.</summary>
    /// <param name="From">The end that stays put: the edge not being dragged, or where a Shift-drag began.</param>
    /// <param name="To">The end that follows the pointer.</param>
    /// <param name="FromFixed">An existing edge stays where it is (an edge drag); a Shift-drag snaps both ends.</param>
    /// <param name="MovingStart">An edge drag of the loop's start (so the request names the start when it does not cross the end).</param>
    private readonly record struct LoopDrag(double From, double To, bool FromFixed, bool MovingStart);

    private const double EdgeGrab = 6;

    static WaveformControl()
    {
        AffectsRender<WaveformControl>(PeaksProperty, ChunksReadyProperty, ChunkSecondsProperty, DurationProperty, PositionProperty, IsBufferingProperty,
            HasLoopProperty, IsLoopOnProperty, LoopStartProperty, LoopEndProperty, GridProperty, SnapModeProperty);
        FocusableProperty.OverrideDefaultValue<WaveformControl>(true);
        CursorProperty.OverrideDefaultValue<WaveformControl>(new Cursor(StandardCursorType.Hand));
    }

    public PeaksData? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public IReadOnlyList<bool>? ChunksReady { get => GetValue(ChunksReadyProperty); set => SetValue(ChunksReadyProperty, value); }
    public double ChunkSeconds { get => GetValue(ChunkSecondsProperty); set => SetValue(ChunkSecondsProperty, value); }
    public double Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public double Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public bool IsBuffering { get => GetValue(IsBufferingProperty); set => SetValue(IsBufferingProperty, value); }
    public bool HasLoop { get => GetValue(HasLoopProperty); set => SetValue(HasLoopProperty, value); }
    public bool IsLoopOn { get => GetValue(IsLoopOnProperty); set => SetValue(IsLoopOnProperty, value); }
    public double LoopStart { get => GetValue(LoopStartProperty); set => SetValue(LoopStartProperty, value); }
    public double LoopEnd { get => GetValue(LoopEndProperty); set => SetValue(LoopEndProperty, value); }

    /// <summary>The open track's beat grid: the marks, and where loop edges snap. Null draws and snaps nothing (as 2.0.1).</summary>
    public BeatGuide? Grid { get => GetValue(GridProperty); set => SetValue(GridProperty, value); }

    /// <summary>What dragged loop edges snap to (the <c>loop.snap</c> setting).</summary>
    public LoopSnap SnapMode { get => GetValue(SnapModeProperty); set => SetValue(SnapModeProperty, value); }

    /// <summary>Raised with a time in seconds when the user clicks or finishes dragging.</summary>
    public event EventHandler<double>? SeekRequested;

    /// <summary>Raised with a loop when the user finishes a Shift-drag or moves a loop edge (the player snaps it as asked).</summary>
    public event EventHandler<LoopRequest>? LoopRequested;

    /// <summary>How many times the bar geometry has been built (tests: only on load and resize).</summary>
    public int GeometryBuilds { get; private set; }

    /// <summary>How many times the grid marks have been built (tests: only on a new grid, a resize or a new duration).</summary>
    public int MarkBuilds { get; private set; }

    /// <summary>The marks drawn now (tests).</summary>
    public IReadOnlyList<GridMark> DrawnMarks { get; private set; } = [];

    private const double Bar = 3;
    private const double RibbonH = 5;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsBufferingProperty) StartPulse();
    }

    // ------------------------------------------------------------------ input

    private double TimeAt(double x) => Bounds.Width <= 0 ? 0 : Math.Clamp(x / Bounds.Width, 0, 1) * Duration;

    private double XAt(double t) => Duration <= 0 ? 0 : Math.Clamp(t / Duration, 0, 1) * Bounds.Width;

    private static bool IsFree(KeyModifiers m) =>
        SnapBypass.IsHeld(PlatformWording.Current, m.HasFlag(KeyModifiers.Alt), m.HasFlag(KeyModifiers.Control));

    /// <summary>Where a dragged edge shows: on the grid as the snap mode says, or at the pointer with the bypass key.</summary>
    private double Snapped(double t) => _free || Grid is not { HasGrid: true } g ? t : g.Snap(t, SnapMode);

    /// <summary>The loop as it shows while being set: the fixed end where it is, the moving end (and a Shift-drag's first end) snapped.</summary>
    private (double Start, double End, double Moving) Shown(LoopDrag drag)
    {
        var a = drag.FromFixed ? drag.From : Snapped(drag.From);
        var b = Snapped(drag.To);
        return (Math.Min(a, b), Math.Max(a, b), b);
    }

    /// <summary>What a finished drag asks for: the ends that moved snap; an edge drag that crossed the other end names both.</summary>
    private LoopRequest RequestFor(LoopDrag drag)
    {
        double start = Math.Min(drag.From, drag.To), end = Math.Max(drag.From, drag.To);
        if (!drag.FromFixed) return new LoopRequest(start, end, true, true, _free);
        var crossed = drag.MovingStart ? drag.To > drag.From : drag.To < drag.From;
        if (crossed) return new LoopRequest(start, end, true, true, _free);
        return drag.MovingStart ? new LoopRequest(start, end, true, false, _free) : new LoopRequest(start, end, false, true, _free);
    }

    /// <summary>The loop edge under <paramref name="x"/>: the other end, which stays put while it is dragged; or null.</summary>
    private double? FixedEndForEdgeAt(double x)
    {
        if (!HasLoop) return null;
        if (Math.Abs(x - XAt(LoopEnd)) <= EdgeGrab) return LoopStart;
        if (Math.Abs(x - XAt(LoopStart)) <= EdgeGrab) return LoopEnd;
        return null;
    }

    /// <summary>True when the edge under <paramref name="x"/> is the loop's start (checked after the end, as <see cref="FixedEndForEdgeAt"/> does).</summary>
    private bool IsStartEdgeAt(double x) => HasLoop && Math.Abs(x - XAt(LoopEnd)) > EdgeGrab && Math.Abs(x - XAt(LoopStart)) <= EdgeGrab;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var x = e.GetPosition(this).X;
        var t = TimeAt(x);
        _free = IsFree(e.KeyModifiers);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _loopDrag = new LoopDrag(t, t, false, false);
        else if (FixedEndForEdgeAt(x) is { } other) _loopDrag = new LoopDrag(other, t, true, IsStartEdgeAt(x));
        else _scrub = t;
        _hover = t;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Duration <= 0) return;
        var x = e.GetPosition(this).X;
        var t = TimeAt(x);
        _hover = t;
        _free = IsFree(e.KeyModifiers);
        if (_scrub is not null) _scrub = t;
        if (_loopDrag is { } drag) _loopDrag = drag with { To = t };
        Cursor = _loopDrag is not null || (_scrub is null && FixedEndForEdgeAt(x) is not null) ? new Cursor(StandardCursorType.SizeWestEast) : null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_loopDrag is { } drag)
        {
            _loopDrag = null;
            e.Pointer.Capture(null);
            _free = IsFree(e.KeyModifiers);
            // A Shift-click that did not move is a seek; a drag of a few pixels or more is a loop.
            if (Math.Abs(XAt(drag.To) - XAt(drag.From)) >= 3) LoopRequested?.Invoke(this, RequestFor(drag));
            else SeekRequested?.Invoke(this, drag.To);
            InvalidateVisual();
            return;
        }
        if (_scrub is not { } t) return;
        _scrub = null;
        e.Pointer.Capture(null);
        SeekRequested?.Invoke(this, t);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_scrub is null) { _hover = null; InvalidateVisual(); }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _scrub = null;
        _loopDrag = null;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ geometry cache

    private (double Top, double Bottom, double RibbonY) Layout(double h)
    {
        var ribbonY = h - RibbonH - 7;
        return (12, ribbonY - 9, ribbonY);
    }

    private void EnsureGeometry()
    {
        var size = Bounds.Size;
        if (_bars is not null && _builtFor == size && ReferenceEquals(_builtFrom, Peaks)) return;
        _builtFor = size;
        _builtFrom = Peaks;
        GeometryBuilds++;

        var (top, bottom, _) = Layout(size.Height);
        var mid = (top + bottom) / 2;
        var amp = (bottom - top) / 2;
        var cols = Math.Max(1, (int)(size.Width / Bar));
        var (lo, hi) = Columns(cols);

        var bars = new StreamGeometry();
        using (var g = bars.Open())
        {
            for (var c = 0; c < cols; c++)
            {
                var y = mid - hi[c] * amp;
                var hgt = Math.Max(1.5, (hi[c] - lo[c]) * amp);
                var x = c * Bar;
                g.BeginFigure(new Point(x, y), true);
                g.LineTo(new Point(x + Bar - 1, y));
                g.LineTo(new Point(x + Bar - 1, y + hgt));
                g.LineTo(new Point(x, y + hgt));
                g.EndFigure(true);
            }
        }
        _bars = bars;

        var hatch = new StreamGeometry();
        using (var g = hatch.Open())
        {
            for (var x = -size.Height; x < size.Width + size.Height; x += 8)
            {
                g.BeginFigure(new Point(x, size.Height), false);
                g.LineTo(new Point(x + size.Height, 0));
                g.EndFigure(false);
            }
        }
        _hatch = hatch;
    }

    private (float[] Lo, float[] Hi) Columns(int cols)
    {
        var lo = new float[cols];
        var hi = new float[cols];
        if (Peaks is not { } p || p.Max.Count == 0)
        {
            Array.Fill(lo, -0.03f);
            Array.Fill(hi, 0.03f);
            return (lo, hi);
        }
        var n = p.Max.Count;
        var loudest = 0.001f;
        for (var c = 0; c < cols; c++)
        {
            var a = (int)((long)c * n / cols);
            var b = Math.Max(a + 1, (int)((long)(c + 1) * n / cols));
            float mn = 0, mx = 0;
            for (var i = a; i < b && i < n; i++)
            {
                mn = Math.Min(mn, p.Min[i]);
                mx = Math.Max(mx, p.Max[i]);
            }
            lo[c] = mn;
            hi[c] = mx;
            loudest = Math.Max(loudest, Math.Max(mx, -mn));
        }
        var k = 0.96f / loudest;
        for (var c = 0; c < cols; c++) { lo[c] *= k; hi[c] *= k; }
        return (lo, hi);
    }

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0 || Duration <= 0) return;
        ctx.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h)); // the whole bar takes the pointer, not only the drawn bars
        EnsureGeometry();
        // The whole bar takes clicks, not only the pixels a bar is drawn on (the gaps between bars would miss).
        ctx.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));

        var ready = ChunksReady ?? [];
        var chunkSec = ChunkSeconds > 0 ? ChunkSeconds : 10;
        var pos = _scrub ?? Position;
        var (top, bottom, ribbonY) = Layout(h);
        double XOf(double t) => Math.Clamp(t / Duration * w, 0, w);

        // The loop band sits under the bars. A restored loop (turned off) shows dim until R turns it on.
        var shown = _loopDrag is { } drag ? Shown(drag) : ((double Start, double End, double Moving)?)null;
        var loop = shown is { } sh ? (sh.Start, sh.End, true)
            : HasLoop ? (LoopStart, LoopEnd, IsLoopOn) : ((double, double, bool)?)null;
        if (loop is var (ls, le, lon))
        {
            var lx0 = XOf(ls);
            var lx1 = Math.Max(lx0 + 1, XOf(le));
            ctx.DrawRectangle(lon ? LoopBand : LoopBandOff, null, new Rect(lx0, 0, lx1 - lx0, ribbonY - 2));
        }

        // Everything dim first, then the separated runs bright, then the played part of those runs in full ink.
        ctx.DrawGeometry(Pending, null, _bars!);
        foreach (var (start, end) in Runs(ready, true))
        {
            var x0 = XOf(start * chunkSec);
            var x1 = XOf(end * chunkSec);
            using (ctx.PushClip(new Rect(x0, 0, x1 - x0, h))) ctx.DrawGeometry(Unplayed, null, _bars!);
            var px = Math.Min(x1, XOf(pos));
            if (px > x0)
            {
                using (ctx.PushClip(new Rect(x0, 0, px - x0, h))) ctx.DrawGeometry(Played, null, _bars!);
            }
        }

        // Hatch over what is still separating.
        foreach (var (start, end) in Runs(ready, false))
        {
            var x0 = XOf(start * chunkSec);
            var x1 = XOf(end * chunkSec);
            using (ctx.PushClip(new Rect(x0, top - 6, x1 - x0, bottom - top + 12))) ctx.DrawGeometry(null, HatchPen, _hatch!);
        }

        // Ribbon: one segment per chunk.
        for (var i = 0; i < ready.Count; i++)
        {
            var x0 = XOf(i * chunkSec);
            var x1 = XOf((i + 1) * chunkSec);
            ctx.DrawRectangle(ready[i] ? RibbonOn : RibbonOff, null, new RoundedRect(new Rect(x0 + 0.5, ribbonY, Math.Max(1, x1 - x0 - 1.5), RibbonH), 1));
        }

        // Grid marks: short notches in the strip between the bars and the ribbon, only where the grid is trusted.
        EnsureMarks(w, ribbonY);
        if (_minorMarks is not null) ctx.DrawGeometry(MarkMinor, null, _minorMarks);
        if (_majorMarks is not null) ctx.DrawGeometry(MarkMajor, null, _majorMarks);

        // The chunk the player waits on breathes while buffering.
        if (IsBuffering && ready.Count > 0)
        {
            var i = Math.Clamp((int)(pos / chunkSec), 0, ready.Count - 1);
            var x0 = XOf(i * chunkSec);
            var x1 = XOf((i + 1) * chunkSec);
            var a = 0.08 + 0.07 * Math.Sin(Environment.TickCount64 / 160.0);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(a * 255), 242, 198, 92)), null, new Rect(x0, 0, x1 - x0, h));
        }

        // Loop edges: a line and a small flag at each end, pointing into the loop.
        if (loop is var (es, ee, eon))
        {
            var brush = eon ? LoopEdge : LoopEdgeOff;
            foreach (var (t, dir) in new[] { (es, 1.0), (ee, -1.0) })
            {
                var ex = Math.Clamp(XOf(t), 1, w - 1);
                ctx.DrawRectangle(brush, null, new Rect(ex - 1, 0, 2, ribbonY - 2));
                var flag = new StreamGeometry();
                using (var g = flag.Open())
                {
                    g.BeginFigure(new Point(ex, 0), true);
                    g.LineTo(new Point(ex + 8 * dir, 0));
                    g.LineTo(new Point(ex, 8));
                    g.EndFigure(true);
                }
                ctx.DrawGeometry(brush, null, flag);
            }
        }

        // Playhead.
        var phx = Math.Clamp(XOf(pos), Math.Min(1, w / 2), Math.Max(w - 1, w / 2));
        var head = IsBuffering ? Warn : Played;
        ctx.DrawRectangle(head, null, new Rect(phx - 1, 5, 2, ribbonY - 3));
        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            g.BeginFigure(new Point(phx - 6, 0), true);
            g.LineTo(new Point(phx + 6, 0));
            g.LineTo(new Point(phx, 7));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(head, null, tri);

        // While a loop is set by hand the readout follows the moving edge and adds the loop's length.
        if (shown is { } s) DrawHover(ctx, s.Moving, ready, chunkSec, w, BeatGuide.LengthText(Grid, s.Start, s.End, _free));
        else if (_hover is { } hover) DrawHover(ctx, hover, ready, chunkSec, w);
    }

    /// <summary>Builds the grid marks' geometry when the grid, the size or the duration changed; reused on every other frame.</summary>
    private void EnsureMarks(double w, double ribbonY)
    {
        var key = (Bounds.Size, Grid, Duration);
        if (key == _marksFor) return;
        _marksFor = key;
        MarkBuilds++;
        DrawnMarks = Grid?.Marks(w, Duration) ?? [];
        if (DrawnMarks.Count == 0) { _minorMarks = _majorMarks = null; return; }
        var minor = new StreamGeometry();
        var major = new StreamGeometry();
        using (var gMinor = minor.Open())
        using (var gMajor = major.Open())
        {
            var bottom = ribbonY - 2;
            foreach (var mark in DrawnMarks)
            {
                var x = Math.Round(Math.Clamp(mark.Seconds / Duration * w, 0, w - 1));
                var g = mark.Major ? gMajor : gMinor;
                var top = bottom - (mark.Major ? 6 : 3);
                g.BeginFigure(new Point(x, top), true);
                g.LineTo(new Point(x + 1, top));
                g.LineTo(new Point(x + 1, bottom));
                g.LineTo(new Point(x, bottom));
                g.EndFigure(true);
            }
        }
        _minorMarks = minor;
        _majorMarks = major;
    }

    private void DrawHover(DrawingContext ctx, double t, IReadOnlyList<bool> ready, double chunkSec, double w, string? length = null)
    {
        var chunk = ready.Count == 0 ? 0 : Math.Clamp((int)(t / chunkSec), 0, ready.Count - 1);
        var separated = ready.Count == 0 || ready[chunk];
        var face = new Typeface(this.TryFindResource("GearFont", out var f) && f is FontFamily ff ? ff : FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
        var text = new FormattedText(Format.Time(t), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 13, Played);
        FormattedText? note = length is not null
            ? new FormattedText(length, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 13, LoopEdge)
            : separated ? null
            : new FormattedText(ViewText.Get("Main.NotSeparatedYet"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 13, Warn);
        var width = text.Width + (note is null ? 0 : note.Width + 8) + 16;
        var x = Math.Clamp(t / Duration * w - width / 2, 4, Math.Max(4, w - width - 4)); // a bar narrower than the readout: it starts at the left
        var box = new Rect(x, 7, width, text.Height + 8);
        ctx.DrawRectangle(HoverBack, null, new RoundedRect(box, 6));
        ctx.DrawText(text, new Point(box.X + 8, box.Y + 4));
        if (note is not null) ctx.DrawText(note, new Point(box.X + 16 + text.Width, box.Y + 4));
    }

    private static IEnumerable<(int Start, int End)> Runs(IReadOnlyList<bool> ready, bool value)
    {
        var start = -1;
        for (var i = 0; i <= ready.Count; i++)
        {
            var match = i < ready.Count && ready[i] == value;
            if (match && start < 0) start = i;
            if (!match && start >= 0) { yield return (start, i); start = -1; }
        }
    }

    // ------------------------------------------------------------------ buffering pulse

    private void StartPulse()
    {
        if (!IsBuffering || _pulseHost is not null) return;
        _pulseHost = TopLevel.GetTopLevel(this);
        _pulseHost?.RequestAnimationFrame(Pulse);
    }

    private void Pulse(TimeSpan _)
    {
        InvalidateVisual();
        if (IsBuffering && _pulseHost is not null) _pulseHost.RequestAnimationFrame(Pulse);
        else _pulseHost = null;
    }
}
