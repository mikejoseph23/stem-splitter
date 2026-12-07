using StemSplitter.Core.Platform;
using StemSplitter.Core.Tempo;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;
using CoreSnap = StemSplitter.Core.Player.LoopSnap;

namespace StemSplitter.ViewModels.Display;

/// <summary>One mark of the beat grid on the waveform: where it is, in seconds, and whether it is a major one.</summary>
public readonly record struct GridMark(double Seconds, bool Major);

/// <summary>
/// The open track's beat grid as the window uses it: the beats and bars to mark on the waveform, where the grid is
/// trusted, and the snap rule for loop edges. The rule is the core's (<see cref="BeatSnap"/>) applied to the same grid
/// the player uses, so an edge shown while it is dragged lands where the player will put it. Immutable; a new one comes
/// with every grid revision.
/// </summary>
public sealed class BeatGuide
{
    /// <summary>Marks closer together than this (pixels) are thinned out to the next coarser unit.</summary>
    public const double MinMarkSpacing = 6;

    /// <summary>Every this many minor marks is a major one (when the minor marks are bars or groups of bars).</summary>
    public const int MajorEvery = 4;

    /// <summary>The units marks thin out through, in bars: a beat (0), then 1, 2, 4, 8 and 16 bars.</summary>
    private static readonly int[] BarSteps = [0, 1, 2, 4, 8, 16];

    private readonly TempoGrid _grid;
    private readonly double[] _beats;
    private readonly int[] _bars;
    private readonly (double From, double To)[] _usable;

    private BeatGuide(TempoGrid grid, double[] beats, int[] bars, int barOne, (double, double)[] usable, double beatSeconds, long revision)
    {
        _grid = grid;
        _beats = beats;
        _bars = bars;
        BarOne = barOne;
        _usable = usable;
        BeatSeconds = beatSeconds;
        Revision = revision;
    }

    /// <summary>Beat positions in seconds, ascending.</summary>
    public IReadOnlyList<double> Beats => _beats;

    /// <summary>The beats (indices into <see cref="Beats"/>) where bars start, ascending.</summary>
    public IReadOnlyList<int> Bars => _bars;

    /// <summary>Which entry of <see cref="Bars"/> is bar 1 (groups of bars count from it); 0 when unknown.</summary>
    public int BarOne { get; }

    /// <summary>Where the grid is trusted, in seconds: marks are drawn and edges snap only here.</summary>
    public IReadOnlyList<(double From, double To)> Usable => _usable;

    /// <summary>Beats in a bar.</summary>
    public int BeatsPerBar => _grid.BeatsPerBar;

    /// <summary>A typical beat, in seconds (the median spacing).</summary>
    public double BeatSeconds { get; }

    /// <summary>The grid revision this was built from.</summary>
    public long Revision { get; }

    /// <summary>True when there is somewhere to snap and draw: beats, and a trusted stretch.</summary>
    public bool HasGrid => _beats.Length > 1 && _usable.Length > 0;

    /// <summary>The guide for a <c>tempo.grid</c> answer on a track at <paramref name="sampleRate"/>.</summary>
    public static BeatGuide From(UiTempoGrid result, int sampleRate)
    {
        int sr = sampleRate > 0 ? sampleRate : 44100;
        var beats = result.Beats.ToArray();
        var bars = result.Bars.Where(i => (uint)i < (uint)beats.Length).ToArray();
        var usable = result.Usable.Where(u => u.Count >= 2 && u[1] > u[0]).Select(u => (u[0], u[1])).ToArray();
        int barStart = result.BarStartIndex ?? (bars.Length > 0 ? bars[0] : 0);
        int barOne = Math.Max(0, Array.IndexOf(bars, barStart));
        var grid = TempoGrid.FromParts(sr, result.Bpm ?? 0, result.Confidence, result.BeatsPerBar,
            beats.Select(b => b * sr).ToArray(), bars, barStart, usable.Select(u => new SampleSpan(u.Item1 * sr, u.Item2 * sr)).ToArray());
        return new BeatGuide(grid, beats, bars, barOne, usable, MedianSpacing(beats, result.Bpm), result.Revision);
    }

    // ------------------------------------------------------------------ snapping (the core's rule)

    /// <summary>
    /// Where a loop edge asked for at <paramref name="seconds"/> lands with <paramref name="unit"/>: on the nearest beat or
    /// bar start where the grid is trusted, else where it was asked for.
    /// </summary>
    public double Snap(double seconds, LoopSnap unit)
    {
        if (unit == LoopSnap.Off) return seconds;
        double sr = _grid.SampleRate;
        var result = BeatSnap.Snap((long)Math.Round(seconds * sr), _grid, Map(unit));
        return result.Snapped ? result.Sample / sr : seconds;
    }

    /// <summary>The loop's length in whole bars when both edges sit on the grid and it spans whole bars, else null.</summary>
    public int? BarsBetween(double start, double end)
    {
        double sr = _grid.SampleRate;
        var on = BeatSnap.Classify((long)Math.Round(start * sr), (long)Math.Round(end * sr), _grid);
        return on.Snap == CoreSnap.Off ? null : on.Bars;
    }

    /// <summary>The length a loop shows while it is set: "4 bars" when whole bars on the grid, else "7.5 s".</summary>
    public static string LengthText(BeatGuide? guide, double start, double end, bool free)
    {
        if (!free && guide?.BarsBetween(start, end) is { } bars && bars > 0) return UiText.Plural("Main.LoopBars", bars);
        return Format.Delay(Math.Round(Math.Abs(end - start), 1));
    }

    private static CoreSnap Map(LoopSnap unit) => unit switch
    {
        LoopSnap.Bar => CoreSnap.Bar,
        LoopSnap.Beat => CoreSnap.Beat,
        _ => CoreSnap.Off,
    };

    // ------------------------------------------------------------------ marks

    /// <summary>
    /// The marks to draw across <paramref name="width"/> pixels for a track of <paramref name="duration"/> seconds: the
    /// finest of a beat, a bar, 2, 4, 8 or 16 bars whose marks are at least <see cref="MinMarkSpacing"/> apart; every
    /// <see cref="MajorEvery"/>th one is major (bar starts, when the marks are beats). Only inside trusted stretches;
    /// none when even 16 bars would be too close.
    /// </summary>
    public IReadOnlyList<GridMark> Marks(double width, double duration)
    {
        if (!HasGrid || width <= 0 || duration <= 0 || BeatSeconds <= 0) return [];
        double pxPerSecond = width / duration;
        int step = -1;
        foreach (int bars in BarSteps)
        {
            double unit = BeatSeconds * (bars == 0 ? 1 : bars * BeatsPerBar);
            if (unit * pxPerSecond >= MinMarkSpacing) { step = bars; break; }
        }
        if (step < 0) return [];

        var marks = new List<GridMark>();
        if (step == 0)
        {
            var isBar = new HashSet<int>(_bars);
            for (int i = 0; i < _beats.Length; i++)
                if (IsTrusted(_beats[i])) marks.Add(new GridMark(_beats[i], isBar.Contains(i)));
            return marks;
        }
        for (int k = 0; k < _bars.Length; k++)
        {
            int n = k - BarOne;
            if (Mod(n, step) != 0) continue;
            double t = _beats[_bars[k]];
            if (IsTrusted(t)) marks.Add(new GridMark(t, Mod(n, step * MajorEvery) == 0));
        }
        return marks;
    }

    private bool IsTrusted(double seconds)
    {
        foreach (var (from, to) in _usable) if (seconds >= from && seconds <= to) return true;
        return false;
    }

    private static int Mod(int value, int m) => ((value % m) + m) % m;

    private static double MedianSpacing(double[] beats, double? bpm)
    {
        if (beats.Length < 2) return bpm is > 0 ? 60 / bpm.Value : 0;
        var gaps = new double[beats.Length - 1];
        for (int i = 1; i < beats.Length; i++) gaps[i - 1] = beats[i] - beats[i - 1];
        Array.Sort(gaps);
        return gaps[gaps.Length / 2];
    }
}

/// <summary>
/// The key that sets a loop edge off the beat while it is held (while dragging, or with I and O): Option on the Mac, Alt
/// on Windows, Alt or Ctrl on Linux (where Alt-drag often moves the window). The one place the key and its name are decided.
/// </summary>
public static class SnapBypass
{
    /// <summary>True when the modifiers held mean "off the beat" on <paramref name="os"/>.</summary>
    public static bool IsHeld(PlatformKind os, bool alt, bool ctrl) => alt || (os == PlatformKind.Linux && ctrl);

    /// <summary>The key cap(s) for the shortcuts sheet: ⌥ on the Mac, Alt elsewhere (Linux also Ctrl).</summary>
    public static IReadOnlyList<string> KeyCaps(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => ["⌥"],
        PlatformKind.Linux => [UiText.Get("Shortcut.AltKey"), UiText.Get("Shortcut.CtrlKey")],
        _ => [UiText.Get("Shortcut.AltKey")],
    };

    /// <summary>The key's name in a sentence, for a drag: "Option", "Alt", "Alt or Ctrl".</summary>
    public static string KeyName(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => UiText.Get("Shortcut.OptionName"),
        PlatformKind.Linux => UiText.Get("Shortcut.AltOrCtrlName"),
        _ => UiText.Get("Shortcut.AltKey"),
    };

    /// <summary>
    /// What the shortcuts sheet says beside the key caps. On Linux Ctrl bypasses only a drag (and Ctrl+I), because Ctrl+O
    /// stays Open Song, so the line says Alt is the key for I and O.
    /// </summary>
    public static string SheetText(PlatformKind os) => os == PlatformKind.Linux
        ? UiText.Format("Shortcut.OffBeatLinux", UiText.Get("Shortcut.AltKey"))
        : UiText.Get("Shortcut.OffBeat");

    /// <summary>The loop button's tooltip line that names the key, for this OS.</summary>
    public static string Hint(PlatformKind os) => os == PlatformKind.Linux
        ? UiText.Format("Main.SnapBypassHintLinux", UiText.Get("Shortcut.AltKey"), KeyName(os))
        : UiText.Format("Main.SnapBypassHint", KeyName(os));
}
