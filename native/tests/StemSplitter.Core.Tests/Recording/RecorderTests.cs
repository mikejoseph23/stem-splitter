#pragma warning disable xUnit1051
using StemSplitter.Core.Platform;
using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Tests.Recording;

public class RecorderTests
{
    private const int Rate = RecorderRig.Rate;

    private static readonly float[] Unity = { 1f, 1f };

    private static RecordRequest Plain(string label = "Song") => new(label, false, default);

    /// <summary>A request that shifts the stems by <paramref name="shiftFrames"/>: 0.1 ms of it is input latency, the rest output latency.</summary>
    private static RecordRequest Aligned(int shiftFrames, int monitorDelayFrames = 0, Func<RecordingGains>? gains = null, bool shared = true) =>
        new("Take", true,
            new LatencyReport(shiftFrames / (double)Rate - 0.0001, 0.0001, monitorDelayFrames / (double)Rate, shared),
            gains ?? (() => new RecordingGains(0.5f, 0.5f)));

    // ------------------------------------------------------------------------------------ playback only

    [Fact]
    public void The_recorded_file_is_the_mix_sample_for_sample_at_the_stems_gains_and_mutes()
    {
        using var rig = new RecorderRig();
        rig.Audio.SetStemGain(0, 0.5f);
        rig.Audio.SetStemGain(1, 0f);           // muted
        rig.Audio.SetMasterGain(0.5f);
        const int n = 10_000;
        rig.QueueStems(0, n);

        string path = rig.Recorder.Start(Plain());
        rig.Play(n);
        var result = rig.Recorder.Stop();

        var expected = new List<float>();
        for (int f = 0; f < n; f++)
            for (int c = 0; c < 2; c++) expected.Add((float)rig.Stem(f, c, new[] { 0.5f, 0f }, 0.5f));
        var wav = WavFile.Read(path);
        Assert.Equal(WavFile.Quantize(expected), wav.Samples);
        Assert.Equal(n, wav.Frames);
        Assert.Equal(n, result.Frames);
        Assert.Equal(n / (double)Rate, result.Seconds, 9);
        Assert.False(result.Aligned);
        Assert.Null(result.Error);
        Assert.Equal(path, result.Path);
        Assert.False(rig.Recorder.IsRecording);
    }

    [Fact]
    public void Recording_starts_now_not_with_what_the_tap_held_before()
    {
        using var rig = new RecorderRig();
        rig.QueueStems(0, 3000);
        rig.Play(1000);                             // played before anyone recorded
        rig.Recorder.Start(Plain());
        rig.Play(2000);
        var result = rig.Recorder.Stop();

        Assert.Equal(2000, result.Frames);
        var expected = Enumerable.Range(1000, 2000).SelectMany(f => new[] { 0, 1 }.Select(c => (float)rig.Stem(f, c, Unity, 1f)));
        Assert.Equal(WavFile.Quantize(expected), WavFile.Read(result.Path).Samples);
    }

    [Fact]
    public void Pumping_in_steps_gives_the_same_file_as_one_pass()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000 });
        rig.QueueStems(0, 25_000);
        string path = rig.Recorder.Start(Plain());
        for (int i = 0; i < 25; i++) { rig.Play(1000); rig.Recorder.Pump(); }
        var result = rig.Recorder.Stop();

        Assert.Equal(25_000, result.Frames);
        var expected = Enumerable.Range(0, 25_000).SelectMany(f => new[] { 0, 1 }.Select(c => (float)rig.Stem(f, c, Unity, 1f)));
        Assert.Equal(WavFile.Quantize(expected), WavFile.Read(path).Samples);
    }

    // ---------------------------------------------------------------------------------------- alignment

    /// <summary>The file as performed: stems delayed by <paramref name="shift"/>, the input where it was, and a tail of <paramref name="shift"/> frames.</summary>
    private static int[] ExpectedAligned(RecorderRig rig, int n, int shift, int monitorDelay, float master, float monitor, float[] gains)
    {
        var expected = new List<float>();
        for (long k = 0; k < n + shift; k++)
        {
            for (int c = 0; c < 2; c++)
            {
                long stemFrame = k - shift;
                double stems = stemFrame >= 0 && stemFrame < n ? rig.Stem(stemFrame, c, gains, master) : 0;
                long j = k - monitorDelay;
                double mon = j >= 0 && j < n ? RecorderRig.InputValue(j, c) * (double)master * monitor : 0;
                expected.Add((float)(stems + mon));
            }
        }
        return WavFile.Quantize(expected);
    }

    [Fact]
    public void With_monitoring_the_stems_are_shifted_by_the_round_trip_latency_and_the_input_stays_put()
    {
        using var rig = new RecorderRig();
        rig.Audio.SetMonitor(true, 0.5f);
        rig.Audio.SetMasterGain(0.5f);
        rig.Audio.SetStemGain(0, 0.5f);
        const int n = 12_000, shift = 441;
        rig.QueueStems(0, n);

        rig.Recorder.Start(Aligned(shift));
        rig.PushInput(0, n);           // after Start: starting drops what the taps held
        rig.Play(n);
        var result = rig.Recorder.Stop();

        Assert.True(result.Aligned);
        Assert.Equal(shift / (double)Rate, result.ShiftSeconds, 9);
        Assert.Equal(n + shift, result.Frames);                 // the last stems are not cut
        Assert.Equal(ExpectedAligned(rig, n, shift, 0, 0.5f, 0.5f, new[] { 0.5f, 1f }), WavFile.Read(result.Path).Samples);
    }

    [Fact]
    public void The_shift_leaves_a_beat_of_the_stems_and_the_note_played_to_it_on_the_same_frame()
    {
        // A click in the stems at frame 1000 is heard Lo later and played back Li after that: it shows in the input at
        // 1000 + shift. In the file the click in the stems must sit on that same frame, so the two add up there.
        const int n = 6000, shift = 300;
        using var rig = new RecorderRig(stems: 1);
        rig.Audio.SetMonitor(true, 1f);
        var stems = new float[n * 2];
        stems[1000 * 2] = stems[1000 * 2 + 1] = 0.5f;
        rig.Audio.Write(stems, 0);
        var input = new float[n * 2];
        input[(1000 + shift) * 2] = input[(1000 + shift) * 2 + 1] = 0.25f;

        rig.Recorder.Start(new RecordRequest("Click", true, new LatencyReport(0.004, 300 / (double)Rate - 0.004, 0, true), () => new RecordingGains(1f, 1f)));
        rig.Audio.PushInput(input);
        rig.Play(n);
        var wav = WavFile.Read(rig.Recorder.Stop().Path);

        // Both land on one frame, so they add: 0.5 + 0.25. Everything else is silence.
        var loud = Enumerable.Range(0, wav.Samples.Length).Where(i => wav.Samples[i] != 0).ToArray();
        Assert.Equal(new[] { (1000 + shift) * 2, (1000 + shift) * 2 + 1 }, loud);
        Assert.All(loud, i => Assert.Equal(WavWriter.ToInt24(0.75f), wav.Samples[i]));
        Assert.Equal(n + shift, wav.Frames);
    }

    [Fact]
    public void A_monitor_path_that_trails_the_raw_input_is_taken_back_before_it_is_subtracted()
    {
        using var rig = new RecorderRig();
        const int n = 9000, shift = 400, trail = 130;
        rig.Audio.SetMonitor(true, 0.5f);
        rig.Audio.SetMasterGain(0.5f);
        rig.QueueStems(0, n);

        rig.Recorder.Start(Aligned(shift, trail, shared: false));
        rig.Audio.SimulateMonitorDelay(trail);
        rig.PushInput(0, n);
        rig.Play(n);
        var result = rig.Recorder.Stop();

        Assert.Equal(ExpectedAligned(rig, n, shift, trail, 0.5f, 0.5f, Unity), WavFile.Read(result.Path).Samples);
        Assert.Contains("different device", result.Note);
    }

    [Fact]
    public void Turning_the_monitor_off_during_the_recording_keeps_the_shift_and_stops_adding_the_input()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000 });
        const int n = 8000, shift = 250, half = 4000;
        bool monitorOn = true;
        rig.Audio.SetMonitor(true, 0.5f);
        rig.QueueStems(0, n);

        rig.Recorder.Start(Aligned(shift, gains: () => new RecordingGains(1f, monitorOn ? 0.5f : 0f)));
        rig.PushInput(0, n);
        rig.Play(half);
        rig.Recorder.Pump();
        monitorOn = false;
        rig.Audio.SetMonitor(false, 0.5f);
        rig.Play(n - half);
        var result = rig.Recorder.Stop();

        var expected = new List<float>();
        for (long k = 0; k < n + shift; k++)
            for (int c = 0; c < 2; c++)
            {
                long sf = k - shift;
                double stems = sf >= 0 && sf < n ? rig.Stem(sf, c, Unity, 1f) : 0;
                double mon = k < half ? RecorderRig.InputValue(k, c) * 0.5 : 0;
                expected.Add((float)(stems + mon));
            }
        Assert.Equal(WavFile.Quantize(expected), WavFile.Read(result.Path).Samples);
    }

    [Fact]
    public void With_no_latency_to_correct_the_file_is_just_the_tap()
    {
        using var rig = new RecorderRig();
        rig.Audio.SetMonitor(true, 0.5f);
        rig.QueueStems(0, 3000);
        rig.Recorder.Start(new RecordRequest("x", true, new LatencyReport(0, 0), () => new RecordingGains(1f, 0.5f)));
        rig.PushInput(0, 3000);
        rig.Play(3000);
        var result = rig.Recorder.Stop();

        Assert.False(result.Aligned);
        Assert.Equal(3000, result.Frames);
        Assert.Contains("no input latency", result.Note);
        var expected = Enumerable.Range(0, 3000).SelectMany(f => new[] { 0, 1 }.Select(c => (float)(rig.Stem(f, c, Unity, 1f) + RecorderRig.InputValue(f, c) * 0.5)));
        Assert.Equal(WavFile.Quantize(expected), WavFile.Read(result.Path).Samples);
    }

    [Fact]
    public void A_latency_of_more_than_two_seconds_is_cut_to_two_and_says_so()
    {
        using var rig = new RecorderRig();
        rig.Audio.SetMonitor(true, 0.5f);
        rig.QueueStems(0, 1000);
        rig.Recorder.Start(new RecordRequest("x", true, new LatencyReport(5, 0.01), () => new RecordingGains(1f, 0.5f)));
        rig.PushInput(0, 1000);
        rig.Play(1000);
        var result = rig.Recorder.Stop();

        Assert.Equal(2.0, result.ShiftSeconds, 6);
        Assert.Equal(1000 + 2 * Rate, result.Frames);
        Assert.Contains("two seconds", result.Note);
    }

    // ------------------------------------------------------------------------------------- crash safety

    [Fact]
    public void The_file_is_a_complete_playable_wav_at_every_moment_of_the_recording()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 500 });
        rig.QueueStems(0, 6000);
        string path = rig.Recorder.Start(Plain());
        Assert.Equal(0, WavFile.Read(path).Frames);              // right after Start
        long last = 0;
        for (int i = 1; i <= 6; i++)
        {
            rig.Play(1000);
            rig.Recorder.Pump();
            var wav = WavFile.Read(path);                        // the header and the length agree while the file is still open
            Assert.Equal(i * 1000L, wav.Frames);
            Assert.True(wav.Frames > last);
            last = wav.Frames;
        }
        // "Crash": the recorder is simply abandoned. Everything up to the last pump is on disk.
        string copy = path + ".crash";
        File.Copy(path, copy);
        Assert.Equal(6000, WavFile.Read(copy).Frames);
    }

    // ------------------------------------------------------------------------------------- stopping early

    [Fact]
    public void A_full_disk_ends_the_recording_cleanly_and_keeps_what_was_written()
    {
        FailingStream? disk = null;
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000 }, openFile: p => disk = new FailingStream(new FileStream(p, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read), 44 + 3000 * 6));
        var seen = new List<RecordingProgress>();
        rig.Recorder.Changed += p => seen.Add(p);
        rig.QueueStems(0, 10_000);
        string path = rig.Recorder.Start(Plain());
        rig.Play(10_000);
        rig.Recorder.Pump();

        Assert.False(rig.Recorder.IsRecording);
        var result = rig.Recorder.Stop();
        Assert.Contains("disk is full", result.Error);
        Assert.Equal(3000, result.Frames);
        Assert.Equal(3000, WavFile.Read(path).Frames);            // a complete file, playable
        Assert.Equal(3000 / (double)Rate, result.Seconds, 9);
        var last = seen[^1];
        Assert.False(last.Active);
        Assert.Contains("disk is full", last.Error);
        Assert.NotNull(disk);
    }

    [Fact]
    public void Another_write_error_names_the_reason_and_the_file_holds_only_whole_frames_the_header_counts()
    {
        // The disk takes three blocks and then 600 bytes of the fourth: the half-written bytes are taken off again.
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000 }, openFile: p => new FailingStream(new FileStream(p, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read), 44 + 3000 * 6 + 600, new IOException("Input/output error")));
        rig.QueueStems(0, 5000);
        string path = rig.Recorder.Start(Plain());
        rig.Play(5000);
        var result = rig.Recorder.Stop();
        Assert.Contains("Input/output error", result.Error);
        Assert.Equal(3000, result.Frames);
        Assert.Equal(3000, WavFile.Read(path).Frames);
    }

    [Fact]
    public void A_vanished_device_ends_the_recording_cleanly()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000 });
        rig.QueueStems(0, 5000);
        string path = rig.Recorder.Start(Plain());
        rig.Play(2000);
        rig.Recorder.Pump();
        rig.Audio.SimulateDeviceLost();
        rig.Recorder.Pump();

        Assert.False(rig.Recorder.IsRecording);
        var result = rig.Recorder.Stop();
        Assert.Equal(Recorder.DeviceLostSentence, result.Error);
        Assert.Equal(2000, WavFile.Read(path).Frames);
    }

    [Fact]
    public void The_size_limit_of_the_wav_format_stops_the_recording_before_it_is_reached()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 1000, MaxFrames = 5000 });
        rig.QueueStems(0, 20_000);
        string path = rig.Recorder.Start(Plain());
        for (int i = 0; i < 20; i++) { rig.Play(1000); rig.Recorder.Pump(); }
        var result = rig.Recorder.Stop();

        Assert.Contains("size limit", result.Error);
        Assert.InRange(result.Frames, 1, 5000);
        Assert.Equal(result.Frames, WavFile.Read(path).Frames);
    }

    // ----------------------------------------------------------------------------------------- starting

    [Fact]
    public void A_second_start_is_refused_while_recording()
    {
        using var rig = new RecorderRig();
        string path = rig.Recorder.Start(Plain());
        var ex = Assert.Throws<RecordingException>(() => rig.Recorder.Start(Plain()));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public void Start_refuses_without_room_with_a_folder_that_cannot_be_made_and_with_a_lost_device()
    {
        using (var rig = new RecorderRig(new RecorderOptions { MinFreeBytes = long.MaxValue }))
        {
            // The rig forces MinFreeBytes to 0; build the recorder directly.
            using var strict = new Recorder(rig.Audio, rig.Clock, new RecorderOptions { Folder = rig.Folder, RunThread = false, MinFreeBytes = long.MaxValue });
            Assert.Contains("not enough free disk space", Assert.Throws<RecordingException>(() => strict.Start(Plain())).Message);
            Assert.Empty(rig.Files());
        }
        using (var rig = new RecorderRig())
        {
            string blocker = Path.Combine(rig.Folder, "file");
            File.WriteAllText(blocker, "x");
            using var inside = new Recorder(rig.Audio, rig.Clock, new RecorderOptions { Folder = Path.Combine(blocker, "sub"), RunThread = false, MinFreeBytes = 0 });
            Assert.Contains("could not be made", Assert.Throws<RecordingException>(() => inside.Start(Plain())).Message);
        }
        using (var rig = new RecorderRig())
        {
            rig.Audio.SimulateDeviceLost();
            Assert.Equal(FakeAudioEngine.LostReason, Assert.Throws<RecordingException>(() => rig.Recorder.Start(Plain())).Message);
            Assert.Empty(rig.Files());
        }
    }

    [Fact]
    public void Two_recordings_started_in_the_same_second_do_not_overwrite_each_other()
    {
        using var rig = new RecorderRig();
        string a = rig.Recorder.Start(Plain("Same"));
        rig.Recorder.Stop();
        string b = rig.Recorder.Start(Plain("Same"));
        rig.Recorder.Stop();
        Assert.NotEqual(a, b);
        Assert.Equal("2026-01-01 00.00.00 Same.wav", Path.GetFileName(a));
        Assert.Equal("2026-01-01 00.00.00 Same (2).wav", Path.GetFileName(b));
        Assert.Equal(2, rig.Files().Length);
    }

    [Fact]
    public void Stop_with_nothing_recorded_says_so_and_a_second_stop_returns_the_same_result()
    {
        using var rig = new RecorderRig();
        Assert.Contains("no recording", Assert.Throws<RecordingException>(() => rig.Recorder.Stop()).Message);
        rig.Recorder.Start(Plain());
        var first = rig.Recorder.Stop();
        Assert.Same(first, rig.Recorder.Stop());
        Assert.Equal(first, rig.Recorder.LastResult);
    }

    [Fact]
    public void Progress_is_announced_at_the_start_every_second_of_audio_and_at_the_end()
    {
        using var rig = new RecorderRig(new RecorderOptions { BlockFrames = 4096, ProgressSeconds = 1 });
        var seen = new List<RecordingProgress>();
        rig.Recorder.Changed += p => seen.Add(p);
        rig.QueueStems(0, 31 * (Rate / 10));
        rig.Recorder.Start(Plain());
        for (int i = 0; i < 31; i++) { rig.Play(Rate / 10); rig.Recorder.Pump(); }
        rig.Recorder.Stop();

        Assert.True(seen[0].Active);
        Assert.Equal(0, seen[0].Seconds);
        Assert.False(seen[^1].Active);
        Assert.Null(seen[^1].Error);
        Assert.Equal(3.1, seen[^1].Seconds, 3);
        var middle = seen.Skip(1).SkipLast(1).ToList();
        Assert.InRange(middle.Count, 2, 4);
        Assert.All(middle, p => Assert.True(p.Active));
    }

    [Fact]
    public void Disposing_the_recorder_completes_a_running_recording()
    {
        var rig = new RecorderRig();
        rig.QueueStems(0, 2000);
        string path = rig.Recorder.Start(Plain());
        rig.Play(2000);
        rig.Recorder.Dispose();
        Assert.Equal(2000, WavFile.Read(path).Frames);
        rig.Dispose();
    }

    [Fact]
    public async Task The_recorder_thread_empties_the_tap_by_itself()
    {
        using var rig = new RecorderRig(new RecorderOptions { RunThread = true, PollInterval = TimeSpan.FromMilliseconds(5) });
        rig.QueueStems(0, 20_000);
        string path = rig.Recorder.Start(Plain());
        rig.Play(20_000);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (rig.Recorder.Seconds * Rate < 20_000 && DateTime.UtcNow < deadline) await Task.Delay(5, TestContext.Current.CancellationToken);
        var result = rig.Recorder.Stop();

        Assert.Equal(20_000, result.Frames);
        var expected = Enumerable.Range(0, 20_000).SelectMany(f => new[] { 0, 1 }.Select(c => (float)rig.Stem(f, c, Unity, 1f)));
        Assert.Equal(WavFile.Quantize(expected), WavFile.Read(path).Samples);
    }

    /// <summary>Lets a number of bytes through and then fails every write, as a full disk does.</summary>
    private sealed class FailingStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _limit;
        private readonly IOException _failure;

        public FailingStream(FileStream inner, long limit, IOException? failure = null)
        {
            _inner = inner;
            _limit = limit;
            _failure = failure ?? new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            // The header rewrites inside the file are fine; only growing past the limit fails.
            long end = _inner.Position + count;
            if (end > _limit && end > _inner.Length)
            {
                int room = (int)Math.Max(0, _limit - _inner.Position);
                if (room > 0) _inner.Write(buffer, offset, room);   // a partial write, as a disk filling up leaves
                throw _failure;
            }
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            long end = _inner.Position + buffer.Length;
            if (end > _limit && end > _inner.Length)
            {
                int room = (int)Math.Max(0, _limit - _inner.Position);
                if (room > 0) _inner.Write(buffer[..room]);
                throw _failure;
            }
            _inner.Write(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
