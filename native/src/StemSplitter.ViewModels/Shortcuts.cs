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

    /// <summary>1 to 9: mute that strip.</summary>
    Mute,

    /// <summary>Shift + 1 to 9: solo that strip.</summary>
    Solo,

    /// <summary>0: clear every mute and solo.</summary>
    ClearMutesAndSolos,

    /// <summary>L: open or close the library.</summary>
    Library,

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
        new(["Space"], null, "Play or pause"),
        new(["←", "→"], null, "Seek 5 seconds"),
        new(["1", "9"], "to", "Mute a strip"),
        new(["⇧", "1", "9"], "to", "Solo a strip"),
        new(["0"], null, "Clear mutes and solos"),
        new(["L"], null, "Library"),
        new(["Esc"], null, "Close"),
    ];

    /// <summary>The first key cap.</summary>
    public string First => Keys[0];

    /// <summary>The caps before the joiner (all of them when there is none).</summary>
    public IReadOnlyList<string> Lead => Joiner is null ? Keys : Keys.Take(Keys.Count - 1).ToList();

    /// <summary>The cap after the joiner, or null.</summary>
    public string? Last => Joiner is null ? null : Keys[^1];
}
