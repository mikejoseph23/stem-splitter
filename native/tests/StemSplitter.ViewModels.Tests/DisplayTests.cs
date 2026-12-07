using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Display;

namespace StemSplitter.ViewModels.Tests;

public class DisplayTests
{
    [Theory]
    [InlineData(-60, 0)]
    [InlineData(-40, 0.12)]
    [InlineData(-12, 0.51)]
    [InlineData(0, 0.79)]
    [InlineData(6, 1)]
    [InlineData(-100, 0)]
    [InlineData(12, 1)]
    public void Fader_law_matches_the_web_taper(double db, double pos)
    {
        Assert.Equal(pos, FaderLaw.DbToPosition(db), 6);
    }

    [Theory]
    [InlineData(-55.5)]
    [InlineData(-25)]
    [InlineData(-3.2)]
    [InlineData(0)]
    [InlineData(4.4)]
    public void Fader_law_round_trips(double db)
    {
        Assert.Equal(db, FaderLaw.PositionToDb(FaderLaw.DbToPosition(db)), 9);
    }

    [Fact]
    public void Snap_clamps_and_rounds_to_a_tenth()
    {
        Assert.Equal(-60, FaderLaw.Snap(-80));
        Assert.Equal(6, FaderLaw.Snap(9));
        Assert.Equal(-3.3, FaderLaw.Snap(-3.26));
    }

    [Fact]
    public void Meter_travel_uses_the_fader_law()
    {
        Assert.Equal(0, FaderLaw.LevelToPosition(0));
        Assert.Equal(0.79, FaderLaw.LevelToPosition(1), 6);          // 0 dBFS sits at the fader's 0 dB mark
        Assert.Equal(0.51, FaderLaw.LevelToPosition(Math.Pow(10, -12 / 20.0)), 6);
    }

    [Theory]
    [InlineData(0, "0.0")]
    [InlineData(-0.04, "0.0")]
    [InlineData(3.25, "+3.3")]
    [InlineData(-12, "−12.0")]
    [InlineData(-60, "−∞")]
    public void Gains_read_like_the_web_version(double db, string text)
    {
        Assert.Equal(text, Format.Db(db));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(65.9, "1:05")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-3, "0:00")]
    public void Times_read_as_minutes_and_seconds(double s, string text)
    {
        Assert.Equal(text, Format.Time(s));
    }

    [Fact]
    public void Ages_are_plain_words()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("just now", Format.Ago(now.AddSeconds(-20), now));
        Assert.Equal("14 minutes ago", Format.Ago(now.AddMinutes(-14), now));
        Assert.Equal("1 hour ago", Format.Ago(now.AddMinutes(-61), now));
        Assert.Equal("yesterday", Format.Ago(now.AddHours(-30), now));
        Assert.Equal("3 days ago", Format.Ago(now.AddDays(-3), now));
    }

    [Fact]
    public void Every_contract_shortcut_is_on_the_shortcuts_sheet_in_four_groups()
    {
        var groups = ShortcutGroup.All(PlatformKind.MacOS);
        Assert.Equal(["Playback", "Loop and tempo", "Mixer", "Window"], groups.Select(g => g.Title));
        var texts = groups.SelectMany(g => g.Items).Select(h => h.Text).ToList();
        foreach (var expected in new[] { "Play or pause", "Seek 5 seconds", "Speed", "Transpose", "Mute a strip", "Solo a strip", "Clear mutes and solos",
                     "Loop start, end", "Loop on or off", "Clear the loop", "Count-in on or off", "Tap to fix the tempo", "Library", "Export stems",
                     "Keyboard shortcuts", "Close what is open", "Reset a fader to 0 dB" })
            Assert.Contains(expected, texts);
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    public void Keys_that_act_only_on_a_song_file_are_marked_and_the_command_key_is_printed_per_OS()
    {
        var items = ShortcutGroup.All(PlatformKind.MacOS).SelectMany(g => g.Items).ToList();
        var songOnly = items.Where(h => h.SongOnly).Select(h => h.Text).ToList();
        Assert.Equal(["Speed", "Transpose", "Loop start, end", "Off the beat (hold while setting)", "Loop 1, 2, 4, 8 bars", "Halve, double the loop",
            "Move the loop back, forward", "Loop on or off", "Clear the loop", "Count-in on or off", "Tap to fix the tempo", "Export stems"], songOnly);
        Assert.False(items.Single(h => h.Text == "Mute a strip").SongOnly); // mixing works live too

        Assert.Equal(["⌘", "E"], items.Single(h => h.Text == "Export stems").Keys);
        var windows = ShortcutGroup.All(PlatformKind.Windows).SelectMany(g => g.Items).Single(h => h.Text == "Export stems");
        Assert.Equal(["Ctrl", "E"], windows.Keys);
        Assert.Equal("Double-click it", items.Single(h => h.Text == "Reset a fader to 0 dB").Gesture);

        // The presets and the off-the-beat key, per OS (FU4: Option on the Mac, Alt on Windows, Alt or Ctrl on Linux).
        var bars = items.Single(h => h.Text == "Loop 1, 2, 4, 8 bars");
        Assert.Equal(["⌘", "1", "8"], bars.Keys);
        Assert.Equal("to", bars.Joiner);
        Assert.Equal(["⇧", ","], items.Single(h => h.Text == "Halve, double the loop").Lead);
        Assert.Equal(["⌥"], items.Single(h => h.Text == "Off the beat (hold while setting)").Keys);
        HintFor(PlatformKind.Windows, out var win);
        Assert.Equal(["Alt"], win.Keys);
        // On Linux Ctrl bypasses a drag only (Ctrl+O stays Open Song), and the line says so.
        HintFor(PlatformKind.Linux, out var linux, "Off the beat (hold while dragging; Alt with I or O)");
        Assert.Equal(["Alt", "Ctrl"], linux.Keys);
        Assert.Equal("or", linux.Joiner);
        Assert.Equal("Option", SnapBypass.KeyName(PlatformKind.MacOS));
        Assert.Equal("Alt or Ctrl", SnapBypass.KeyName(PlatformKind.Linux));
        Assert.True(SnapBypass.IsHeld(PlatformKind.Linux, alt: false, ctrl: true));
        Assert.False(SnapBypass.IsHeld(PlatformKind.MacOS, alt: false, ctrl: true)); // Control-click is a right-click on the Mac
        Assert.True(SnapBypass.IsHeld(PlatformKind.Windows, alt: true, ctrl: false));
        Assert.False(SnapBypass.IsHeld(PlatformKind.Windows, alt: false, ctrl: true)); // Ctrl-drag is not a bypass on Windows

        // The loop button's tooltip names the same key.
        Assert.Equal("Hold Option while dragging an edge or pressing I or O to set it off the beat.", SnapBypass.Hint(PlatformKind.MacOS));
        Assert.Equal("Hold Alt while dragging an edge or pressing I or O to set it off the beat.", SnapBypass.Hint(PlatformKind.Windows));
        Assert.Equal("Hold Alt while pressing I or O, or Alt or Ctrl while dragging an edge, to set it off the beat.", SnapBypass.Hint(PlatformKind.Linux));

        static void HintFor(PlatformKind os, out ShortcutHint hint, string text = "Off the beat (hold while setting)") =>
            hint = ShortcutGroup.All(os).SelectMany(g => g.Items).Single(h => h.Text == text);
    }

    [Theory]
    // US: the keys as printed.
    [InlineData(",", ',', false, Shortcut.LoopBack)]
    [InlineData(".", '.', false, Shortcut.LoopForward)]
    [InlineData("<", ',', true, Shortcut.LoopHalve)]
    [InlineData(">", '.', true, Shortcut.LoopDouble)]
    // German: Shift with comma and period types ; and :, so the key's position decides.
    [InlineData(";", ',', true, Shortcut.LoopHalve)]
    [InlineData(":", '.', true, Shortcut.LoopDouble)]
    // French AZERTY: the period is behind Shift on another key, and < and > have their own key.
    [InlineData(".", null, true, Shortcut.LoopForward)]
    [InlineData("<", null, false, Shortcut.LoopHalve)]
    [InlineData(">", null, true, Shortcut.LoopDouble)]
    // Russian: the comma and period are on the slash key; the comma-position key types a letter and still moves the loop.
    [InlineData(",", null, true, Shortcut.LoopBack)]
    [InlineData(".", null, false, Shortcut.LoopForward)]
    [InlineData("б", ',', false, Shortcut.LoopBack)]
    // Nothing else is a loop key.
    [InlineData("m", null, false, null)]
    [InlineData(null, null, false, null)]
    public void The_loop_move_and_scale_keys_follow_what_the_key_types_then_its_position(string? symbol, char? key, bool shift, Shortcut? expected) =>
        Assert.Equal(expected, ShortcutKeys.LoopPunctuation(symbol, key, shift));

    [Fact]
    public void The_shortcuts_sheet_splits_its_groups_into_two_columns_and_opens_once()
    {
        var sheet = new ShortcutsViewModel();
        Assert.Equal(["Playback", "Loop and tempo"], sheet.LeftColumn.Select(g => g.Title));
        Assert.Equal(["Mixer", "Window"], sheet.RightColumn.Select(g => g.Title));
        var changes = 0;
        sheet.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(sheet.IsOpen)) changes++; };
        sheet.Open();
        sheet.Open();
        Assert.True(sheet.IsOpen);
        Assert.Equal(1, changes);
        sheet.Close();
        Assert.False(sheet.IsOpen);
    }
}
