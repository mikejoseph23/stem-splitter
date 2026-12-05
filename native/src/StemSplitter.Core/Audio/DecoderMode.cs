namespace StemSplitter.Core.Audio;

/// <summary>The <c>decoder</c> setting: which decoder opens songs.</summary>
public enum DecoderMode
{
    /// <summary>The built-in decoder; ffmpeg only for a file the built-in one cannot open, when ffmpeg is installed. The default.</summary>
    Auto,

    /// <summary>The operating system's decoder only.</summary>
    BuiltIn,

    /// <summary>The user's <c>ffmpeg</c> only: the behaviour before there was a built-in decoder.</summary>
    Ffmpeg,
}

/// <summary>Which decoder actually produced a decode.</summary>
public enum DecoderKind
{
    /// <summary>The user's <c>ffmpeg</c>, run as a separate program (also what the web version always uses).</summary>
    Ffmpeg,

    /// <summary>The built-in decoder (the operating system's, or miniaudio's on Linux).</summary>
    BuiltIn,
}

/// <summary>Wire names of <see cref="DecoderMode"/> and <see cref="DecoderKind"/>: <c>auto</c>, <c>builtin</c>, <c>ffmpeg</c>.</summary>
public static class DecoderNames
{
    /// <summary>The setting's wire names, default first.</summary>
    public static IReadOnlyList<string> Modes { get; } = ["auto", "builtin", "ffmpeg"];

    /// <summary>The wire name of a mode.</summary>
    public static string Of(DecoderMode mode) => mode switch
    {
        DecoderMode.BuiltIn => "builtin",
        DecoderMode.Ffmpeg => "ffmpeg",
        _ => "auto",
    };

    /// <summary>The wire name of a kind (also what a track's decoder file holds).</summary>
    public static string Of(DecoderKind kind) => kind == DecoderKind.BuiltIn ? "builtin" : "ffmpeg";

    /// <summary>Reads a mode's wire name (case-insensitive); false when it is none of the three.</summary>
    public static bool TryParse(string? text, out DecoderMode mode)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "auto": mode = DecoderMode.Auto; return true;
            case "builtin": mode = DecoderMode.BuiltIn; return true;
            case "ffmpeg": mode = DecoderMode.Ffmpeg; return true;
            default: mode = DecoderMode.Auto; return false;
        }
    }

    /// <summary>Reads a kind's wire name; null for anything else.</summary>
    public static DecoderKind? KindOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "builtin" => DecoderKind.BuiltIn,
        "ffmpeg" => DecoderKind.Ffmpeg,
        _ => null,
    };
}

/// <summary>What a decode produced and which decoder produced it.</summary>
/// <param name="Audio">Planar float32 stereo at 44.1 kHz.</param>
/// <param name="Kind">The decoder that made it.</param>
public readonly record struct DecodeResult(AudioBuffer Audio, DecoderKind Kind);
