using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.TestSupport;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Sharing is off until the person says so: nothing is made and nothing moves before that. Every folder is a temporary one the
/// test names.
/// </summary>
public class LibrarySharingTests : IDisposable
{
    private const string A = "0123456789abcdef-htdemucs", B = "fedcba9876543210-htdemucs";
    private readonly TempDir _temp = new("stem-share");

    public void Dispose() => _temp.Dispose();

    private string Older => _temp.Combine("older");
    private string Shared => Path.Combine(_temp.Combine("music"), "shared");
    private string SharingOn => Path.Combine(Shared, "sharing-on");

    private sealed class Drive : PortableLibraryFiles
    {
        public bool Same { get; set; } = true;
        public long? Free { get; set; }
        public override bool SameDrive(string from, string to) => Same;
        public override long? FreeBytes(string folder) => Free;
    }

    private sealed class FakeRelauncher : IAppRelauncher
    {
        public Capability Supported { get; init; } = Capability.Yes;
        public bool Fails { get; init; }
        public List<bool> Behind { get; } = [];
        public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false)
        {
            Assert.Empty(changes);
            Behind.Add(behind);
            if (Fails) throw new IOException("no");
        }
    }

    private void MakeOlder()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Shared)!);
        using var library = new StemLibrary(Older);
        LibraryKit.MakeComplete(library, _temp.Path, A);
        LibraryKit.MakeComplete(library, _temp.Path, B, pinned: true, seed: 2);
    }

    /// <summary>What Play Music Online leaves when it runs first: a library, and a song that nobody has split.</summary>
    private void MakeByOtherApp()
    {
        using var library = new StemLibrary(Shared, new StemLibraryOptions { Layout = LibraryLayout.Shared });
        library.AddSong(new NewSong("00000000deadbeef-htdemucs", LibraryKit.WriteSource(_temp.Path, "d.mp3", "d"), "From another app"));
    }

    private LibraryPlace Choose(bool moves = true, Drive? drive = null) => LibraryPlace.Choose(Shared, Older, moves, drive ?? new Drive());

    private LibrarySharing Sharing(Drive? drive = null, bool otherApp = true, bool allowed = true) =>
        new(Choose(drive: drive), otherApp, allowed, drive ?? new Drive());

    /// <summary>Every file and folder below, with times and sizes: nothing may change.</summary>
    private static string[] Everything(string folder) => !Directory.Exists(folder) ? [] :
        new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .Select(f => $"{Path.GetRelativePath(folder, f.FullName)} {(f is FileInfo file ? file.Length + " " + file.LastWriteTimeUtc.Ticks : "")}").Order(StringComparer.Ordinal).ToArray();

    // --------------------------------------------------------------------------- off

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Off_uses_the_older_folder_makes_nothing_and_moves_nothing(bool otherAppWasFirst, bool moves)
    {
        MakeOlder();
        if (otherAppWasFirst) MakeByOtherApp();
        string[] older = Everything(Older), shared = Everything(Path.GetDirectoryName(Shared)!);

        var place = Choose(moves);
        Assert.Equal((Older, false, null, null, false), (place.Root, place.IsShared, place.MoveFrom, place.Problem, place.Sharing));
        Assert.Equal(Shared, place.SharedRoot); // where another app looks for this one
        new LibrarySharing(place, true, true).Restore();
        using (var mover = new LibraryMover(place))
        {
            mover.Start();
            await mover.Finished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        }
        Assert.Equal(older, Everything(Older));
        Assert.Equal(shared, Everything(Path.GetDirectoryName(Shared)!));
    }

    [Fact]
    public void Checking_and_counting_leave_nothing_behind()
    {
        MakeOlder();
        var sharing = Sharing();
        string[] before = Everything(_temp.Path);
        sharing.Check();
        Assert.Equal(2, sharing.ToMove().Songs);
        Assert.True(sharing.ToMove().Bytes > 0);
        Assert.Equal("off", sharing.WhyOff());
        Assert.Equal(before, Everything(_temp.Path));
        Assert.Equal((SharingState.Off, true), (sharing.State, sharing.CanTurnOn));
    }

    [Fact]
    public void Even_told_to_move_the_mover_makes_no_folder_while_sharing_is_off()
    {
        MakeOlder();
        using var mover = new LibraryMover(new LibraryPlace(Shared, true, Older, MoveFrom: Older));
        Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        Assert.False(Directory.Exists(Shared));
    }

    // --------------------------------------------------------------------------- what counts as on

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("folder", false)]
    [InlineData("added", false)]
    [InlineData("file", true)]
    [InlineData("split", true)]
    public void On_is_the_file_or_a_song_with_a_meta_json(string there, bool on)
    {
        MakeOlder();
        switch (there)
        {
            case "folder": Directory.CreateDirectory(Path.Combine(Shared, "songs")); break;
            case "added": MakeByOtherApp(); break;
            case "file": Directory.CreateDirectory(Shared); File.WriteAllBytes(SharingOn, []); break;
            case "split":
                using (var library = new StemLibrary(Shared, new StemLibraryOptions { Layout = LibraryLayout.Shared })) LibraryKit.MakeComplete(library, _temp.Path, A);
                break;
        }
        var place = Choose();
        Assert.Equal((on, on, on ? Older : null), (place.Sharing, place.IsShared, place.MoveFrom));
    }

    [Fact]
    public void A_lost_file_is_put_back_only_where_songs_are_shared_and_by_a_build_that_may_move_them()
    {
        using (var library = new StemLibrary(Shared, new StemLibraryOptions { Layout = LibraryLayout.Shared })) LibraryKit.MakeComplete(library, _temp.Path, A);
        Sharing(allowed: false).Restore();
        Assert.False(File.Exists(SharingOn));
        Sharing().Restore();
        Assert.True(File.Exists(SharingOn));
    }

    // --------------------------------------------------------------------------- turning on

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Turning_on_makes_the_library_and_moves_at_the_next_start_only(bool otherAppWasFirst)
    {
        MakeOlder();
        if (otherAppWasFirst) MakeByOtherApp();
        string[] songs = Everything(Older);
        var sharing = Sharing();
        var told = new List<bool>();
        sharing.TurnedOn += told.Add;
        sharing.TurnOn();
        sharing.TurnOn(byAllowing: true); // again changes nothing
        Assert.Equal([false], told);
        Assert.Equal((SharingState.TurnedOn, false), (sharing.State, sharing.CanTurnOn));
        Assert.True(File.Exists(SharingOn) && File.Exists(Path.Combine(Shared, "library.json")) && File.Exists(Path.Combine(Shared, "Read me.txt")));
        Assert.Equal(songs, Everything(Older));

        var next = Choose();
        Assert.Equal((Shared, Older), (next.Root, next.MoveFrom));
        using var mover = new LibraryMover(next);
        Assert.Equal([A, B], mover.RunOnce(TestContext.Current.CancellationToken).Moved.Order());
        Assert.Equal(new MoveProgress(2, 2, false, 0), mover.Progress);
    }

    [Fact]
    public void Stopped_before_the_file_is_written_it_is_still_off()
    {
        MakeOlder();
        StemLibrary.CreateLibraryFiles(Shared); // everything TurnOn does before its last step
        Assert.False(Choose().Sharing);
        Sharing().TurnOn();
        Assert.True(Choose().Sharing);
    }

    [Fact]
    public void Too_little_space_a_newer_library_or_no_access_refuse_and_change_nothing()
    {
        MakeOlder();
        var drive = new Drive { Same = false, Free = 1 };
        var sharing = Sharing(drive);
        string Refused(LibrarySharing s)
        {
            string[] before = Everything(_temp.Path);
            var e = Assert.Throws<SharingRefusedException>(() => s.TurnOn());
            Assert.Equal(before, Everything(_temp.Path));
            Assert.Equal(SharingState.Off, s.State);
            return e.Code;
        }
        Assert.Equal(SharingRefusedException.DiskFull, Refused(sharing));
        Assert.Equal("disk_full", sharing.WhyOff());
        drive.Free = long.MaxValue;
        Assert.Equal("off", sharing.WhyOff()); // as it is now, not the old failure

        Directory.CreateDirectory(Shared);
        File.WriteAllText(Path.Combine(Shared, "library.json"), """{"library_format": 99, "min_reader": 3, "min_writer": 99}""");
        Assert.Equal(SharingRefusedException.NewerFormat, Refused(sharing));
        Assert.Equal("newer_format", sharing.WhyOff());
        File.WriteAllText(Path.Combine(Shared, "library.json"), "{");
        Assert.Equal(SharingRefusedException.Damaged, Refused(sharing));
        Assert.Equal("off", sharing.WhyOff());
        File.Delete(Path.Combine(Shared, "library.json"));

        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(Shared, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(SharingRefusedException.NoAccess, Refused(sharing));
            Assert.Equal("no_access", sharing.WhyOff());
        }
        finally { File.SetUnixFileMode(Shared, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        sharing.TurnOn();
    }

    [Fact]
    public void Linux_a_named_folder_and_a_build_from_source_cannot_turn_it_on()
    {
        MakeOlder();
        var linux = Sharing(otherApp: false);
        var source = Sharing(allowed: false);
        var named = new LibrarySharing(new LibraryPlace(Older, false), true, true);
        Assert.Equal((SharingState.Unsupported, SharingState.Off, SharingState.FolderNamed), (linux.State, source.State, named.State));
        foreach (var sharing in new[] { linux, source, named })
        {
            Assert.False(sharing.CanTurnOn);
            Assert.Equal(SharingRefusedException.NotHere, Assert.Throws<SharingRefusedException>(() => sharing.TurnOn()).Code);
            string? refused = null;
            sharing.Refused += why => refused = why;
            sharing.TurnOnByAllowing();
            Assert.NotNull(refused);
            sharing.Restore();
        }
        Assert.False(Directory.Exists(Shared));
    }

    // --------------------------------------------------------------------------- the restart

    [Fact]
    public void The_restart_waits_until_nothing_is_going_on_and_happens_once()
    {
        MakeOlder();
        var time = new ManualTime();
        var sharing = Sharing();
        var relauncher = new FakeRelauncher();
        bool busy = true;
        int quits = 0;
        using var restart = new SharingRestart(sharing, relauncher, () => busy, time);
        restart.Attach(byAllowing => { Assert.True(byAllowing); if (restart.Relaunch(byAllowing)) quits++; });
        Assert.Equal(RestartPlan.None, restart.Plan);
        sharing.TurnOnByAllowing();
        Assert.Equal(RestartPlan.WhenQuiet, restart.Plan);
        for (int i = 0; i < 120; i++) time.Advance(SharingRestart.Look);
        Assert.Equal(0, quits);
        busy = false;
        for (int i = 0; i < 10; i++) time.Advance(SharingRestart.Look);
        Assert.Equal(0, quits); // a pause between two songs is not the end
        for (int i = 0; i < 40; i++) time.Advance(SharingRestart.Look);
        Assert.Equal((1, SharingState.TurnedOn), (quits, sharing.State));
        Assert.Equal([true], relauncher.Behind);
    }

    [Fact]
    public void A_restart_that_fails_or_is_not_possible_is_left_to_the_person_and_never_tried_again()
    {
        MakeOlder();
        var time = new ManualTime();
        var failing = new FakeRelauncher { Fails = true };
        var sharing = Sharing();
        bool quit = false;
        using (var restart = new SharingRestart(sharing, failing, () => false, time))
        {
            restart.Attach(b => quit |= restart.Relaunch(b));
            sharing.TurnOn();
            for (int i = 0; i < 50; i++) time.Advance(SharingRestart.Look);
            Assert.Equal((RestartPlan.ByHand, false, 1), (restart.Plan, quit, failing.Behind.Count));
        }
        Assert.True(Choose().Sharing); // the choice is saved, and the songs are where they were
        Assert.Equal(2, Directory.GetDirectories(Older).Length);

        File.Delete(SharingOn);
        var windowless = Sharing();
        using var without = new SharingRestart(windowless, new FakeRelauncher(), () => false, time);
        windowless.TurnOn();
        Assert.Equal(RestartPlan.ByHand, without.Plan);
    }

    [Fact]
    public void The_run_after_the_restart_has_nothing_to_restart_for()
    {
        MakeOlder();
        Sharing().TurnOn();
        var next = Sharing();
        using var restart = new SharingRestart(next, new FakeRelauncher(), () => false, new ManualTime());
        next.TurnOn();
        next.TurnOnByAllowing();
        Assert.Equal((SharingState.On, RestartPlan.None), (next.State, restart.Plan));
    }
}
