using System.Diagnostics;
using System.Security.Cryptography;
using StemSplitter.Conformance;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Moving the songs of older versions into the shared library. Both folders are temporary and given by the test; nothing
/// here ever asks where the usual ones are.
/// </summary>
public class LibraryMoverTests : IDisposable
{
    private const string A = "0123456789abcdef-htdemucs", B = "fedcba9876543210-htdemucs", C = "live0123456789ab-htdemucs", D = "00000000deadbeef-htdemucs";
    private readonly TempDir _temp = new("stem-move");
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _temp.Dispose();

    private sealed class Drive : PortableLibraryFiles
    {
        public bool Same { get; init; } = true;
        public long? Free { get; init; }
        public override bool SameDrive(string from, string to) => Same && base.SameDrive(from, to);
        public override long? FreeBytes(string folder) => Free ?? base.FreeBytes(folder);
    }

    /// <summary>Stands for the program ending at that point. Not one of the errors the mover puts up with.</summary>
    private sealed class Stopped : Exception;

    /// <summary>One pair of folders with songs in the older one.</summary>
    private sealed class Pair(string root)
    {
        public string Older { get; } = Path.Combine(root, "older");
        public string Shared { get; } = Path.Combine(root, "shared");
        public string Song(string id) => Path.Combine(Shared, "songs", id);
        public LibraryPlace Place => new(Shared, true, Older, MoveFrom: Older);
    }

    private Pair NewPair(string name = "pair") => new(_temp.Combine(name));

    private StemLibrary OpenOlder(Pair p) => new(p.Older, clock: _clock);
    private StemLibrary OpenShared(Pair p) => new(p.Shared, new StemLibraryOptions { Layout = LibraryLayout.Shared }, _clock);

    private LibraryMover Mover(Pair p, bool copy = false, Action<string>? afterStep = null, ILibraryFiles? files = null)
    {
        TurnOn(p);
        return new(p.Place, files ?? new Drive { Same = !copy }, _clock) { AfterStep = afterStep };
    }

    private static void TurnOn(Pair p)
    {
        Directory.CreateDirectory(p.Shared);
        string file = Path.Combine(p.Shared, "sharing-on");
        if (!File.Exists(file)) File.WriteAllBytes(file, []);
    }

    private static void Split(StemLibrary library, string id, int seed, params int[] chunks)
    {
        foreach (int i in chunks) library.WriteChunk(id, i, LibraryKit.Stems(2, i * 1000L, 1000, seed));
        library.ReleaseWriter(id);
    }

    /// <summary>A finished song, a half split one with a decoder note, and a kept live session.</summary>
    private void Fill(Pair p)
    {
        using var library = OpenOlder(p);
        LibraryKit.MakeComplete(library, _temp.Path, A);
        library.WritePeaks(A, new Peaks(1, [-0.5], [0.5]));
        library.CreateTrack(LibraryKit.Track(B, LibraryKit.WriteSource(_temp.Path, "b.mp3", "b")) with { Decoder = Audio.DecoderKind.BuiltIn });
        Split(library, B, 2, 0, 3);
        LibraryKit.MakeComplete(library, _temp.Path, C, pinned: true, seed: 3);
        File.SetLastWriteTimeUtc(Path.Combine(p.Older, B, "used"), new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>Every file under a folder: its bytes, and for <c>used</c> its time.</summary>
    private static SortedDictionary<string, string> Contents(string folder) => new(
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
                f => Path.GetRelativePath(folder, f).Replace('\\', '/'),
                f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) + (Path.GetFileName(f) == "used" ? " " + File.GetLastWriteTimeUtc(f).Ticks / 10_000_000 : ""))
            : [], StringComparer.Ordinal);

    private static IEnumerable<string> Names(string folder) => Directory.GetFileSystemEntries(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

    // ------------------------------------------------------------------------------------ the usual case

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_song_arrives_byte_for_byte_and_what_is_not_a_song_stays(bool copy)
    {
        var p = NewPair();
        Fill(p);
        var before = Contents(p.Older);
        Directory.CreateDirectory(Path.Combine(p.Older, D)); // no meta.json
        File.WriteAllText(Path.Combine(p.Older, D, "source.mp3"), "half made");
        LibraryKit.CopyDirectory(Path.Combine(p.Older, A), Path.Combine(p.Older, "9121de8acf83f7a9-htdemucs copy"));
        Directory.CreateDirectory(Path.Combine(p.Older, ".uploads"));
        Directory.CreateDirectory(Path.Combine(p.Older, ".trash-x"));

        using (var mover = Mover(p, copy))
        {
            var result = mover.RunOnce(TestContext.Current.CancellationToken);
            Assert.Equal(new[] { A, B, C }.Order(), result.Moved.Order());
            Assert.Empty(result.Waiting);
        }

        Assert.Equal(before, Contents(Path.Combine(p.Shared, "songs")));
        Assert.Equal(new[] { ".uploads", D, "9121de8acf83f7a9-htdemucs copy" }.Order(StringComparer.Ordinal), Names(p.Older));
        Assert.Equal(new[] { "Read me.txt", "library.json", "sharing-on", "songs" }, Names(p.Shared));
        using var library = OpenShared(p);
        Assert.Equal(new[] { A, B, C }.Order(), library.List().Select(t => t.Id).Order());
        Assert.False(library.FindSong(A)!.Kept);
        Assert.True(library.FindSong(C)!.Kept); // it was pinned
    }

    [Fact]
    public void A_song_an_older_version_splits_later_is_moved_at_the_next_start()
    {
        var p = NewPair();
        Fill(p);
        using (var first = Mover(p)) first.RunOnce(TestContext.Current.CancellationToken);
        using (var older = OpenOlder(p)) LibraryKit.MakeComplete(older, _temp.Path, D);
        using var next = Mover(p);
        Assert.Equal(new[] { D }, next.RunOnce(TestContext.Current.CancellationToken).Moved);
        using var library = OpenShared(p);
        Assert.Equal(4, library.List().Count);
    }

    [Fact]
    public void Nothing_happens_without_an_older_library_or_into_a_library_of_a_newer_app()
    {
        var p = NewPair();
        using (var mover = Mover(p)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        Assert.False(Directory.Exists(p.Older));

        Fill(p);
        File.WriteAllText(Path.Combine(p.Shared, "library.json"), """{"library_format": 4, "min_reader": 3, "min_writer": 4}""");
        var (older, shared) = (Contents(p.Older), Contents(p.Shared));
        using (var mover = Mover(p)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        Assert.Equal(older, Contents(p.Older));
        Assert.Equal(shared, Contents(p.Shared));
    }

    [Fact]
    public void An_interrupted_live_session_is_finished_first_and_then_moved()
    {
        var p = NewPair();
        string folder = Path.Combine(p.Older, ".live-" + C);
        Directory.CreateDirectory(folder);
        const int frames = 44100 * 11;
        File.WriteAllBytes(Path.Combine(folder, "stems.i16"), new byte[frames * 2 * 2 * 2]);
        File.WriteAllBytes(Path.Combine(folder, "source.wav"), new byte[44 + frames * 4]);
        File.WriteAllText(Path.Combine(folder, "session.json"), System.Text.Json.JsonSerializer.Serialize(new Core.Live.LiveSessionMeta("Radio", "htdemucs", LibraryKit.Sources, 44100)));
        using (var mover = Mover(p)) Assert.Equal(new[] { C }, mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        using var library = OpenShared(p);
        Assert.True(library.Info(C).Complete);
        Assert.Empty(Directory.GetFileSystemEntries(p.Older));
    }

    // ------------------------------------------------------------------------------------- interruptions

    /// <summary>Songs in the older library, one of which is in the shared one too, with less done but with a person's work.</summary>
    private Pair FillBoth(string name)
    {
        var p = NewPair(name);
        Fill(p);
        using var shared = OpenShared(p);
        string source = LibraryKit.WriteSource(_temp.Path, "b2.mp3", "b");
        shared.AddSong(new NewSong(B, source, "My title", Keep: true));
        shared.CreateTrack(LibraryKit.Track(B, source));
        Split(shared, B, 9, 4);
        shared.WritePeaks(B, new Peaks(1, [-0.1], [0.1])); // the older copy has none
        Directory.CreateDirectory(Path.Combine(p.Song(B), "parts"));
        File.WriteAllText(Path.Combine(p.Song(B), "parts", "4f2a91c07b3e.json"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(p.Song(B), "used"), new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        return p;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stopped_after_any_step_the_next_start_finishes_and_nothing_is_lost_or_double(bool copy)
    {
        var steps = new List<string>();
        var whole = FillBoth("whole");
        using (var mover = Mover(whole, copy, steps.Add)) Assert.Equal(3, mover.RunOnce(TestContext.Current.CancellationToken).Moved.Count);
        var expected = Contents(Path.Combine(whole.Shared, "songs"));
        Assert.Contains("meta removed", steps);
        Assert.Contains(copy ? "copied stems.i16" : "renamed", steps);

        for (int stop = 1; stop <= steps.Count; stop++)
        {
            var p = FillBoth("stopped-" + stop);
            int step = 0;
            using (var mover = Mover(p, copy, _ => { if (++step == stop) throw new Stopped(); }))
                Assert.Throws<Stopped>(() => mover.RunOnce(TestContext.Current.CancellationToken));
            using (var mover = Mover(p, copy)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
            var now = Contents(Path.Combine(p.Shared, "songs"));
            Assert.True(expected.SequenceEqual(now), $"after step {stop}, {steps[stop - 1]}: {string.Join(", ", expected.Except(now))} became {string.Join(", ", now.Except(expected))}");
            Assert.Empty(Names(p.Older));
            Assert.False(Directory.Exists(Path.Combine(p.Shared, ".moving")));
        }
    }

    [Theory]
    [InlineData("locked", false)]
    [InlineData("renamed", false)]
    [InlineData("meta removed", false)]
    [InlineData("copied stems.i16", true)]
    [InlineData("renamed", true)]
    [InlineData("original renamed", true)]
    public void A_program_killed_in_the_middle_loses_nothing(string step, bool copy)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("LibraryProbe is not part of the Windows lane.");
        var whole = FillBoth("whole");
        using (var mover = Mover(whole, copy)) mover.RunOnce(TestContext.Current.CancellationToken);

        var p = FillBoth("killed");
        using (var probe = Peer.CSharp(p.Older).Start("move", "older", p.Older, "root", p.Shared, "copy", copy, "stop-after", step))
        {
            probe.WaitFor("stopped");
            probe.Process.Kill(); // its own process, by its own handle
            probe.Process.WaitForExit();
        }
        _clock.Advance(TimeSpan.FromMinutes(3)); // the dead program's locks are over a minute old
        using (var mover = Mover(p, copy)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
        using (var library = OpenShared(p)) Assert.Equal(new[] { A, B, C }.Order(), library.List().Select(t => t.Id).Order());

        var found = Contents(Path.Combine(p.Shared, "songs"));
        foreach (string left in found.Keys.Where(f => f.EndsWith(".tmp", StringComparison.Ordinal) || f.EndsWith("writer.lock", StringComparison.Ordinal)).ToList()) found.Remove(left);
        Assert.Equal(Contents(Path.Combine(whole.Shared, "songs")), found);
        Assert.Empty(Names(p.Older));
    }

    [Fact]
    public void An_unfinished_copy_whose_original_is_gone_goes_after_a_day()
    {
        var p = NewPair();
        string copy = Path.Combine(p.Shared, ".moving", A);
        Directory.CreateDirectory(copy);
        using (var mover = Mover(p)) mover.RunOnce(TestContext.Current.CancellationToken);
        Assert.True(Directory.Exists(copy));
        _clock.Advance(TimeSpan.FromHours(25));
        using (var mover = Mover(p)) mover.RunOnce(TestContext.Current.CancellationToken);
        Assert.False(Directory.Exists(copy));
    }

    // -------------------------------------------------------------------------------- in use elsewhere

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_song_another_program_is_splitting_stays_and_is_tried_again_a_minute_later(bool copy)
    {
        var p = NewPair();
        Fill(p);
        using var other = OpenOlder(p);
        Assert.True(other.AcquireWriter(B));
        var waits = new List<TimeSpan>();
        TurnOn(p);
        using var mover = new LibraryMover(p.Place, new Drive { Same = !copy }, _clock)
        {
            Wait = (time, _) =>
            {
                waits.Add(time);
                Assert.True(Directory.Exists(Path.Combine(p.Older, B)));
                Assert.False(Directory.Exists(p.Song(B)));
                if (waits.Count == 2) Split(other, B, 2, 1);
                return Task.CompletedTask;
            },
        };
        mover.Start();
        await mover.Finished;
        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1) }, waits);
        using var library = OpenShared(p);
        Assert.Equal(new[] { true, true, false, true, false }, library.Info(B).ChunksReady); // with the chunk made meanwhile
        Assert.Equal(3, library.List().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_movers_at_once_share_the_work(bool copy)
    {
        for (int round = 0; round < 5; round++)
        {
            var p = NewPair("round" + round);
            Fill(p);
            var before = Contents(p.Older);
            TurnOn(p); // not in both at once: Windows may refuse one of them, and the other would wait for it forever
            using var start = new Barrier(2);
            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                using var mover = Mover(p, copy);
                start.SignalAndWait();
                return mover.RunOnce();
            })));
            using (var last = Mover(p, copy)) last.RunOnce(TestContext.Current.CancellationToken); // what one had locked while the other looked
            Assert.Equal(before, Contents(Path.Combine(p.Shared, "songs")));
            Assert.Empty(Names(p.Older));
            Assert.Equal(results.SelectMany(r => r.Moved).Distinct().Count(), results.Sum(r => r.Moved.Count));
        }
    }

    [Fact]
    public void Two_programs_starting_together_lose_nothing()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("LibraryProbe is not part of the Windows lane.");
        var p = NewPair();
        Fill(p);
        var before = Contents(p.Older);
        var programs = Enumerable.Range(0, 2).Select(_ => Peer.CSharp(p.Older).Start("move", "older", p.Older, "root", p.Shared, "copy", true, "await-go", true)).ToList();
        foreach (var program in programs) program.WaitFor("waiting");
        foreach (var program in programs) program.Send();
        foreach (var program in programs)
        {
            program.Finish(60);
            program.Dispose();
        }
        using (var last = Mover(p)) last.RunOnce(TestContext.Current.CancellationToken);
        Assert.Equal(before, Contents(Path.Combine(p.Shared, "songs")));
        Assert.Empty(Names(p.Older));
    }

    [Fact]
    public void On_Windows_a_song_with_an_open_file_stays_whole_and_is_moved_later()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Only Windows refuses to rename a folder with an open file.");
        foreach (bool copy in new[] { false, true })
        {
            var p = NewPair("open" + copy);
            Fill(p);
            var before = Contents(p.Older);
            using (new FileStream(Path.Combine(p.Older, A, "stems.i16"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                using var mover = Mover(p, copy);
                Assert.Equal(new[] { A }, mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
                var left = Contents(p.Older);
                Assert.Equal(before.Where(f => f.Key.StartsWith(A, StringComparison.Ordinal)), left);
            }
            using (var mover = Mover(p, copy)) Assert.Equal(new[] { A }, mover.RunOnce(TestContext.Current.CancellationToken).Moved);
            Assert.Equal(before, Contents(Path.Combine(p.Shared, "songs")));
            Assert.Empty(Names(p.Older));
        }
    }

    // ------------------------------------------------------------------------------- in both places

    [Fact]
    public void In_both_places_the_older_split_wins_with_more_chunks_and_the_persons_work_stays()
    {
        var p = FillBoth("both");
        var older = Contents(Path.Combine(p.Older, B));
        using (var mover = Mover(p)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
        var now = Contents(p.Song(B));
        foreach (string file in new[] { "meta.json", "stems.i16", "decoder" }) Assert.Equal(older[file], now[file]);
        Assert.Equal(new[] { "decoder", "keep", "meta.json", "parts/4f2a91c07b3e.json", "song.json", "source.mp3", "stems.i16", "used" }, now.Keys);
        using var library = OpenShared(p);
        Assert.Equal(("My title", true), (library.FindSong(B)!.Title, library.FindSong(B)!.Kept));
    }

    [Fact]
    public void Copies_into_a_song_look_new_until_they_have_their_name()
    {
        var p = FillBoth("both");
        foreach (string file in Directory.GetFiles(Path.Combine(p.Older, B))) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        File.WriteAllText(Path.Combine(p.Older, B, "only here"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(p.Older, B, "only here"), DateTime.UtcNow.AddDays(-2));
        var files = new Watching();
        using (var mover = Mover(p, files: files)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
        Assert.Contains("stems.i16", files.Ages.Keys);
        Assert.Contains("only here", files.Ages.Keys);
        Assert.All(files.Ages, f => Assert.True(f.Value < TimeSpan.FromMinutes(5), $"{f.Key} looks {f.Value} old"));
    }

    /// <summary>Notes how old each temporary file looks just before it gets its name.</summary>
    private sealed class Watching : PortableLibraryFiles
    {
        public Dictionary<string, TimeSpan> Ages { get; } = new();

        public override void Replace(string temp, string target)
        {
            Ages[Path.GetFileName(target)] = DateTime.UtcNow - File.GetLastWriteTimeUtc(temp);
            base.Replace(temp, target);
        }
    }

    [Fact]
    public void A_song_whose_newer_split_has_no_original_keeps_its_older_copy()
    {
        var p = FillBoth("both");
        string meta = Path.Combine(p.Song(B), "meta.json");
        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"format\":2", "\"format\":3"));
        foreach (string file in Directory.GetFiles(p.Song(B), "source.*")) File.Delete(file);
        var before = (Contents(p.Song(B)), Contents(Path.Combine(p.Older, B)));
        using var mover = Mover(p);
        var result = mover.RunOnce(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(B, result.Moved.Concat(result.Waiting));
        Assert.Equal(before.Item1, Contents(p.Song(B)));
        Assert.Equal(before.Item2, Contents(Path.Combine(p.Older, B)));
    }

    [Fact]
    public void In_both_places_the_shared_split_wins_a_tie_and_a_pinned_older_copy_makes_it_kept()
    {
        var p = NewPair();
        Fill(p);
        using (var shared = OpenShared(p)) LibraryKit.MakeComplete(shared, _temp.Path, C, seed: 8);
        var before = Contents(p.Song(C));
        using (var mover = Mover(p)) mover.RunOnce(TestContext.Current.CancellationToken);
        var now = Contents(p.Song(C));
        Assert.True(now.Remove("keep"));
        Assert.Equal(before, now);
        Assert.Empty(Names(p.Older));
    }

    [Fact]
    public void An_added_song_gets_the_older_split_and_a_damaged_one_is_made_whole()
    {
        var p = NewPair();
        Fill(p);
        using (var shared = OpenShared(p)) shared.AddSong(new NewSong(A, LibraryKit.WriteSource(_temp.Path, "a.m4a", A), "Added", Keep: true));
        File.SetLastWriteTimeUtc(Path.Combine(p.Song(A), "used"), _clock.UtcNow.UtcDateTime.AddHours(-1));
        Directory.CreateDirectory(p.Song(B));
        File.WriteAllText(Path.Combine(p.Song(B), "keep"), "");
        using (var mover = Mover(p)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
        using var library = OpenShared(p);
        Assert.Equal((SongState.Split, "Added", true), (library.FindSong(A)!.State, library.FindSong(A)!.Title, library.FindSong(A)!.Kept));
        Assert.Equal((SongState.PartlySplit, true, true), (library.FindSong(B)!.State, library.FindSong(B)!.CanSplit, library.FindSong(B)!.Kept));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("splitting")]
    [InlineData("deleted")]
    public void A_song_in_use_or_being_deleted_in_the_shared_library_waits(string how)
    {
        var p = FillBoth("both");
        using var app = OpenShared(p);
        if (how == "open") app.Touch(B);
        else if (how == "splitting") Assert.True(app.AcquireWriter(B));
        else app.Delete(B);
        var before = Contents(p.Song(B));
        using var mover = Mover(p);
        Assert.Equal(new[] { B }, mover.RunOnce(TestContext.Current.CancellationToken).Waiting);
        Assert.Equal(before, Contents(p.Song(B)));
        Assert.True(Directory.Exists(Path.Combine(p.Older, B)));

        app.ReleaseWriter(B);
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(new[] { B }, mover.RunOnce(TestContext.Current.CancellationToken).Moved); // looking again finishes the deletion
        Assert.Equal(2, app.Info(B).ChunksReady.Count(r => r));
        Assert.Equal(how != "deleted", app.FindSong(B)!.Kept);
    }

    // --------------------------------------------------------------------------- which folder is used

    [Fact]
    public void A_program_that_does_not_move_songs_uses_the_folder_with_more_of_them()
    {
        var p = NewPair();
        LibraryPlace Choose() => LibraryPlace.Choose(p.Shared, p.Older, moves: false, new Drive());
        TurnOn(p);
        Assert.Equal(new LibraryPlace(p.Shared, true, p.Older, Usual: p.Shared, Sharing: true), Choose());
        Assert.Equal(new[] { "sharing-on" }, Names(p.Shared)); // looking makes nothing

        Fill(p);
        Assert.Equal(new LibraryPlace(p.Older, false, Path.Combine(p.Shared, "songs"), Usual: p.Shared, Sharing: true), Choose());
        Assert.Equal(p.Shared, Choose().SharedRoot);
        using (var shared = OpenShared(p)) shared.AddSong(new NewSong(D, LibraryKit.WriteSource(_temp.Path, "d.mp3", "d"), "From another app"));
        Assert.False(Choose().IsShared); // added songs that nobody split don't count

        using (var mover = Mover(p)) mover.RunOnce(TestContext.Current.CancellationToken);
        using (var older = OpenOlder(p)) LibraryKit.MakeComplete(older, _temp.Path, D);
        Assert.True(Choose().IsShared); // one straggler doesn't hide the others
    }

    [Fact]
    public void Too_little_space_on_another_drive_moves_nothing_and_keeps_the_folder_in_use()
    {
        var p = NewPair();
        Fill(p);
        TurnOn(p);
        long songs = Directory.EnumerateFiles(p.Older, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        long enough = songs + LibraryPlace.SpareBytes;
        LibraryPlace Choose(bool same, long free) => LibraryPlace.Choose(p.Shared, p.Older, moves: true, new Drive { Same = same, Free = free });

        var full = Choose(false, enough - 1);
        Assert.Equal((p.Older, false, null), (full.Root, full.IsShared, full.MoveFrom));
        Assert.Contains("0.1 GB", full.Problem);
        Assert.Equal(p.Shared, full.SharedRoot); // other apps still find this one, to be told
        using (var mover = new LibraryMover(full)) Assert.Empty(mover.RunOnce(TestContext.Current.CancellationToken).Moved);
        Assert.Equal(new[] { "sharing-on" }, Names(p.Shared));
        using (var library = new StemLibrary(full.Root, new StemLibraryOptions { OtherSongs = full.OtherSongs, PlaceProblem = full.Problem }))
            Assert.Equal((3, full.Problem), (library.List().Count, library.Notice));

        Assert.Equal((p.Shared, p.Older, null), (Choose(false, enough).Root, Choose(false, enough).MoveFrom, Choose(false, enough).Problem));
        Assert.Equal(p.Older, Choose(true, 0).MoveFrom); // the same drive needs no space

        // Moved before, and now one straggler that doesn't fit: the moved songs stay in use.
        using (var mover = Mover(p)) mover.RunOnce(TestContext.Current.CancellationToken);
        using (var older = OpenOlder(p)) LibraryKit.MakeComplete(older, _temp.Path, D);
        var straggler = Choose(false, 1);
        Assert.Equal((p.Shared, true, null), (straggler.Root, straggler.IsShared, straggler.MoveFrom));
        Assert.NotNull(straggler.Problem);
    }

    [Fact]
    public void A_drive_that_fills_up_meanwhile_leaves_the_songs_where_they_are()
    {
        var p = NewPair();
        Fill(p);
        var before = Contents(p.Older);
        using var mover = Mover(p, files: new Drive { Same = false, Free = 10 });
        Assert.Equal(3, mover.RunOnce(TestContext.Current.CancellationToken).Waiting.Count);
        Assert.Equal(before, Contents(p.Older));
    }

    // ----------------------------------------------------------------------------------- a real drive

    [Fact]
    [Slow]
    public void Songs_are_copied_to_a_real_second_drive()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("Uses a macOS disk image.");
        string image = _temp.Combine("drive.dmg"), mount = _temp.Combine("mount");
        Run("hdiutil", "create", "-size", "60m", "-fs", "APFS", "-volname", "StemMoveTest", image);
        Run("hdiutil", "attach", image, "-nobrowse", "-mountpoint", mount);
        try
        {
            var older = NewPair();
            Fill(older);
            var before = Contents(older.Older);
            string shared = Path.Combine(mount, "Shared Song Library");
            var files = new PortableLibraryFiles();
            Directory.CreateDirectory(shared);
            File.WriteAllBytes(Path.Combine(shared, "sharing-on"), []);
            Assert.False(files.SameDrive(older.Older, mount));
            Assert.True(files.FreeBytes(mount) < 70_000_000);
            Assert.NotNull(LibraryPlace.Choose(shared, older.Older, true, files).Problem); // no 2 GB to spare on it
            using (var mover = new LibraryMover(new LibraryPlace(shared, true, older.Older, older.Older), files))
                Assert.Equal(3, mover.RunOnce(TestContext.Current.CancellationToken).Moved.Count);
            Assert.Equal(before, Contents(Path.Combine(shared, "songs")));
            Assert.Empty(Names(older.Older));
        }
        finally { Run("hdiutil", "detach", mount, "-force"); }

        static void Run(string program, params string[] args)
        {
            using var process = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            string error = process.StandardError.ReadToEndAsync().Result;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"{program} {args[0]}: {error}");
        }
    }
}
