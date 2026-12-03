using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using StemSplitter.App.Localization;
using StemSplitter.ViewModels.Display;

namespace StemSplitter.App.Controls;

/// <summary>
/// The rewind bar of a kept live session: the captured part of the session as a bar, the playhead on it, and a LIVE
/// cap at the right end. Click or drag to replay earlier audio; the cap (or dragging into it) follows the live edge
/// again. Drawn by hand like the other gear: a recess, ink for what can be replayed, a tally-red cap that lights while
/// the player follows the edge.
/// </summary>
public sealed class RewindBarControl : Control
{
    public static readonly StyledProperty<double> DurationProperty =
        AvaloniaProperty.Register<RewindBarControl, double>(nameof(Duration));

    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<RewindBarControl, double>(nameof(Position));

    public static readonly StyledProperty<bool> AtLiveEdgeProperty =
        AvaloniaProperty.Register<RewindBarControl, bool>(nameof(AtLiveEdge), true);

    private static readonly IBrush Recess = new SolidColorBrush(Color.Parse("#141619")).ToImmutable();
    private static readonly IPen Line = new Pen(new SolidColorBrush(Color.Parse("#2D3237")), 1).ToImmutable();
    private static readonly IBrush Kept = new SolidColorBrush(Color.FromArgb(70, 236, 231, 221)).ToImmutable();
    private static readonly IBrush Played = new SolidColorBrush(Color.Parse("#ECE7DD")).ToImmutable();
    private static readonly IBrush PlayedBody = new SolidColorBrush(Color.FromArgb(150, 236, 231, 221)).ToImmutable();
    private static readonly IPen Tick = new Pen(new SolidColorBrush(Color.FromArgb(40, 236, 231, 221)), 1).ToImmutable();
    private static readonly IBrush TallyOn = new SolidColorBrush(Color.Parse("#FF4A3D")).ToImmutable();
    private static readonly IBrush TallyOff = new SolidColorBrush(Color.Parse("#3A2220")).ToImmutable();
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#82858A")).ToImmutable();
    private static readonly IBrush HoverBack = new SolidColorBrush(Color.FromArgb(224, 10, 11, 13)).ToImmutable();

    private const double CapWidth = 62;
    private double? _scrub;
    private double? _hover;

    static RewindBarControl()
    {
        AffectsRender<RewindBarControl>(DurationProperty, PositionProperty, AtLiveEdgeProperty);
        FocusableProperty.OverrideDefaultValue<RewindBarControl>(true);
        CursorProperty.OverrideDefaultValue<RewindBarControl>(new Cursor(StandardCursorType.Hand));
    }

    /// <summary>The captured length that can be replayed, in seconds (the live edge).</summary>
    public double Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }

    /// <summary>The playhead in seconds on the session's timeline.</summary>
    public double Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }

    /// <summary>True while the player follows the live edge.</summary>
    public bool AtLiveEdge { get => GetValue(AtLiveEdgeProperty); set => SetValue(AtLiveEdgeProperty, value); }

    /// <summary>Raised with a time in seconds when the user clicks or finishes dragging; a time past the live edge means "follow it".</summary>
    public event EventHandler<double>? SeekRequested;

    private double TrackWidth => Math.Max(1, Bounds.Width - CapWidth - 8);

    /// <summary>The time under an x position; the cap and everything right of the track means "live".</summary>
    private double TimeAt(double x) => x >= TrackWidth + 4 ? double.PositiveInfinity : Math.Clamp(x / TrackWidth, 0, 1) * Duration;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _scrub = TimeAt(e.GetPosition(this).X);
        _hover = _scrub;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var t = TimeAt(e.GetPosition(this).X);
        _hover = t;
        if (_scrub is not null) _scrub = t;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_scrub is not { } t) return;
        _scrub = null;
        e.Pointer.Capture(null);
        SeekRequested?.Invoke(this, double.IsFinite(t) ? t : Duration + 1);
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
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= CapWidth + 20 || h <= 0) return;
        var trackW = TrackWidth;
        var bar = new Rect(0, h / 2 - 11, trackW, 22);
        ctx.DrawRectangle(Recess, Line, new RoundedRect(bar, 6));

        // What can be replayed: the whole bar, the played part brighter.
        var pos = _scrub is { } s && double.IsFinite(s) ? s : Position;
        var px = Duration > 0 ? Math.Clamp(pos / Duration, 0, 1) * trackW : 0;
        var inner = bar.Deflate(3);
        if (Duration > 0)
        {
            ctx.DrawRectangle(Kept, null, new RoundedRect(inner, 4));
            if (px > 3) ctx.DrawRectangle(PlayedBody, null, new RoundedRect(new Rect(inner.X, inner.Y, Math.Min(inner.Width, px - 3), inner.Height), 4));

            // A tick every 10 seconds, a taller one every minute (thinned when the bar would fill with them).
            var step = Duration / 10 > trackW / 8 ? 60 : 10;
            for (var t = step; t < Duration; t += step)
            {
                var x = t / Duration * trackW;
                ctx.DrawLine(Tick, new Point(x, bar.Y + (t % 60 == 0 ? 4 : 8)), new Point(x, bar.Bottom - (t % 60 == 0 ? 4 : 8)));
            }
        }

        // Playhead.
        ctx.DrawRectangle(Played, null, new Rect(Math.Clamp(px, Math.Min(1, trackW / 2), Math.Max(trackW - 1, trackW / 2)) - 1.5, bar.Y - 5, 3, bar.Height + 10));

        // The LIVE cap: lit while following the edge.
        var cap = new Rect(trackW + 8, h / 2 - 15, CapWidth, 30);
        var on = AtLiveEdge && _scrub is null;
        ctx.DrawRectangle(on ? TallyOn : TallyOff, null, new RoundedRect(cap, 8));
        var face = new Typeface(this.TryFindResource("GearFont", out var f) && f is FontFamily ff ? ff : FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
        var label = new FormattedText(ViewText.Get("Main.LiveCap"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 15, on ? Brushes.White : Muted);
        // A longer word than "LIVE" (another language) is drawn smaller rather than spilling out of the cap.
        if (label.Width > cap.Width - 8) label.SetFontSize(15 * (cap.Width - 8) / label.Width);
        ctx.DrawText(label, new Point(cap.X + (cap.Width - label.Width) / 2, cap.Y + (cap.Height - label.Height) / 2));

        if (_hover is { } hover) DrawHover(ctx, hover, trackW, face);
    }

    private void DrawHover(DrawingContext ctx, double t, double trackW, Typeface face)
    {
        var finite = double.IsFinite(t);
        var text = new FormattedText(finite ? ViewText.Format("Main.BehindLive", Format.Time(Math.Max(0, Duration - t))) : ViewText.Get("Main.BackToLiveHover"),
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 13, Played);
        var width = text.Width + 16;
        var cx = finite && Duration > 0 ? t / Duration * trackW : trackW + 8 + CapWidth / 2;
        var x = Math.Clamp(cx - width / 2, 2, Math.Max(2, Bounds.Width - width - 2));
        var box = new Rect(x, -2, width, text.Height + 8);
        ctx.DrawRectangle(HoverBack, null, new RoundedRect(box, 6));
        ctx.DrawText(text, new Point(box.X + 8, box.Y + 4));
    }
}
