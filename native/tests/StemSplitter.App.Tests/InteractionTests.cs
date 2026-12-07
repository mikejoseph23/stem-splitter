using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using StemSplitter.App.Controls;
using StemSplitter.App.Views;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>Fader drag and reset, the keyboard shortcuts, file drop and the seek bar, driven through real input events.</summary>
public class InteractionTests
{
    private static async Task<UiHarness> Loaded()
    {
        var ui = new UiHarness();
        await ui.Vm.OpenPath("/music/Song.mp3");
        ui.Advance(3);
        return ui;
    }

    private static FaderControl StripFader(UiHarness ui, int index) =>
        ui.Window.GetVisualDescendants().OfType<StripView>().ElementAt(index).GetVisualDescendants().OfType<FaderControl>().Single();

    private static Point CapCenter(UiHarness ui, FaderControl fader)
    {
        var travel = fader.Bounds.Height - fader.CapHeight;
        var y = fader.CapHeight / 2 + (1 - fader.DisplayPosition) * travel;
        var x = 34 + (fader.Bounds.Width - 34) / 2;
        return fader.TranslatePoint(new Point(x, y), ui.Window)!.Value;
    }

    [AvaloniaFact]
    public async Task Dragging_a_fader_down_lowers_the_stem_gain()
    {
        var ui = await Loaded();
        var fader = StripFader(ui, 1);
        var start = CapCenter(ui, fader);

        ui.Window.MouseDown(start, MouseButton.Left);
        ui.Window.MouseMove(start + new Point(0, 40));
        ui.Window.MouseMove(start + new Point(0, 80));
        ui.Window.MouseUp(start + new Point(0, 80), MouseButton.Left);
        ui.Pump();

        var bass = ui.Mock.Current.Stems.Single(s => s.Name == "bass");
        Assert.True(bass.GainDb < -3, $"bass is at {bass.GainDb} dB");
        Assert.Equal(bass.GainDb, ui.Vm.Strips[1].GainDb);
        Assert.Equal(0, ui.Mock.Current.Stems[0].GainDb); // only that strip moved
    }

    [AvaloniaFact]
    public async Task A_held_fader_cap_stays_under_the_pointer_when_an_older_gain_arrives()
    {
        var ui = await Loaded();
        var fader = StripFader(ui, 1);
        var start = CapCenter(ui, fader);

        ui.Window.MouseDown(start, MouseButton.Left);
        ui.Window.MouseMove(start + new Point(0, 60));
        var held = fader.DisplayPosition;
        var heldDb = fader.Value;
        Assert.True(heldDb < -3);

        // The player's state from before the move reaches the strip (what a slow round trip looks like).
        ui.Vm.Strips[1].Apply(new StemSnapshot("bass", 0, false, false), anySolo: false);
        ui.Pump();
        Assert.Equal(held, fader.DisplayPosition, 9);    // the cap did not jump back to 0 dB under the pointer

        ui.Window.MouseMove(start + new Point(0, 70));    // and it keeps following the pointer from where it is
        Assert.True(fader.DisplayPosition < held);
        ui.Window.MouseUp(start + new Point(0, 70), MouseButton.Left);
        ui.Pump();
        Assert.Equal(FaderLaw.DbToPosition(fader.Value), fader.DisplayPosition, 9);
        Assert.Equal(fader.Value, ui.Mock.Current.Stems[1].GainDb);
    }

    [AvaloniaFact]
    public async Task Small_moves_near_unity_snap_to_zero_and_shift_is_fine()
    {
        var ui = await Loaded();
        var fader = StripFader(ui, 0);
        var start = CapCenter(ui, fader);

        ui.Window.MouseDown(start, MouseButton.Left);
        ui.Window.MouseMove(start + new Point(0, 1));
        ui.Window.MouseUp(start + new Point(0, 1), MouseButton.Left);
        Assert.Equal(0, ui.Vm.Strips[0].GainDb); // the soft detent at unity

        // Two presses on the same spot are a double-click unless they are far enough apart. The headless platform used to
        // be slow enough to separate them by itself (the meters kept it rendering); now that a settled meter draws nothing,
        // they would land milliseconds apart, so the test waits out the double-click time.
        ui.Settle(0.6);
        ui.Window.MouseDown(start, MouseButton.Left, RawInputModifiers.Shift);
        ui.Window.MouseMove(start + new Point(0, 30), RawInputModifiers.Shift);
        ui.Window.MouseUp(start + new Point(0, 30), MouseButton.Left, RawInputModifiers.Shift);
        Assert.InRange(ui.Vm.Strips[0].GainDb, -3, -0.1);
    }

    [AvaloniaFact]
    public async Task Double_clicking_a_fader_resets_it_to_zero()
    {
        var ui = await Loaded();
        ui.Vm.Strips[2].GainDb = -20;
        ui.Pump();
        var fader = StripFader(ui, 2);
        var at = CapCenter(ui, fader);

        // The headless platform takes most of a second to process one click (it renders each frame with Skia) and
        // reports no click count, so the fader's own double-click window is widened for this test.
        fader.DoubleClickTime = TimeSpan.FromSeconds(5);
        ui.Window.MouseDown(at, MouseButton.Left);
        ui.Window.MouseUp(at, MouseButton.Left);
        ui.Window.MouseDown(at, MouseButton.Left);
        ui.Window.MouseUp(at, MouseButton.Left);
        ui.Pump();

        Assert.Equal(0, fader.Value);
        Assert.Equal(0, ui.Mock.Current.Stems[2].GainDb);
    }

    [AvaloniaFact]
    public async Task Space_plays_even_when_a_button_has_focus()
    {
        var ui = await Loaded();
        var picked = 0;
        ui.Vm.PickFile = () => { picked++; return Task.FromResult<string?>(null); };
        var open = ui.Find<Button>("OpenButton");
        open.Focus();
        Assert.True(open.IsFocused);

        ui.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        ui.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        ui.Pump();

        Assert.Equal(PlayerStatus.Playing, ui.Mock.Current.Status);
        Assert.Equal(0, picked); // the focused button was not pressed
    }

    [AvaloniaFact]
    public async Task Number_keys_mute_and_shift_solos_and_zero_clears()
    {
        var ui = await Loaded();
        ui.Window.KeyPress(Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, "2");
        Assert.True(ui.Mock.Current.Stems[1].Mute);

        ui.Window.KeyPress(Key.D4, RawInputModifiers.Shift, PhysicalKey.Digit4, "$");
        Assert.True(ui.Mock.Current.Stems[3].Solo);
        ui.Pump();
        Assert.Contains("implied", ui.Window.GetVisualDescendants().OfType<StripView>().First().Classes);

        ui.Window.KeyPress(Key.D0, RawInputModifiers.None, PhysicalKey.Digit0, "0");
        Assert.All(ui.Mock.Current.Stems, s => Assert.False(s.Mute || s.Solo));

        // French AZERTY under X11: the top row types é without Shift and reports no digit key; its position decides.
        ui.Window.KeyPress(Key.None, RawInputModifiers.None, PhysicalKey.Digit2, "é");
        Assert.True(ui.Mock.Current.Stems[1].Mute);
    }

    [AvaloniaFact]
    public async Task Arrows_seek_L_opens_the_library_and_escape_closes_it()
    {
        var ui = await Loaded();
        ui.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.Equal(5, ui.Mock.Current.Position, 3);
        ui.Window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Assert.Equal(0, ui.Mock.Current.Position, 3);

        ui.Window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.L, "l");
        ui.Pump();
        Assert.True(ui.Vm.Library.IsOpen);
        Assert.Contains("open", ui.Find<Border>("Scrim").Classes);

        ui.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        ui.Pump();
        Assert.False(ui.Vm.Library.IsOpen);
    }

    [AvaloniaFact]
    public async Task Dropping_a_file_opens_it()
    {
        var ui = new UiHarness();
        // A real (empty) file, so the storage item is the platform's own, as a drop from Finder would be.
        var dir = Directory.CreateTempSubdirectory("stem-drop").FullName;
        var path = System.IO.Path.Combine(dir, "Dropped Song.wav");
        await File.WriteAllBytesAsync(path, []);
        var file = await ui.Window.StorageProvider.TryGetFileFromPathAsync(path);
        Assert.NotNull(file);
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        var center = new Point(ui.Window.Width / 2, ui.Window.Height / 2);

        ui.Window.DragDrop(center, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Pump();
        Assert.True(ui.Vm.IsDragOver);
        Assert.Contains("dragging", ui.Window.Classes);

        ui.Window.DragDrop(center, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        ui.Pump();
        Assert.False(ui.Vm.IsDragOver);
        Assert.Equal("Dropped Song", ui.Mock.Current.Track?.Title);
        Assert.True(ui.Vm.IsDeckView);
    }

    [AvaloniaFact]
    public async Task Shift_dragging_the_seek_bar_sets_a_loop_and_dragging_its_edge_moves_it()
    {
        var ui = await Loaded();
        var wave = ui.Find<WaveformControl>("Waveform");
        ui.Settle(0.1);
        Point At(double f) => wave.TranslatePoint(new Point(wave.Bounds.Width * f, wave.Bounds.Height / 2), ui.Window)!.Value;
        var duration = ui.Mock.Current.Duration;

        ui.Window.MouseDown(At(0.2), MouseButton.Left, RawInputModifiers.Shift);
        ui.Window.MouseMove(At(0.3), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
        ui.Window.MouseMove(At(0.4), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
        ui.Window.MouseUp(At(0.4), MouseButton.Left, RawInputModifiers.Shift);
        ui.Pump();
        // Both ends land on the nearest beat of the mock's grid (120 bpm), a beat being 0.5 s.
        var loop = ui.Mock.Current.Loop!;
        Assert.Equal(duration * 0.2, loop.Start, 0.3);
        Assert.Equal(duration * 0.4, loop.End, 0.3);
        Assert.Equal(LoopSnap.Beat, loop.Snap);
        Assert.Equal(0, ui.Mock.Current.Position, 3); // a loop drag does not seek
        Assert.True(wave.HasLoop);
        Assert.Contains("on", ui.Find<Button>("LoopButton").Classes);

        // Grab the end edge and pull it out.
        var edge = wave.TranslatePoint(new Point(wave.Bounds.Width * loop.End / duration, wave.Bounds.Height / 2), ui.Window)!.Value;
        ui.Window.MouseDown(edge, MouseButton.Left);
        ui.Window.MouseMove(At(0.5), RawInputModifiers.LeftMouseButton);
        ui.Window.MouseUp(At(0.5), MouseButton.Left);
        ui.Pump();
        Assert.Equal(loop.Start, ui.Mock.Current.Loop!.Start, 6); // the edge not dragged stays exactly where it was
        Assert.Equal(duration * 0.5, ui.Mock.Current.Loop!.End, 0.3);

        // R turns it off, Shift R clears it.
        ui.Window.KeyPress(Key.R, RawInputModifiers.None, PhysicalKey.R, "r");
        Assert.False(ui.Mock.Current.Loop!.On);
        ui.Window.KeyPress(Key.R, RawInputModifiers.Shift, PhysicalKey.R, "R");
        Assert.Null(ui.Mock.Current.Loop);
    }

    [AvaloniaFact]
    public async Task Clicking_the_seek_bar_seeks_and_its_geometry_is_built_once()
    {
        var ui = await Loaded();
        var wave = ui.Find<WaveformControl>("Waveform");
        ui.Settle(0.1);
        var builds = wave.GeometryBuilds;
        Assert.True(builds >= 1);

        var p = wave.TranslatePoint(new Point(wave.Bounds.Width * 0.5, wave.Bounds.Height / 2), ui.Window)!.Value;
        ui.Window.MouseDown(p, MouseButton.Left);
        ui.Window.MouseUp(p, MouseButton.Left);
        ui.Pump();
        Assert.Equal(ui.Mock.Current.Duration * 0.5, ui.Mock.Current.Position, 0);

        await ui.Vm.TogglePlay();
        for (var i = 0; i < 10; i++) { ui.Advance(0.2); ui.Settle(0.02); }
        Assert.Equal(builds, wave.GeometryBuilds); // the playhead moved, the bars were not rebuilt
    }

    [AvaloniaFact]
    public async Task Every_surface_keeps_its_hit_targets_at_laptop_size()
    {
        var ui = new UiHarness(1024, 680);
        await ui.Vm.OpenPath("/m/a.mp3");
        ui.Advance(2);
        foreach (var strip in ui.Window.GetVisualDescendants().OfType<StripView>())
        {
            Assert.True(strip.Bounds.Width >= 116, $"strip is {strip.Bounds.Width} wide");
            foreach (var key in strip.GetVisualDescendants().OfType<Button>()) Assert.True(key.Bounds.Height >= 56);
        }
        Assert.True(ui.Find<Button>("PlayButton").Bounds.Height >= 74);
        var deck = ui.Find<Control>("Deck");
        Assert.True(deck.Bounds.Right <= ui.Window.Bounds.Width);
    }
}
