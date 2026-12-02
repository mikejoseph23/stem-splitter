using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;
using StemSplitter.App.Theme;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Display;

namespace StemSplitter.App.Controls;

/// <summary>
/// An LED segment meter, drawn on the render thread by a <see cref="CompositionCustomVisualHandler"/>. The UI thread
/// only hands it the latest peak once a frame; attack, release and peak hold run on the render thread, so the meter
/// keeps falling smoothly even when the UI thread is busy. Segments follow the fader law, so the fader's printed scale
/// reads on the meter beside it. Colors as the web version: the stem color, a hot tint above −6 dB, red at 0 dBFS.
/// </summary>
public sealed class MeterControl : Control
{
    public static readonly StyledProperty<IMeterSource?> SourceProperty =
        AvaloniaProperty.Register<MeterControl, IMeterSource?>(nameof(Source));

    public static readonly StyledProperty<Color> AccentProperty =
        AvaloniaProperty.Register<MeterControl, Color>(nameof(Accent), StemPalette.Ink);

    private CompositionCustomVisual? _visual;
    private TopLevel? _topLevel;
    private bool _looping;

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
        var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
        if (compositor is null) return;
        _visual = compositor.CreateCustomVisual(new MeterVisualHandler());
        ElementComposition.SetElementChildVisual(this, _visual);
        _visual.Size = new Vector(Bounds.Width, Bounds.Height);
        _visual.SendHandlerMessage(new MeterVisualHandler.Style(Accent));
        _topLevel = TopLevel.GetTopLevel(this);
        _looping = true;
        _topLevel?.RequestAnimationFrame(OnFrame);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _looping = false;
        _topLevel = null;
        ElementComposition.SetElementChildVisual(this, null);
        _visual = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && _visual is not null)
            _visual.Size = new Vector(Bounds.Width, Bounds.Height);
        else if (change.Property == AccentProperty)
            _visual?.SendHandlerMessage(new MeterVisualHandler.Style(Accent));
    }

    /// <summary>Pushes the current level to the render thread now (also called every frame).</summary>
    public void Push()
    {
        if (_visual is not null && Source is { } source)
            _visual.SendHandlerMessage(new MeterVisualHandler.Level(source.Level));
    }

    private void OnFrame(TimeSpan _)
    {
        if (!_looping) return;
        Push();
        _topLevel?.RequestAnimationFrame(OnFrame);
    }
}

/// <summary>The render-thread half of <see cref="MeterControl"/>.</summary>
internal sealed class MeterVisualHandler : CompositionCustomVisualHandler
{
    internal sealed record Style(Color Accent);

    internal sealed record Level(float Peak);

    private const double Floor = -60;
    private const double ReleaseDbPerSecond = 28;
    private const double PeakFallDbPerSecond = 20;
    private const double PeakHoldSeconds = 1.3;

    private static readonly IImmutableBrush OverOn = new ImmutableSolidColorBrush(Color.Parse("#ff5b4f"));
    private static readonly IImmutableBrush OverOff = new ImmutableSolidColorBrush(Color.FromArgb(34, 255, 107, 94));

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private IImmutableBrush _on = new ImmutableSolidColorBrush(StemPalette.Ink);
    private IImmutableBrush _hot = new ImmutableSolidColorBrush(Colors.White);
    private IImmutableBrush _off = new ImmutableSolidColorBrush(StemPalette.WithAlpha(StemPalette.Ink, 0.11));
    private double _target = double.NegativeInfinity;
    private double _db = double.NegativeInfinity;
    private double _peak = double.NegativeInfinity;
    private double _peakAt;
    private double _last;
    private bool _animating;

    public override void OnMessage(object message)
    {
        switch (message)
        {
            case Style s:
                _on = new ImmutableSolidColorBrush(s.Accent);
                _hot = new ImmutableSolidColorBrush(StemPalette.Mix(s.Accent, Colors.White, 0.55));
                _off = new ImmutableSolidColorBrush(StemPalette.WithAlpha(s.Accent, 0.11));
                Invalidate();
                break;
            case Level l:
                _target = l.Peak > 0 ? 20 * Math.Log10(l.Peak) : double.NegativeInfinity;
                // A silent meter that has already settled has nothing to redraw. The UI thread sends a level every frame, and
                // waking the compositor for each of them kept a paused deck rendering at 60 fps (a third of a core).
                if (!_animating && _target <= Floor && _db <= Floor && _peak <= Floor) break;
                if (_target >= _db) _db = _target; // instant attack
                var now = _clock.Elapsed.TotalSeconds;
                if (_db >= _peak) { _peak = _db; _peakAt = now; }
                StartAnimating();
                break;
        }
    }

    private void StartAnimating()
    {
        if (_animating) return;
        _animating = true;
        _last = _clock.Elapsed.TotalSeconds;
        RegisterForNextAnimationFrameUpdate();
        Invalidate();
    }

    public override void OnAnimationFrameUpdate()
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(0.1, now - _last);
        _last = now;

        if (_db > _target) _db = Math.Max(_target, _db - ReleaseDbPerSecond * dt);
        if (_db >= _peak) { _peak = _db; _peakAt = now; }
        else if (now - _peakAt > PeakHoldSeconds) _peak = Math.Max(_db, _peak - PeakFallDbPerSecond * dt);

        Invalidate();
        var settled = (_db <= Floor || _db <= _target) && (_peak <= Floor || _peak <= _db);
        if (settled && _target <= Floor) { _animating = false; return; }
        RegisterForNextAnimationFrameUpdate();
    }

    public override void OnRender(ImmediateDrawingContext ctx)
    {
        var bounds = GetRenderBounds();
        var w = bounds.Width;
        var h = bounds.Height;
        if (w <= 0 || h <= 0) return;

        const double pitch = 6;
        const double seg = 4;
        var n = Math.Max(8, (int)Math.Floor((h + (pitch - seg)) / pitch));
        var lit = (int)Math.Round(Frac(_db) * n);
        var peakSeg = _peak > Floor ? Math.Clamp((int)Math.Round(Frac(_peak) * n) - 1, 0, n - 1) : -1;

        var used = n * pitch - (pitch - seg);
        var y0 = h - (h - used) / 2;
        for (var i = 0; i < n; i++)
        {
            var segDb = FaderLaw.PositionToDb((i + 0.5) / n);
            var over = segDb > -0.5; // the 0 dBFS lamp and the headroom above it
            var on = i < lit || i == peakSeg;
            var brush = !on ? (over ? OverOff : _off) : over ? OverOn : segDb > -6 ? _hot : _on;
            ctx.FillRectangle(brush, new Rect(0, y0 - (i + 1) * pitch + (pitch - seg), w, seg), 1);
        }
    }

    private static double Frac(double db) => db > Floor ? FaderLaw.DbToPosition(Math.Min(FaderLaw.MaxDb, db)) : 0;
}
