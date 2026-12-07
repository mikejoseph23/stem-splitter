using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Platform;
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

    /// <summary>?: open the keyboard shortcuts sheet.</summary>
    ShowShortcuts,

    /// <summary>Command (Ctrl) + E: export the open song's stems.</summary>
    ExportStems,

    /// <summary>Command (Ctrl) + 1, 2, 4 or 8: a loop of that many bars from the playhead.</summary>
    LoopBars,

    /// <summary>Shift + comma: half the loop's length.</summary>
    LoopHalve,

    /// <summary>Shift + period: twice the loop's length.</summary>
    LoopDouble,

    /// <summary>Comma: the loop moves back by its length.</summary>
    LoopBack,

    /// <summary>Period: the loop moves forward by its length.</summary>
    LoopForward,
}

/// <summary>
/// The keys whose meaning depends on the keyboard layout. The head passes what a key typed and which key it was; the rule
/// that turns them into an action lives here so it is the same on every system and is tested.
/// </summary>
public static class ShortcutKeys
{
    /// <summary>
    /// Comma and period move the loop, Shift with them halves and doubles it. What the key typed decides first, so a layout
    /// that puts the comma or period elsewhere (or behind Shift, as French and Russian do) still works, and "&lt;" and "&gt;"
    /// halve and double where they have a key of their own. Failing that, the key in the comma or period position does
    /// (<paramref name="key"/>: ',' or '.' for that position, else null), as on a US keyboard.
    /// </summary>
    /// <param name="symbol">What the key typed, or null.</param>
    /// <param name="key">',' or '.' when the key is the one in the comma or period position, else null.</param>
    /// <param name="shift">Shift is held.</param>
    public static Shortcut? LoopPunctuation(string? symbol, char? key, bool shift) => symbol switch
    {
        "," => Shortcut.LoopBack,
        "." => Shortcut.LoopForward,
        "<" => Shortcut.LoopHalve,
        ">" => Shortcut.LoopDouble,
        _ => key switch
        {
            ',' => shift ? Shortcut.LoopHalve : Shortcut.LoopBack,
            '.' => shift ? Shortcut.LoopDouble : Shortcut.LoopForward,
            _ => null,
        },
    };
}

/// <summary>One entry in the keyboard shortcuts sheet: the keys as printed, and what they do.</summary>
/// <param name="Keys">Key caps, each printed in its own box; empty when the action is a gesture (<paramref name="Gesture"/>).</param>
/// <param name="Joiner">A word between the first and last cap ("to"), or null.</param>
/// <param name="Text">What the keys do.</param>
/// <param name="SongOnly">The keys act on a song file only, not in a live session.</param>
/// <param name="Gesture">For an action with no keys, how it is done ("Double-click it"); otherwise null.</param>
public sealed record ShortcutHint(IReadOnlyList<string> Keys, string? Joiner, string Text, bool SongOnly = false, string? Gesture = null)
{
    /// <summary>The first key cap.</summary>
    public string First => Keys[0];

    /// <summary>The caps before the joiner (all of them when there is none).</summary>
    public IReadOnlyList<string> Lead => Joiner is null ? Keys : Keys.Take(Keys.Count - 1).ToList();

    /// <summary>The cap after the joiner, or null.</summary>
    public string? Last => Joiner is null ? null : Keys[^1];
}

/// <summary>A group of the keyboard shortcuts sheet: Playback, Loop and tempo, Mixer, Window.</summary>
/// <param name="Title">The group's heading.</param>
/// <param name="Items">Its shortcuts, in order.</param>
public sealed record ShortcutGroup(string Title, IReadOnlyList<ShortcutHint> Items)
{
    /// <summary>
    /// Every shortcut, in the four groups the sheet shows. The command key is printed the way the OS prints it
    /// (⌘ on macOS, Ctrl elsewhere).
    /// </summary>
    public static IReadOnlyList<ShortcutGroup> All(PlatformKind os)
    {
        var command = os == PlatformKind.MacOS ? "⌘" : UiText.Get("Shortcut.CtrlKey");
        var to = UiText.Get("Shortcut.To");
        var or = UiText.Get("Shortcut.Or");
        var bypass = Display.SnapBypass.KeyCaps(os);
        return
        [
            new(UiText.Get("Shortcut.GroupPlayback"),
            [
                new([UiText.Get("Shortcut.SpaceKey")], null, UiText.Get("Shortcut.PlayPause")),
                new(["←", "→"], null, UiText.Get("Shortcut.Seek")),
                new(["−", "+"], null, UiText.Get("Shortcut.Speed"), SongOnly: true),
                new(["[", "]"], null, UiText.Get("Shortcut.Transpose"), SongOnly: true),
            ]),
            new(UiText.Get("Shortcut.GroupLoop"),
            [
                new(["I", "O"], null, UiText.Get("Shortcut.LoopPoints"), SongOnly: true),
                new(bypass, bypass.Count > 1 ? or : null, Display.SnapBypass.SheetText(os), SongOnly: true),
                new([command, "1", "8"], to, UiText.Get("Shortcut.LoopBars"), SongOnly: true),
                new(["⇧", ",", "."], or, UiText.Get("Shortcut.LoopScale"), SongOnly: true),
                new([",", "."], null, UiText.Get("Shortcut.LoopMove"), SongOnly: true),
                new(["R"], null, UiText.Get("Shortcut.LoopToggle"), SongOnly: true),
                new(["⇧", "R"], null, UiText.Get("Shortcut.LoopClear"), SongOnly: true),
                new(["C"], null, UiText.Get("Shortcut.CountInToggle"), SongOnly: true),
                new(["T"], null, UiText.Get("Shortcut.TapTempo"), SongOnly: true),
            ]),
            new(UiText.Get("Shortcut.GroupMixer"),
            [
                new(["1", "9"], to, UiText.Get("Shortcut.Mute")),
                new(["⇧", "1", "9"], to, UiText.Get("Shortcut.Solo")),
                new(["0"], null, UiText.Get("Shortcut.Clear")),
                new([], null, UiText.Get("Shortcut.ResetFader"), Gesture: UiText.Get("Shortcut.ResetFaderGesture")),
            ]),
            new(UiText.Get("Shortcut.GroupWindow"),
            [
                new(["L"], null, UiText.Get("Shortcut.Library")),
                new([command, "E"], null, UiText.Get("Shortcut.ExportStems"), SongOnly: true),
                new(["?"], null, UiText.Get("Shortcut.ShowShortcuts")),
                new([UiText.Get("Shortcut.EscKey")], null, UiText.Get("Shortcut.CloseOpen")),
            ]),
        ];
    }
}

/// <summary>The keyboard shortcuts sheet: opened by <c>?</c>, the window's Shortcuts link and Help > Keyboard Shortcuts.</summary>
public sealed partial class ShortcutsViewModel : ObservableObject
{
    /// <summary>The four groups, for this OS.</summary>
    public IReadOnlyList<ShortcutGroup> Groups { get; } = ShortcutGroup.All(PlatformWording.Current);

    /// <summary>The first two groups (Playback, Loop and tempo): the sheet's left column.</summary>
    public IReadOnlyList<ShortcutGroup> LeftColumn => Groups.Take(2).ToList();

    /// <summary>The last two groups (Mixer, Window): the sheet's right column.</summary>
    public IReadOnlyList<ShortcutGroup> RightColumn => Groups.Skip(2).ToList();

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>
    /// A live session is on, so keys that act on a song file only are marked as such (they say so when pressed, too).
    /// </summary>
    [ObservableProperty]
    private bool _markSongOnly;

    /// <summary>What the mark beside a song-only key says.</summary>
    public string SongOnlyText => UiText.Get("Shortcut.SongOnly");

    /// <summary>Opens the sheet (pressing <c>?</c> again leaves it open).</summary>
    [RelayCommand]
    public void Open() => IsOpen = true;

    /// <summary>Closes the sheet.</summary>
    [RelayCommand]
    public void Close() => IsOpen = false;
}
