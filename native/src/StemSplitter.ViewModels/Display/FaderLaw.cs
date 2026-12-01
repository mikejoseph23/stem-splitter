namespace StemSplitter.ViewModels.Display;

/// <summary>
/// The fader taper: dB at each fraction of travel, roughly like a console fader. Identical to <c>TAPER</c> in
/// <c>stem_splitter/web/app.js</c>, so both versions' faders and meters read the same. Meters use the same law, so the
/// printed scale reads on both.
/// </summary>
public static class FaderLaw
{
    /// <summary>The bottom of the fader: silence.</summary>
    public const double MinDb = -60;

    /// <summary>The top of the fader.</summary>
    public const double MaxDb = 6;

    private static readonly (double Db, double Pos)[] Taper =
    [
        (-60, 0), (-40, 0.12), (-30, 0.23), (-20, 0.37),
        (-12, 0.51), (-6, 0.645), (0, 0.79), (6, 1),
    ];

    /// <summary>The scale printed beside every fader: dB and its label.</summary>
    public static IReadOnlyList<(double Db, string Label)> Scale { get; } =
    [
        (6, "+6"), (0, "0"), (-6, "−6"), (-12, "−12"), (-20, "−20"),
        (-30, "−30"), (-40, "−40"), (-60, "−∞"),
    ];

    /// <summary>Fraction of travel (0 bottom, 1 top) for a gain in dB.</summary>
    public static double DbToPosition(double db)
    {
        if (double.IsNaN(db) || db <= MinDb) return 0;
        if (db >= MaxDb) return 1;
        for (var i = 1; i < Taper.Length; i++)
        {
            var (d1, p1) = Taper[i];
            if (db <= d1)
            {
                var (d0, p0) = Taper[i - 1];
                return p0 + (db - d0) / (d1 - d0) * (p1 - p0);
            }
        }
        return 1;
    }

    /// <summary>Gain in dB for a fraction of travel.</summary>
    public static double PositionToDb(double pos)
    {
        if (double.IsNaN(pos) || pos <= 0) return MinDb;
        if (pos >= 1) return MaxDb;
        for (var i = 1; i < Taper.Length; i++)
        {
            var (d1, p1) = Taper[i];
            if (pos <= p1)
            {
                var (d0, p0) = Taper[i - 1];
                return d0 + (pos - p0) / (p1 - p0) * (d1 - d0);
            }
        }
        return MaxDb;
    }

    /// <summary>Clamps to the fader's range and rounds to a tenth of a dB, as the web fader does.</summary>
    public static double Snap(double db) => Math.Round(Math.Clamp(db, MinDb, MaxDb) * 10, MidpointRounding.AwayFromZero) / 10;

    /// <summary>A linear peak (1 = 0 dBFS) as meter travel on the fader law; 0 at or below the floor.</summary>
    public static double LevelToPosition(double linear)
    {
        if (linear <= 0 || double.IsNaN(linear)) return 0;
        var db = 20 * Math.Log10(linear);
        return db <= MinDb ? 0 : DbToPosition(Math.Min(MaxDb, db));
    }
}
