#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.ViewModels.Tests;

/// <summary>
/// The 2.0.1 window: settings in four panes, the device line, the shortcuts sheet, export (sheet, menu, library), and
/// app icons in the Live audio drawer. Against <see cref="MockSession"/>.
/// </summary>
public class WindowFeatureTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static (MockSession Mock, MainWindowViewModel Vm) Make(WindowServices? services = null, MockScenario? scenario = null)
    {
        var mock = new MockSession(scenario, () => Now);
        var vm = new MainWindowViewModel(mock, mock, new ImmediateDispatcher(), mock.Scenario, () => Now, gainInterval: TimeSpan.Zero, services: services);
        return (mock, vm);
    }

    private static WindowServices WithM4a(string folder = "/Users/me/Music/Stem Splitter") =>
        new() { M4a = Capability.Yes, M4aBitsPerSecond = 256_000, ExportFolder = folder };

    // ---------------------------------------------------------------- settings panes

    [Fact]
    public async Task Settings_has_four_panes_in_order_and_opens_where_it_is_asked()
    {
        var (_, vm) = Make();
        Assert.Equal([SettingsPane.General, SettingsPane.Audio, SettingsPane.LiveAudio, SettingsPane.ModelAndSongs], vm.Settings.Panes.Select(p => p.Pane));
        Assert.Equal(["General", "Audio", "Live audio", "Model and songs"], vm.Settings.Panes.Select(p => p.Title));

        await vm.Settings.Open();
        Assert.True(vm.Settings.IsGeneralPane);
        Assert.Equal("General", vm.Settings.PaneHeading);

        vm.Settings.ShowPaneCommand.Execute(SettingsPane.LiveAudio);
        Assert.True(vm.Settings.IsLiveAudioPane);
        Assert.Equal([false, false, true, false], vm.Settings.Panes.Select(p => p.IsSelected));
        await vm.Settings.Close();

        await vm.OpenAudioSettings(); // the device line
        Assert.True(vm.Settings.IsOpen);
        Assert.True(vm.Settings.IsAudioPane);
        Assert.Equal([false, true, false, false], vm.Settings.Panes.Select(p => p.IsSelected));
    }

    [Fact]
    public async Task First_run_opens_on_the_model_pane()
    {
        var (_, vm) = Make(scenario: new MockScenario { FirstRun = true });
        await vm.InitializeAsync();
        Assert.True(vm.Settings.IsOpen);
        Assert.True(vm.Settings.IsFirstRun);
        Assert.True(vm.Settings.IsModelPane);
    }

    // ---------------------------------------------------------------- device line

    [Fact]
    public async Task The_device_line_names_the_input_strips_device_and_the_output_in_use()
    {
        var (_, vm) = Make();
        await vm.InitializeAsync();
        Assert.True(vm.HasOutputDevice);
        Assert.False(string.IsNullOrEmpty(vm.OutputDeviceName));

        vm.Input.Device = vm.Input.Devices.First();
        Assert.True(vm.HasInputDevice);
        Assert.Equal(vm.Input.Devices.First(), vm.InputDeviceName);

        await vm.Settings.Open();
        var other = vm.Settings.OutputDevices.First(d => d != vm.OutputDeviceName);
        vm.Settings.OutputDevice = other;
        Assert.Equal(other, vm.OutputDeviceName);
    }

    // ---------------------------------------------------------------- shortcuts

    [Fact]
    public async Task Question_mark_opens_the_shortcuts_sheet_Esc_closes_it_and_live_marks_song_only_keys()
    {
        var (_, vm) = Make();
        Assert.True(vm.HandleShortcut(Shortcut.ShowShortcuts));
        Assert.True(vm.Shortcuts.IsOpen);
        Assert.True(vm.IsOverlayOpen);
        Assert.False(vm.HandleShortcut(Shortcut.PlayPause)); // keys wait under a sheet
        Assert.True(vm.HandleShortcut(Shortcut.Close));
        Assert.False(vm.Shortcuts.IsOpen);

        Assert.False(vm.Shortcuts.MarkSongOnly);
        await vm.Live.StartSimulated("/music/fixture.wav");
        Assert.True(vm.IsLiveView);
        Assert.True(vm.Shortcuts.MarkSongOnly);
    }

    // ---------------------------------------------------------------- export

    [Fact]
    public async Task Export_waits_until_the_song_is_fully_separated_and_says_why()
    {
        var (mock, vm) = Make(WithM4a());
        Assert.False(vm.CanExportCurrent);
        Assert.Equal("Open a song to export its stems.", vm.ExportCurrentTip);

        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(1.5);
        Assert.False(vm.CanExportCurrent);
        Assert.Equal("Stems can be exported once the song is fully separated.", vm.ExportCurrentTip);
        Assert.True(vm.HandleShortcut(Shortcut.ExportStems));
        Assert.False(vm.Export.IsOpen);
        Assert.Equal(vm.ExportCurrentTip, vm.AlertText);

        mock.Advance(400);
        Assert.True(vm.CanExportCurrent);
        Assert.True(vm.ExportCurrentCommand.CanExecute(null));
        Assert.True(vm.HandleShortcut(Shortcut.ExportStems));
        Assert.True(vm.Export.IsOpen);
        Assert.Equal("Practice Track", vm.Export.Title);
    }

    [Fact]
    public async Task The_export_sheet_starts_with_WAV_and_every_stem_estimates_the_size_and_exports_what_is_chosen()
    {
        var (mock, vm) = Make(WithM4a("/Users/me/Music/Stem Splitter"));
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(400);
        vm.ExportCurrent();
        var sheet = vm.Export;
        var track = mock.Current.Track!;

        Assert.True(sheet.IsWav);
        Assert.All(sheet.Stems, s => Assert.True(s.IsOn));
        Assert.Equal(track.Sources, sheet.Stems.Select(s => s.Name));
        Assert.Equal(["Drums", "Bass", "Other", "Vocals"], sheet.Stems.Select(s => s.Label));
        Assert.Equal("Music › Stem Splitter › Practice Track", sheet.FolderDisplay);
        var wavBytes = 4 * (44 + (long)Math.Round(track.Duration * 44100) * 4);
        Assert.Equal($"4 files, about {ExportViewModel.Size(wavBytes)}", sheet.SizeText);

        sheet.ChooseFormatCommand.Execute("m4a");
        Assert.True(sheet.IsM4a);
        Assert.Contains("256 kbps", sheet.FormatNote);
        sheet.Stems[0].IsOn = false;
        sheet.Stems[2].IsOn = false;
        Assert.StartsWith("2 files, about ", sheet.SizeText);

        await sheet.ExportCommand.ExecuteAsync(null);
        var (id, format, stems, folder, mix) = mock.LastExport!.Value;
        Assert.False(mix);
        Assert.Equal(track.Id, id);
        Assert.Equal("m4a", format);
        Assert.Equal(["bass", "vocals"], stems);
        Assert.Equal(Path.Combine("/Users/me/Music/Stem Splitter", "Practice Track"), folder);
        Assert.True(sheet.IsDone);
        Assert.Equal("2 stems saved in Practice Track.", sheet.DoneText);
        Assert.Equal("Done", sheet.CancelText);

        await sheet.ShowInFolderCommand.ExecuteAsync(null);
        Assert.Equal(folder, mock.LastReveal);

        foreach (var s in sheet.Stems) s.IsOn = false;
        Assert.Equal("Choose at least one stem.", sheet.SizeText);
        Assert.False(sheet.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task One_mixed_file_shows_its_name_is_exported_as_one_and_is_off_again_the_next_time()
    {
        var (mock, vm) = Make(WithM4a("/Users/me/Music/Stem Splitter"));
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(400);
        vm.ExportCurrent();
        var sheet = vm.Export;
        Assert.True(sheet.IsSeparate);
        Assert.Equal("Each stem in its own file.", sheet.FilesNote);
        Assert.Null(sheet.MixedName);

        sheet.ChooseFilesCommand.Execute("mixed");
        Assert.Equal("Untick a stem to leave it out. Faders, speed and key are not applied.", sheet.FilesNote);
        Assert.Equal("Practice Track (all stems).wav", sheet.MixedName);
        var changed = new List<string?>();
        sheet.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        sheet.Stems[3].IsOn = false;
        Assert.Contains(nameof(sheet.MixedNameEnding), changed);
        Assert.Equal("Practice Track (no vocals).wav", sheet.MixedName);
        Assert.Equal(("Practice Track", " (no vocals).wav"), (sheet.MixedNameStart, sheet.MixedNameEnding));
        Assert.StartsWith("1 file, about ", sheet.SizeText);

        await sheet.ExportCommand.ExecuteAsync(null);
        Assert.True(mock.LastExport!.Value.Mix);
        Assert.Equal(["drums", "bass", "other"], mock.LastExport!.Value.Stems);
        Assert.Equal("Mixed file saved in Practice Track.", sheet.DoneText);

        // "Saved" is about that file: another choice takes it away.
        sheet.Stems[3].IsOn = true;
        Assert.False(sheet.IsDone);
        await sheet.ExportCommand.ExecuteAsync(null);
        Assert.True(sheet.IsDone);
        sheet.ChooseFormatCommand.Execute("m4a");
        Assert.False(sheet.IsDone);
        Assert.Equal("Practice Track (all stems).m4a", sheet.MixedName);
        await sheet.ExportCommand.ExecuteAsync(null);
        sheet.ChooseFilesCommand.Execute("separate");
        Assert.False(sheet.IsDone);
        sheet.ChooseFilesCommand.Execute("mixed");

        foreach (var s in sheet.Stems) s.IsOn = false;
        Assert.Null(sheet.MixedName);
        Assert.Equal("Choose at least one stem.", sheet.SizeText);
        Assert.False(sheet.ExportCommand.CanExecute(null));

        sheet.Close();
        vm.ExportCurrent();
        Assert.True(sheet.IsSeparate);
        Assert.All(sheet.Stems, s => Assert.True(s.IsOn));
    }

    [Fact]
    public async Task MP3_is_exported_with_ffmpeg_and_without_it_opens_the_guide_which_picks_MP3_once_ffmpeg_is_there()
    {
        var (mock, vm) = Make(WithM4a());
        mock.Scenario.FFmpegMissing = true;
        await vm.OpenPath("/music/Practice Track.mp3");
        mock.Advance(400);
        vm.ExportCurrent();
        var sheet = vm.Export;

        await sheet.ChooseFormatCommand.ExecuteAsync("mp3");
        Assert.True(vm.Guide.IsOpen);
        Assert.True(vm.Guide.IsForExport);
        Assert.True(vm.Guide.NeedsHomebrew);
        Assert.StartsWith("Saving MP3 files needs ffmpeg", vm.Guide.Body);
        Assert.True(sheet.IsWav);

        // Esc goes back to the export, with the format as it was.
        Assert.True(vm.HandleShortcut(Shortcut.Close));
        Assert.False(vm.Guide.IsOpen);
        Assert.True(sheet.IsOpen);
        Assert.True(sheet.IsWav);

        await sheet.ChooseFormatCommand.ExecuteAsync("mp3");
        await vm.Guide.CheckAgainCommand.ExecuteAsync(null);
        Assert.True(vm.Guide.HasNote);
        mock.Scenario.FFmpegMissing = false; // installed meanwhile; no restart
        await vm.Guide.CheckAgainCommand.ExecuteAsync(null);
        Assert.False(vm.Guide.IsOpen);
        Assert.True(sheet.IsOpen);
        Assert.True(sheet.IsMp3);
        Assert.Contains("320 kbps", sheet.FormatNote);

        await sheet.ExportCommand.ExecuteAsync(null);
        Assert.Equal("mp3", mock.LastExport!.Value.Format);

        // With ffmpeg there, the button just picks MP3.
        await sheet.ChooseFormatCommand.ExecuteAsync("wav");
        await sheet.ChooseFormatCommand.ExecuteAsync("mp3");
        Assert.True(sheet.IsMp3);
        Assert.False(vm.Guide.IsOpen);
    }

    [Fact]
    public async Task Without_an_OS_encoder_M4A_cannot_be_chosen_and_its_tooltip_says_why()
    {
        var (mock, vm) = Make(new WindowServices { M4a = Capability.No("Linux shows a plain tile."), M4aBitsPerSecond = 0, ExportFolder = "/tmp" });
        await vm.OpenPath("/music/Song.mp3");
        mock.Advance(400);
        vm.ExportCurrent();
        Assert.False(vm.Export.CanChooseM4a);
        vm.Export.ChooseFormatCommand.Execute("m4a");
        Assert.True(vm.Export.IsWav);
        Assert.Equal("Linux shows a plain tile.", vm.Export.M4aTip);
    }

    [Fact]
    public async Task A_picked_folder_is_where_the_stems_go()
    {
        var (mock, vm) = Make(WithM4a());
        await vm.OpenPath("/music/Song.mp3");
        mock.Advance(400);
        vm.ExportCurrent();
        vm.Export.PickFolder = start => Task.FromResult<string?>("/Volumes/Work/Bounces");
        await vm.Export.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Equal("/Volumes/Work/Bounces", vm.Export.Folder);
        Assert.Equal("Work › Bounces › Song", vm.Export.FolderDisplay);
    }

    [Theory]
    [InlineData(820_000L, "820 KB")]
    [InlineData(129_400_000L, "129 MB")]
    [InlineData(1_440_000_000L, "1.4 GB")]
    public void Sizes_read_the_way_people_read_them(long bytes, string expected) => Assert.Equal(expected, ExportViewModel.Size(bytes));

    // ---------------------------------------------------------------- library menu

    [Fact]
    public async Task A_library_songs_menu_exports_only_finished_songs_and_shows_the_file()
    {
        var (mock, vm) = Make(WithM4a());
        await vm.OpenPath("/music/Song.mp3");
        mock.Advance(400);
        await vm.Library.Refresh();
        var item = vm.Library.Items.First();
        Assert.True(item.ExportCommand.CanExecute(null));
        Assert.Null(item.ExportTip);
        Assert.Equal("Show in Finder", item.RevealText.Replace("File Explorer", "Finder").Replace("the file manager", "Finder"));

        await item.ExportCommand.ExecuteAsync(null);
        Assert.True(vm.Export.IsOpen);
        vm.Export.Close();

        await item.RevealCommand.ExecuteAsync(null);
        Assert.Equal(item.Track.Id, mock.LastReveal);
    }

    // ---------------------------------------------------------------- app icons

    private sealed class CountingIcons : IAppIcons
    {
        public int Reads;
        public Capability Availability => Capability.Yes;

        public AppIcon? For(CaptureTarget target, int pixels)
        {
            Interlocked.Increment(ref Reads);
            return target.Kind == CaptureKind.App ? new AppIcon(pixels, pixels, new byte[pixels * pixels * 4]) : null;
        }
    }

    [Fact]
    public async Task Apps_in_the_Live_audio_drawer_get_their_icon_once_and_System_and_devices_keep_their_line_icons()
    {
        var icons = new CountingIcons();
        var (_, vm) = Make(new WindowServices { AppIcons = icons });
        await vm.Live.OpenPicker();
        var apps = vm.Live.Apps.Concat(vm.Live.IdleApps).ToList();
        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.True(a.HasIcon));
        Assert.All(vm.Live.SystemSources.Concat(vm.Live.Inputs), s => Assert.False(s.HasIcon));
        Assert.Equal(apps.Count, icons.Reads);

        await vm.Live.OpenPicker(); // read again: the icons are kept
        Assert.Equal(apps.Count, icons.Reads);
        Assert.All(vm.Live.Apps, a => Assert.True(a.HasIcon));

        await vm.Live.Apps[0].StartCommand.ExecuteAsync(null);
        Assert.True(vm.IsLiveView);
        Assert.True(vm.Live.HasSourceIcon);
    }

    [Fact]
    public async Task Without_icons_every_app_shows_the_plain_tile()
    {
        var (_, vm) = Make(new WindowServices { AppIcons = new UnsupportedAppIcons("No icons here.") });
        await vm.Live.OpenPicker();
        Assert.All(vm.Live.Apps, a => { Assert.False(a.HasIcon); Assert.True(a.ShowAppTile); });
        Assert.All(vm.Live.SystemSources, s => Assert.False(s.ShowAppTile));
    }
}
