using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests;

/// <summary>Scheduling rules from the header of <c>stem_splitter/jobs.py</c>, with a fake decoder and separator.</summary>
public class JobManagerTests
{
    [Fact]
    public void Separates_a_track_chunk_by_chunk_announces_each_and_finishes()
    {
        using var rig = new JobRig();
        var source = rig.Source(seed: 1, length: 3500); // 4 chunks, the last one short
        var info = rig.Manager.Submit(source);
        rig.Manager.Start();
        rig.WaitIdle();

        var id = rig.IdOf(source);
        Assert.Equal(id, info.Id);
        Assert.Equal("track-1-3500", info.Title); // the file name without its extension
        Assert.Equal(new[] { 0, 1, 2, 3 }, rig.Log.Chunks(id));
        Assert.Equal(JobEventType.Done, rig.Log.For(id)[^1].Type);
        Assert.Single(rig.Log.For(id), e => e.Type == JobEventType.Done);
        Assert.True(rig.Library.Info(id).Complete);
        Assert.True(rig.Library.HasPeaks(id));
        Assert.Equal(LockState.None, rig.Library.GetLockState(id)); // the lock goes with the last chunk
        Assert.Equal(JobState.Done, rig.Manager.Status(id).State);

        var last = rig.Library.ReadChunk(id, 3);
        Assert.Equal(2 * 2 * 500, last.Length);
        Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(FakeSeparator.Expected(1, 1, 1, 3499))), last[(1 * 2 + 1) * 500 + 499]);
    }

    [Fact]
    public void An_explicit_title_is_used()
    {
        using var rig = new JobRig();
        Assert.Equal("Artist - Song", rig.Manager.Submit(rig.Source(1, 1000), "Artist - Song").Title);
    }

    [Fact]
    public void A_file_with_no_title_is_named_from_its_tags_and_falls_back_to_its_name_when_they_cannot_be_read()
    {
        using var rig = new JobRig();
        var named = new JobManager(rig.Library, rig.Separator, rig.Decoder,
            new JobManagerOptions { ChunkSamples = 1000, TitleOf = path => $"Tagged: {Path.GetFileNameWithoutExtension(path)}" });
        Assert.Equal("Tagged: track-1-1000", named.Submit(rig.Source(1, 1000)).Title);
        named.Dispose();

        using var rig2 = new JobRig();
        var broken = new JobManager(rig2.Library, rig2.Separator, rig2.Decoder,
            new JobManagerOptions { ChunkSamples = 1000, TitleOf = _ => throw new IOException("ffprobe is not installed") });
        Assert.Equal("track-2-1000", broken.Submit(rig2.Source(2, 1000)).Title);
        broken.Dispose();
    }

    [Fact]
    public void Submitting_a_finished_track_again_returns_at_once_without_decoding()
    {
        using var rig = new JobRig();
        var source = rig.Source(1, 2000);
        rig.Manager.Submit(source);
        rig.Manager.Start();
        rig.WaitIdle();
        int decodes = rig.Decoder.Decoded.Count;
        int events = rig.Log.All.Count;

        var again = rig.Manager.Submit(source);
        rig.WaitIdle();
        Assert.True(again.Complete);
        Assert.Equal(decodes, rig.Decoder.Decoded.Count);
        Assert.Equal(events, rig.Log.All.Count);
    }

    [Fact]
    public void Priority_takes_effect_after_the_chunk_in_flight_then_runs_to_the_end_and_wraps()
    {
        using var rig = new JobRig();
        var gate = rig.Separator.Arm();
        var id = rig.Manager.Submit(rig.Source(1, 6000)).Id;
        rig.Manager.Start();
        gate.WaitEntered(); // chunk 0 is in flight

        rig.Manager.SetPriority(id, 4);
        gate.Open();
        rig.WaitIdle();

        Assert.Equal(new[] { 0, 4, 5, 1, 2, 3 }, rig.Order.Select(o => o.Index));
        Assert.Equal(new[] { 0, 4, 5, 1, 2, 3 }, rig.Log.Chunks(id)); // announced in the order they landed
    }

    [Fact]
    public void Priority_is_clamped_and_does_nothing_for_a_finished_track()
    {
        using var rig = new JobRig();
        var id = rig.Manager.Submit(rig.Source(1, 3000)).Id;
        rig.Manager.SetPriority(id, 99); // before the worker starts: clamped to the last chunk
        rig.Manager.SetPriority(id, -5); // and negative to the first
        rig.Manager.Start();
        rig.WaitIdle();
        Assert.Equal(new[] { 0, 1, 2 }, rig.Order.Select(o => o.Index));

        rig.Manager.SetPriority(id, 1); // complete: nothing to do
        rig.WaitIdle();
        Assert.Equal(3, rig.Order.Length);
        Assert.Throws<TrackNotFoundException>(() => rig.Manager.SetPriority("nope-htdemucs", 0));
    }

    [Fact]
    public void Switching_tracks_pauses_the_old_one_and_resumes_it_when_the_new_one_is_done()
    {
        using var rig = new JobRig();
        var gate = rig.Separator.Arm();
        var a = rig.Manager.Submit(rig.Source(1, 4000)).Id;
        rig.Manager.Start();
        gate.WaitEntered(); // A chunk 0 in flight
        Assert.Equal(JobState.Active, rig.Manager.Status(a).State);

        var b = rig.Manager.Submit(rig.Source(2, 3000)).Id;
        Assert.Equal(b, rig.Manager.ActiveTrack);
        Assert.Equal(JobState.Active, rig.Manager.Status(b).State);
        Assert.Equal(JobState.Queued, rig.Manager.Status(a).State);
        gate.Open();
        rig.WaitIdle();

        // A finishes the chunk it was on, B takes over entirely, then A carries on from where it stopped.
        Assert.Equal(new[] { (1, 0), (2, 0), (2, 1), (2, 2), (1, 1), (1, 2), (1, 3) }, rig.Order);
        Assert.True(rig.Library.IsComplete(a));
        Assert.True(rig.Library.IsComplete(b));
        Assert.Null(rig.Manager.ActiveTrack);
    }

    [Fact]
    public void Prioritizing_an_older_track_makes_it_active_again()
    {
        using var rig = new JobRig();
        var a = rig.Manager.Submit(rig.Source(1, 4000)).Id;
        var b = rig.Manager.Submit(rig.Source(2, 2000)).Id;
        Assert.Equal(b, rig.Manager.ActiveTrack);
        rig.Manager.SetPriority(a, 2);
        Assert.Equal(a, rig.Manager.ActiveTrack);
        rig.Manager.Start();
        rig.WaitIdle();

        Assert.Equal(new[] { (1, 2), (1, 3), (1, 0), (1, 1), (2, 0), (2, 1) }, rig.Order);
    }

    [Fact]
    public void Status_tells_unknown_idle_and_done_apart()
    {
        using var rig = new JobRig();
        var source = rig.Source(1, 2000);
        var id = rig.IdOf(source);
        Assert.Equal(JobState.Unknown, rig.Manager.Status(id).State);

        // In the library, unfinished, and no job here: idle.
        rig.Library.CreateTrack(LibraryKit.Track(id, source, samples: 2000));
        rig.Library.ReleaseWriter(id);
        Assert.Equal(JobState.Idle, rig.Manager.Status(id).State);

        rig.Manager.Resume(id);
        rig.Manager.Start();
        rig.WaitIdle();
        Assert.Equal(JobState.Done, rig.Manager.Status(id).State);
    }

    [Fact]
    public void A_failing_chunk_becomes_an_error_for_that_track_and_the_worker_carries_on()
    {
        using var rig = new JobRig();
        rig.Separator.FailOn = (seed, index) => seed == 1 && index == 1;
        var b = rig.Manager.Submit(rig.Source(2, 3000)).Id;
        var a = rig.Manager.Submit(rig.Source(1, 4000)).Id; // A is the active one, B waits behind it
        rig.Manager.Start();
        rig.WaitIdle();

        var errors = rig.Log.For(a).Where(e => e.Type == JobEventType.Error).ToList();
        Assert.Single(errors);
        Assert.Contains("boom in track 1 chunk 1", errors[0].Message);
        Assert.Equal(new[] { 0 }, rig.Log.Chunks(a));
        Assert.DoesNotContain(rig.Log.For(a), e => e.Type == JobEventType.Done);
        Assert.Equal(JobState.Error, rig.Manager.Status(a).State);
        Assert.Contains("boom", rig.Manager.Status(a).Error);
        Assert.Equal(LockState.None, rig.Library.GetLockState(a)); // the failed track gave its lock up

        Assert.True(rig.Library.IsComplete(b)); // and B went on to finish
        Assert.Equal(JobEventType.Done, rig.Log.For(b)[^1].Type);

        // asking for the failed track again clears the error and finishes it
        rig.Separator.FailOn = null;
        rig.Manager.Resume(a);
        rig.WaitIdle();
        Assert.True(rig.Library.IsComplete(a));
        Assert.Equal(JobState.Done, rig.Manager.Status(a).State);
    }

    [Fact]
    public void A_file_that_cannot_be_decoded_raises_error_and_throws_and_leaves_no_track()
    {
        using var rig = new JobRig();
        var bad = LibraryKit.WriteSource(rig.Temp.Path, "notes.txt", "bad: hello");
        var id = rig.IdOf(bad);
        Assert.Throws<AudioDecodeException>(() => rig.Manager.Submit(bad));
        rig.WaitIdle();

        var error = Assert.Single(rig.Log.All);
        Assert.Equal(JobEventType.Error, error.Type);
        Assert.Equal(id, error.TrackId);
        Assert.Equal("could not decode notes.txt: not audio", error.Message);
        Assert.False(rig.Library.Has(id));
        Assert.Equal(JobState.Error, rig.Manager.Status(id).State);

        rig.Manager.Start();
        var ok = rig.Manager.Submit(rig.Source(1, 1000)).Id; // the manager is unharmed
        rig.WaitIdle();
        Assert.True(rig.Library.IsComplete(ok));
    }

    [Fact]
    public void A_missing_file_throws_and_a_missing_track_is_not_found()
    {
        using var rig = new JobRig();
        Assert.Throws<FileNotFoundException>(() => rig.Manager.Submit(rig.Temp.Combine("gone.wav")));
        Assert.Throws<TrackNotFoundException>(() => rig.Manager.Resume("nope-htdemucs"));
    }

    [Fact]
    public void Subscribers_can_listen_to_one_track_or_all_and_can_unsubscribe()
    {
        using var rig = new JobRig();
        var a = new EventLog();
        var all = new EventLog();
        var gone = new EventLog();
        var idA = rig.IdOf(rig.Source(1, 2000));
        using var oneTrack = rig.Manager.Subscribe(idA, a.Add);
        using var everyTrack = rig.Manager.Subscribe(null, all.Add);
        var unsubscribed = rig.Manager.Subscribe(null, gone.Add);
        unsubscribed.Dispose();

        rig.Manager.Submit(rig.Source(1, 2000));
        rig.Manager.Submit(rig.Source(2, 2000));
        rig.Manager.Start();
        rig.WaitIdle();

        Assert.All(a.All, e => Assert.Equal(idA, e.TrackId));
        Assert.Equal(new[] { 0, 1 }, a.Chunks(idA));
        Assert.Equal(6, all.All.Count); // 2 chunks + done, for two tracks
        Assert.Empty(gone.All);
    }

    [Fact]
    public void A_slow_or_failing_subscriber_never_holds_up_the_worker()
    {
        using var rig = new JobRig();
        using var release = new ManualResetEventSlim(false);
        var seen = new EventLog();
        using var slow = rig.Manager.Subscribe(null, _ => release.Wait(TimeSpan.FromSeconds(20)));
        using var broken = rig.Manager.Subscribe(null, _ => throw new InvalidOperationException("subscriber bug"));
        using var fine = rig.Manager.Subscribe(null, seen.Add);

        var id = rig.Manager.Submit(rig.Source(1, 4000)).Id;
        rig.Manager.Start();
        Assert.True(rig.Manager.WaitIdle(TimeSpan.FromSeconds(20)), "the worker was held up by a subscriber");
        Assert.True(rig.Library.IsComplete(id));
        Assert.False(rig.Manager.FlushEvents(TimeSpan.FromMilliseconds(100))); // the slow handler still has the events

        release.Set();
        Assert.True(rig.Manager.FlushEvents(TimeSpan.FromSeconds(20)));
        Assert.Equal(new[] { 0, 1, 2, 3 }, seen.Chunks(id)); // in order, and the broken subscriber did not stop it
        Assert.Equal(JobEventType.Done, seen.For(id)[^1].Type);
    }

    [Fact]
    public void Deleting_a_track_while_it_is_being_computed_drops_it_quietly()
    {
        using var rig = new JobRig();
        var gate = rig.Separator.Arm();
        var id = rig.Manager.Submit(rig.Source(1, 3000)).Id;
        rig.Manager.Start();
        gate.WaitEntered();

        rig.Manager.DeleteTrack(id);
        gate.Open();
        rig.WaitIdle();

        Assert.False(rig.Library.Has(id));
        Assert.Empty(rig.Log.All); // no chunk_ready for a chunk nobody can use, and no error
        Assert.Equal(JobState.Unknown, rig.Manager.Status(id).State);
        Assert.Null(rig.Manager.ActiveTrack);
    }

    [Fact]
    public void A_restart_carries_on_with_only_the_missing_chunks_and_recomputes_samples_that_were_never_flagged()
    {
        using var temp = new TempDir("stem-restart");
        var root = temp.Combine("lib");
        var source = LibraryKit.WriteSource(temp.Path, "song.bin", FakeDecoder.Content(1, 5000));
        string id;
        using (var first = new JobRig(root: root))
        {
            // The worker is made to stop after exactly two chunks: stopping it from outside raced the worker, which on a busy
            // machine finished all five chunks first and left nothing missing.
            first.Separator.FailOn = (_, index) => index >= 2;
            id = first.Manager.Submit(source).Id;
            first.Manager.Start();
            first.Log.WaitFor(es => es.Any(e => e.Type == JobEventType.Error), "the worker to stop after two chunks");
            first.Manager.Stop();
        }
        // A "crash" leftover: samples in a chunk that never got its flag.
        using (var peek = new StemLibrary(root))
        {
            var missing = peek.MissingChunks(id);
            Assert.NotEmpty(missing);
            Assert.Contains(true, peek.Info(id).ChunksReady);
            using var stems = new FileStream(Path.Combine(root, id, "stems.i16"), FileMode.Open, FileAccess.Write);
            stems.Position = (((long)0 * 2 + 0) * 5000 + missing[0] * 1000L) * 2;
            stems.Write(new byte[] { 9, 9, 9, 9 });
        }

        using var second = new JobRig(root: root);
        var before = second.Library.MissingChunks(id).ToArray();
        second.Manager.Resume(id);
        second.Manager.Start();
        second.WaitIdle();

        Assert.Equal(before.OrderBy(i => i), second.Order.Select(o => o.Index).OrderBy(i => i));
        Assert.True(second.Library.IsComplete(id));
        Assert.Single(second.Decoder.Decoded); // one decode of the stored source
        var recomputed = second.Library.ReadChunk(id, before[0]);
        Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(FakeSeparator.Expected(1, 0, 0, before[0] * 1000L))), recomputed[0]);
    }

    [Fact]
    public void Resuming_decodes_the_stored_source_and_fits_it_to_the_stored_length()
    {
        using var rig = new JobRig();
        var source = rig.Source(1, 3000);
        var id = rig.Manager.Submit(source).Id;
        rig.Manager.Stop(); // nothing separated yet
        rig.Library.ReleaseWriter(id);
        // The stored source now decodes a little longer (a different ffmpeg build): the stored length wins.
        File.WriteAllText(rig.Library.SourcePath(id), FakeDecoder.Content(1, 3040));
        using var again = new JobRig(root: rig.Root);
        again.Manager.Resume(id);
        again.Manager.Start();
        again.WaitIdle();
        Assert.Equal(3000, again.Library.Info(id).NumSamples);
        Assert.True(again.Library.IsComplete(id));
    }

    [Fact]
    public void Stop_commits_the_chunk_in_flight_and_leaves_the_library_consistent()
    {
        using var rig = new JobRig();
        var gate = rig.Separator.Arm();
        var id = rig.Manager.Submit(rig.Source(1, 4000)).Id;
        rig.Manager.Start();
        gate.WaitEntered();
        var stopper = new Thread(() => rig.Manager.Stop(TimeSpan.FromSeconds(20)));
        stopper.Start();
        Thread.Sleep(50);
        gate.Open();
        stopper.Join();

        var info = rig.Library.Info(id);
        Assert.True(info.ChunksReady[0]);
        Assert.False(info.Complete);
        Assert.Equal(LockState.None, rig.Library.GetLockState(id)); // the lock went with the worker
        Assert.NotEmpty(rig.Library.ReadChunk(id, 0));
    }
}
