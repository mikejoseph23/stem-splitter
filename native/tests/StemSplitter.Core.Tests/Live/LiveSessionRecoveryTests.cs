using System.Buffers.Binary;
using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// A crash during a kept live session leaves <c>.live-*</c> folders in the library root. At startup a folder with enough
/// finished audio is finalized as a kept session and anything else is removed. The folders here are written by hand, in
/// the state a crash leaves them: a WAV header that still says zero frames, and files that end where the process died.
/// </summary>
public class LiveSessionRecoveryTests : IDisposable
{
    private const int Rate = 44100;
    private static readonly string[] Names = { "drums", "bass", "other", "vocals" };

    private readonly TempDir _temp = new("stem-live-recover");
    private readonly StemLibrary _library;

    public LiveSessionRecoveryTests() => _library = new StemLibrary(_temp.Combine("lib"));

    public void Dispose()
    {
        _library.Dispose();
        _temp.Dispose();
    }

    private static short StemValue(int frame, int k) => (short)(((frame * 7 + k * 1013) % 20000) - 10000);

    private static short MixValue(int frame, int channel) => (short)(((frame * 3 + channel * 101) % 16000) - 8000);

    /// <summary>Writes the folder a crash leaves: <paramref name="stemFrames"/> of stems, <paramref name="mixFrames"/> of mix, plus <paramref name="tornBytes"/> of a half-written frame.</summary>
    private string CrashedFolder(string id, int stemFrames, int mixFrames, bool notes = true, int tornBytes = 0)
    {
        string folder = Path.Combine(_library.Root, LiveSessionFolder.Prefix + id);
        Directory.CreateDirectory(folder);

        var stems = new byte[stemFrames * 8 * 2 + tornBytes];
        for (int f = 0; f < stemFrames; f++)
            for (int k = 0; k < 8; k++) BinaryPrimitives.WriteInt16LittleEndian(stems.AsSpan((f * 8 + k) * 2), StemValue(f, k));
        File.WriteAllBytes(Path.Combine(folder, LiveSessionFolder.StemsFile), stems);

        var wav = new byte[44 + mixFrames * 4];
        "RIFF"u8.CopyTo(wav);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8)); // the sizes stay 0: the header is only written when the session closes
        for (int f = 0; f < mixFrames; f++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + f * 4), MixValue(f, 0));
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + f * 4 + 2), MixValue(f, 1));
        }
        File.WriteAllBytes(Path.Combine(folder, LiveSessionFolder.SourceFile), wav);

        if (notes)
            File.WriteAllText(Path.Combine(folder, LiveSessionFolder.MetaFile), JsonSerializer.Serialize(new LiveSessionMeta("Tone Player 2026-12-01 14.05", "htdemucs", Names, Rate)));
        return folder;
    }

    private LiveSessionRecovery Recovery() => new(_library);

    [Fact]
    public void A_folder_with_enough_audio_becomes_a_kept_session()
    {
        string id = "live0123456789ab-htdemucs";
        int frames = 12 * Rate;
        string folder = CrashedFolder(id, frames, frames + 5000); // the mix is ahead of the stems by a few thousand frames

        var result = Recovery().Run();

        Assert.Equal(new[] { id }, result.Recovered);
        Assert.False(Directory.Exists(folder));
        var info = _library.Info(id);
        Assert.Equal(TrackKind.Capture, info.Kind);
        Assert.True(info.Pinned);
        Assert.True(info.Complete);
        Assert.Equal(frames, info.NumSamples); // cut back to what was both captured and separated
        Assert.Equal("Tone Player 2026-12-01 14.05 (recovered)", info.Title);
        Assert.Equal(Names, info.Sources);
        Assert.True(_library.HasPeaks(id));

        // The stems are the ones the session wrote, frame for frame: chunk 1 starts at frame 441000.
        var chunk = _library.ReadChunk(id, 1);
        int len = frames - 441000;
        Assert.Equal(8 * len, chunk.Length);
        foreach (int f in new[] { 0, 1, 777, len - 1 })
            for (int k = 0; k < 8; k++)
                Assert.Equal(Int16Pcm.ToFloat(StemValue(441000 + f, k)), chunk[k * len + f]);
    }

    [Fact]
    public void A_half_written_frame_at_the_end_is_dropped()
    {
        string id = "live1111111111aa-htdemucs";
        int frames = 11 * Rate;
        CrashedFolder(id, frames, frames, tornBytes: 9);
        Recovery().Run();
        Assert.Equal(frames, _library.Info(id).NumSamples);
    }

    [Fact]
    public void A_folder_with_too_little_audio_is_removed()
    {
        string folder = CrashedFolder("live2222222222bb-htdemucs", 3 * Rate, 3 * Rate);
        var result = Recovery().Run();
        Assert.Empty(result.Recovered);
        Assert.Equal(new[] { Path.GetFileName(folder) }, result.Deleted);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(_library.List());
    }

    [Fact]
    public void A_folder_with_no_recovery_notes_is_removed_however_long_it_is()
    {
        string folder = CrashedFolder("live3333333333cc-htdemucs", 20 * Rate, 20 * Rate, notes: false);
        var result = Recovery().Run();
        Assert.Empty(result.Recovered);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(_library.List());
    }

    [Fact]
    public void A_folder_whose_session_was_already_finalized_is_just_removed()
    {
        string id = "live4444444444dd-htdemucs";
        CrashedFolder(id, 12 * Rate, 12 * Rate);
        Recovery().Run();
        var first = _library.Info(id);

        string again = CrashedFolder(id, 12 * Rate, 12 * Rate); // the crash came after the track was written but before the folder went
        var result = Recovery().Run();

        Assert.Empty(result.Recovered);
        Assert.False(Directory.Exists(again));
        Assert.Equal(first.Created, _library.Info(id).Created); // the track was not rewritten
    }

    [Fact]
    public void A_track_left_half_written_by_an_earlier_recovery_is_replaced()
    {
        string id = "live5555555555ee-htdemucs";
        string folder = CrashedFolder(id, 12 * Rate, 12 * Rate);
        // What an interrupted finalize leaves: the track exists with one chunk of two.
        _library.CreateTrack(new NewTrack(id, "half", "htdemucs", Names, 12L * Rate, Path.Combine(folder, LiveSessionFolder.SourceFile), StemLibraryOptions.DefaultChunkSamples, TrackKind.Capture, Pinned: true));
        Assert.False(_library.Info(id).Complete);

        var result = Recovery().Run();

        Assert.Equal(new[] { id }, result.Recovered);
        Assert.True(_library.Info(id).Complete);
        Assert.Contains("(recovered)", _library.Info(id).Title);
    }

    [Fact]
    public void Tracks_and_other_folders_are_left_alone_and_a_second_run_finds_nothing()
    {
        string source = LibraryKit.WriteSource(_temp.Path, "song.bin", "song");
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        _library.CreateTrack(new NewTrack(id, "song", "htdemucs", Names, 1000, source, 1000));
        Directory.CreateDirectory(Path.Combine(_library.Root, "not-a-session"));
        CrashedFolder("live6666666666ff-htdemucs", 12 * Rate, 12 * Rate);

        Recovery().Run();
        var second = Recovery().Run();

        Assert.Equal(LiveRecoveryResult.None, second);
        Assert.True(Directory.Exists(Path.Combine(_library.Root, "not-a-session")));
        Assert.True(_library.Has(id));
        Assert.Equal(2, _library.List().Count);
    }

    [Fact]
    public void A_folder_a_running_session_wrote_reopens_cut_to_what_was_written()
    {
        // The notes the live factory writes are the ones recovery reads back.
        string id = "live7777777777aa-htdemucs";
        var meta = new LiveSessionMeta("Source 2026-12-01 10.00", "htdemucs", Names, Rate);
        var folder = new LiveSessionFolder(_library.Root, id, 4, Rate, meta);
        var planar = new float[8 * 1000];
        folder.AppendStems(planar, 1000);
        folder.AppendMix(new float[2 * 1000]);
        folder.Dispose();

        using var reopened = LiveSessionFolder.Reopen(folder.Path, out var notes)!;
        Assert.Equal(meta.Title, notes!.Title);
        Assert.Equal(1000, reopened.StemFrames);
        Assert.Equal(1000, reopened.MixFrames);
        Assert.Equal(id, reopened.TrackId);
    }

    private static void WriteLock(string folder, int pid, TimeSpan age)
    {
        string path = Path.Combine(folder, "writer.lock");
        File.WriteAllText(path, JsonSerializer.Serialize(new { pid, app = "stem-splitter", started = 0, token = "t" }));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
    }

    [Fact]
    public void A_folder_whose_writer_lock_went_stale_is_recovered_like_any_crashed_one()
    {
        string id = "live8888888888aa-htdemucs";
        string folder = CrashedFolder(id, 12 * Rate, 12 * Rate);
        WriteLock(folder, Environment.ProcessId, TimeSpan.FromMinutes(5));

        var result = Recovery().Run();

        Assert.Equal(new[] { id }, result.Recovered);
        Assert.Empty(result.Skipped!);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_fresh_lock_whose_holder_process_is_gone_does_not_make_a_crash_wait_for_the_next_start()
    {
        string folder = CrashedFolder("live9999999999aa-htdemucs", 3 * Rate, 3 * Rate);
        WriteLock(folder, int.MaxValue, TimeSpan.FromSeconds(2)); // the heartbeat was a moment ago, but nobody is left to refresh it

        var result = Recovery().Run();

        Assert.Equal(new[] { Path.GetFileName(folder) }, result.Deleted);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_folder_a_running_session_holds_is_kept_whoever_runs_the_pass()
    {
        // Another process's session looks exactly like this one: an unclaimed folder with a live lock. A pass that does not
        // know the session (a second Recovery instance has no claims) must leave it alone.
        string id = "live0a0a0a0a0a0a-htdemucs";
        var meta = new LiveSessionMeta("Source 2026-12-01 10.00", "htdemucs", Names, Rate);
        using var running = new LiveSessionFolder(_library.Root, id, 4, Rate, meta);
        running.AppendStems(new float[8 * 100], 100);
        running.AppendMix(new float[2 * 100]);

        var result = Recovery().Run();

        Assert.Equal(new[] { Path.GetFileName(running.Path) }, result.Skipped);
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Recovered);
        Assert.True(File.Exists(Path.Combine(running.Path, LiveSessionFolder.StemsFile)));
        running.AppendStems(new float[8 * 100], 100); // still writable
        Assert.Equal(200, running.StemFrames);
    }

    [Fact]
    public void A_stopped_session_releases_its_folder_lock_and_a_held_folder_cannot_be_reopened()
    {
        string id = "live0b0b0b0b0b0b-htdemucs";
        var meta = new LiveSessionMeta("Source 2026-12-01 10.00", "htdemucs", Names, Rate);
        var first = new LiveSessionFolder(_library.Root, id, 4, Rate, meta);
        Assert.True(File.Exists(Path.Combine(first.Path, "writer.lock")));
        Assert.Throws<IOException>(() => LiveSessionFolder.Reopen(first.Path, out _));

        first.Dispose();

        Assert.False(File.Exists(Path.Combine(first.Path, "writer.lock")));
    }

    [Fact]
    public void A_track_folder_is_never_touched_even_with_a_stale_writer_lock()
    {
        string source = LibraryKit.WriteSource(_temp.Path, "song.bin", "song");
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        _library.CreateTrack(new NewTrack(id, "song", "htdemucs", Names, 1000, source, 1000));
        string trackFolder = Path.Combine(_library.Root, id);
        WriteLock(trackFolder, int.MaxValue, TimeSpan.FromMinutes(5));

        Recovery().Run();

        Assert.True(Directory.Exists(trackFolder));
        Assert.True(File.Exists(Path.Combine(trackFolder, "writer.lock")));
    }
}
