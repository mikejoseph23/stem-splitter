using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>A keyboard action from the contract. The head maps its key events onto these.</summary>
public enum Shortcut
{
    /// <summary>Space: play or pause, whatever has focus.</summary>
    PlayPause,

    /// <summary>Left: back 5 seconds.</summary>
    SeekBack,

    /// <summary>Right: forward 5 seconds.</summary>
    SeekForward,

    /// <summary>Minus: 5 % slower (pitch unchanged).</summary>
    Slower,

    /// <summary>Plus (the = key): 5 % faster.</summary>
    Faster,

    /// <summary>[: one semitone down (tempo unchanged).</summary>
    TransposeDown,

    /// <summary>]: one semitone up.</summary>
    TransposeUp,

    /// <summary>1 to 9: mute that strip.</summary>
    Mute,

    /// <summary>Shift + 1 to 9: solo that strip.</summary>
    Solo,

    /// <summary>0: clear every mute and solo.</summary>
    ClearMutesAndSolos,

    /// <summary>L: open or close the library.</summary>
    Library,

    /// <summary>I: the loop starts at the playhead.</summary>
    LoopStart,

    /// <summary>O: the loop ends at the playhead.</summary>
    LoopEnd,

    /// <summary>R: turn the loop on or off.</summary>
    LoopToggle,

    /// <summary>Shift + R: clear the loop.</summary>
    LoopClear,

    /// <summary>C: turn the count-in on or off.</summary>
    CountInToggle,

    /// <summary>T: tap the tempo.</summary>
    TapTempo,

    /// <summary>Esc: close whatever is open on top.</summary>
    Close,
}

/// <summary>One entry in the shortcut legend: the keys as printed, and what they do.</summary>
/// <param name="Keys">Key caps, each printed in its own box.</param>
/// <param name="Joiner">A word between the first and last cap ("to"), or null.</param>
/// <param name="Text">What the keys do.</param>
public sealed record ShortcutHint(IReadOnlyList<string> Keys, string? Joiner, string Text)
{
    /// <summary>Every shortcut from the contract, in the order the legend shows them.</summary>
    public static IReadOnlyList<ShortcutHint> All { get; } =
    [
        new([UiText.Get("Shortcut.SpaceKey")], null, UiText.Get("Shortcut.PlayPause")),
        new(["←", "→"], null, UiText.Get("Shortcut.Seek")),
        new(["−", "+"], null, UiText.Get("Shortcut.Speed")),
        new(["[", "]"], null, UiText.Get("Shortcut.Transpose")),
        new(["1", "9"], UiText.Get("Shortcut.To"), UiText.Get("Shortcut.Mute")),
        new(["⇧", "1", "9"], UiText.Get("Shortcut.To"), UiText.Get("Shortcut.Solo")),
        new(["0"], null, UiText.Get("Shortcut.Clear")),
        new(["I", "O"], null, UiText.Get("Shortcut.LoopPoints")),
        new(["R"], null, UiText.Get("Shortcut.LoopToggle")),
        new(["⇧", "R"], null, UiText.Get("Shortcut.LoopClear")),
        new(["C", "T"], null, UiText.Get("Shortcut.CountIn")),
        new(["L"], null, UiText.Get("Shortcut.Library")),
        new([UiText.Get("Shortcut.EscKey")], null, UiText.Get("Shortcut.Close")),
    ];

    /// <summary>The first key cap.</summary>
    public string First => Keys[0];

    /// <summary>The caps before the joiner (all of them when there is none).</summary>
    public IReadOnlyList<string> Lead => Joiner is null ? Keys : Keys.Take(Keys.Count - 1).ToList();

    /// <summary>The cap after the joiner, or null.</summary>
    public string? Last => Joiner is null ? null : Keys[^1];
}
