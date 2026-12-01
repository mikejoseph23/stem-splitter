using Avalonia.Media;

namespace StemSplitter.App.Theme;

/// <summary>
/// Per-stem colors, identical to <c>STEM_COLORS</c> and <c>EXTRA_COLORS</c> in the web version, so a stem is the same
/// color in both. A stem without its own color takes the next extra color by its position in <c>sources</c>.
/// </summary>
public static class StemPalette
{
    private static readonly Dictionary<string, Color> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["drums"] = Color.Parse("#f4a63a"),
        ["bass"] = Color.Parse("#4aa8ff"),
        ["other"] = Color.Parse("#7fcf6b"),
        ["vocals"] = Color.Parse("#ea7bc9"),
        ["guitar"] = Color.Parse("#ff7d5c"),
        ["piano"] = Color.Parse("#b39dff"),
    };

    private static readonly Color[] Extra =
    [
        Color.Parse("#5fd4c8"), Color.Parse("#e6d45a"), Color.Parse("#ff9db0"), Color.Parse("#9fb4ff"), Color.Parse("#c7a27a"),
    ];

    /// <summary>The warm white of the master strip and the ink.</summary>
    public static Color Ink { get; } = Color.Parse("#ece7dd");

    /// <summary>The input strip's own color: a cool cyan no stem uses by name.</summary>
    public static Color Input { get; } = Color.Parse("#6fd8e8");

    /// <summary>The color for a stem by name, falling back by index.</summary>
    public static Color For(string name, int index) =>
        Named.TryGetValue(name, out var c) ? c : Extra[((index % Extra.Length) + Extra.Length) % Extra.Length];

    /// <summary>Mixes <paramref name="a"/> toward <paramref name="b"/> by <paramref name="t"/> (CSS color-mix in sRGB).</summary>
    public static Color Mix(Color a, Color b, double t)
    {
        byte Ch(byte x, byte y) => (byte)Math.Round(x * (1 - t) + y * t);
        return Color.FromArgb(Ch(a.A, b.A), Ch(a.R, b.R), Ch(a.G, b.G), Ch(a.B, b.B));
    }

    /// <summary>The same color with a new alpha (0 to 1).</summary>
    public static Color WithAlpha(Color c, double alpha) => Color.FromArgb((byte)Math.Round(255 * alpha), c.R, c.G, c.B);
}
