#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Hosting.Tests.Integration;

/// <summary>
/// A whole host built with fakes (library, job manager, player, command bus, <see cref="FakeAudioEngine"/> on a manual
/// clock), driven only through the command bus: load a track, play, mute, solo, fade, seek and pause, and compare what
/// the fake engine rendered with the mix computed here from the library's own samples, sample by sample. The expected
/// mix is written from the mixer rules in the plan, not by calling the player's code.
/// </summary>
public class PlaybackRenderTests : IAsyncLifetime
{
    private const int Rate = 44100;
    private const long Samples = 40_000;
    private const int Chunk = 10_000;
    private static readonly string[] Names = { "drums", "bass", "other", "vocals" };

    private CommandRig _rig = null!;
    private FakeAudioEngine _audio = null!;
    private ManualClock _clock = null!;
    private StemPlayer _player = null!;
    private float[][][] _stems = null!; // [stem][channel][sample], read back from the library (int16 steps, exactly)
    private string _id = null!;

    public async ValueTask InitializeAsync()
    {
        _rig = await CommandRig.StartAsync();
        _audio = _rig.App.Host.Get<FakeAudioEngine>();
        _clock = _rig.App.Host.Get<ManualClock>();
        _player = _rig.App.Host.Get<StemPlayer>();

        // Every stem and channel is a different signal, so a swapped stem, a swapped channel or a slipped sample shows.
        string source = Path.Combine(_rig.Temp, "mix.bin");
        File.WriteAllText(source, "mix");
        _id = StemLibrary.TrackIdForFile(source, "htdemucs");
        var library = _rig.App.Library;
        library.CreateTrack(new NewTrack(_id, "mix", "htdemucs", Names, Samples, source, Chunk));
        for (int chunk = 0; chunk < Samples / Chunk; chunk++)
        {
            var data = new float[Names.Length * 2 * Chunk];
            for (int s = 0; s < Names.Length; s++)
            for (int c = 0; c < 2; c++)
            for (int i = 0; i < Chunk; i++)
            {
                long p = (long)chunk * Chunk + i;
                data[(s * 2 + c) * Chunk + i] = ((p * 7 + s * 131 + c * 17) % 400 - 200) / 1000f;
            }
            library.WriteChunk(_id, chunk, data);
        }

        _stems = new float[Names.Length][][];
        for (int s = 0; s < Names.Length; s++) _stems[s] = new[] { new float[Samples], new float[Samples] };
        for (int chunk = 0; chunk < Samples / Chunk; chunk++)
        {
            var back = library.ReadChunk(_id, chunk);
            for (int s = 0; s < Names.Length; s++)
            for (int c = 0; c < 2; c++)
                Array.Copy(back, (s * 2 + c) * Chunk, _stems[s][c], (long)chunk * Chunk, Chunk);
        }
    }

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    // ------------------------------------------------------------------------------------------ the mixer, as the plan states it

    /// <summary>Fader positions and switches for the four stems, and the master, as a user would set them.</summary>
    private sealed class Mix
    {
        public readonly double[] Db = new double[4];
        public readonly bool[] Mute = new bool[4];
        public readonly bool[] Solo = new bool[4];
        public double MasterDb;
        public double SoloOthersDb = -60;

        /// <summary>
        /// Gain from +6 to -60 dB, -60 is silence; any solo silences every non-solo stem, or with soft solo plays it
        /// <see cref="SoloOthersDb"/> under its fader; mute wins over solo.
        /// </summary>
        public float Gain(int stem)
        {
            if (Mute[stem]) return 0;
            double db = Db[stem];
            if (Solo.Any(x => x) && !Solo[stem])
            {
                if (SoloOthersDb <= -60) return 0;
                if (db <= -60) return 0;
                return (float)(Math.Pow(10, db / 20) * Math.Pow(10, SoloOthersDb / 20));
            }
            return db <= -60 ? 0 : (float)Math.Pow(10, db / 20);
        }

        public float Master => MasterDb <= -60 ? 0 : (float)Math.Pow(10, MasterDb / 20);
    }

    private readonly Mix _mix = new();

    /// <summary>The engine's arithmetic: each stem times its gain, summed in stem order, times the master.</summary>
    private float[] Expected(long start, int frames)
    {
        var mix = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        for (int c = 0; c < 2; c++)
        {
            float sum = 0;
            for (int s = 0; s < Names.Length; s++) sum += _stems[s][c][start + i] * _mix.Gain(s);
            mix[i * 2 + c] = sum * _mix.Master;
        }
        return mix;
    }

    // ------------------------------------------------------------------------------------------------- driving

    private long _position; // the sample the next rendered frame is, tracked here from what the engine has rendered

    /// <summary>Lets the clock run for about this many frames and returns what the engine rendered, as interleaved L R.</summary>
    private float[] Render(int frames)
    {
        _player.Pump(); // top the queue up first, so the engine never runs dry in the test
        _clock.Advance(TimeSpan.FromTicks((long)Math.Round(frames * 10_000_000.0 / Rate)));
        _player.Pump();
        var all = new List<float>();
        var buffer = new float[8192];
        int n;
        while ((n = _audio.ReadRecordTap(buffer)) > 0) all.AddRange(buffer.Take(n * 2));
        return all.ToArray();
    }

    /// <summary>Renders a stretch and checks it against the expected mix for the current settings; returns the frames rendered.</summary>
    private async Task<int> Check(int frames, string what)
    {
        var got = Render(frames);
        int rendered = got.Length / 2;
        // The clock is whole 100 ns ticks; the engine rounds and carries the remainder, so a step is off by at most a frame.
        Assert.InRange(rendered, frames - 1, frames + 1);
        var expected = Expected(_position, rendered);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - got[i]) <= 1e-6f,
                $"{what}: frame {_position + i / 2} channel {i % 2}: expected {expected[i]}, the engine rendered {got[i]}");
        _position += rendered;
        Assert.Equal(_position, (await _rig.Ok<PlayerSnapshotWire>("status")).PositionSamples);
        return rendered;
    }

    private async Task Mute(int stem, bool on)
    {
        await _rig.Ok<MixerResult>("stem.mute", new { stem = Names[stem], on });
        _mix.Mute[stem] = on;
    }

    private async Task Solo(int stem, bool on)
    {
        await _rig.Ok<MixerResult>("stem.solo", new { stem = Names[stem], on });
        _mix.Solo[stem] = on;
    }

    // -------------------------------------------------------------------------------------------------- the test

    [Fact]
    public async Task What_the_engine_renders_follows_play_mute_solo_gain_seek_and_pause_sample_by_sample()
    {
        var loaded = await _rig.Ok<LoadResult>("load", new { id = _id });
        Assert.Equal(Samples, loaded.Track.NumSamples);
        Assert.Equal(PlayerStatus.Ready, (await _rig.Ok<PlayerSnapshotWire>("status")).Status);

        await _rig.Ok<TransportResult>("play");
        await Check(3000, "all four stems at 0 dB");

        await Mute(1, true);
        await Check(3000, "bass muted");

        await Solo(3, true);
        await Check(3000, "vocals soloed (everything else silent, bass muted as well)");

        await Solo(0, true);
        await Check(3000, "drums and vocals soloed");

        await Mute(3, true);
        await Check(3000, "vocals soloed and muted (mute wins, so only the drums)");

        await _rig.Ok<MixerResult>("solo.others", new { db = -18.0 });
        _mix.SoloOthersDb = -18;
        await Check(3000, "soft solo: drums at their fader, other 18 dB down, bass and vocals muted");

        await _rig.Ok<MixerResult>("mixer.reset");
        Array.Clear(_mix.Mute); Array.Clear(_mix.Solo); Array.Clear(_mix.Db); _mix.MasterDb = 0;
        await Check(3000, "reset (the soft solo level stays, with nothing soloed it changes nothing)");

        await Solo(1, true);
        await Check(3000, "bass soloed with soft solo kept by the reset");
        await _rig.Ok<MixerResult>("solo.others", new { db = -60.0 });
        _mix.SoloOthersDb = -60;
        await Check(3000, "soft solo off: a plain solo again");
        await Solo(1, false);

        await _rig.Ok<MixerResult>("stem.gain", new { stem = "other", db = -6.0 });
        _mix.Db[2] = -6;
        await _rig.Ok<MixerResult>("master.gain", new { db = -3.0 });
        _mix.MasterDb = -3;
        await Check(3000, "other at -6 dB and the master at -3 dB");

        await _rig.Ok<MixerResult>("stem.gain", new { stem = "drums", db = -60.0 });
        _mix.Db[0] = -60;
        await Check(2000, "drums at -60 dB, which is silence");

        // Pause: the clock runs and nothing is rendered; play carries on from the same sample.
        await _rig.Ok<TransportResult>("pause");
        Assert.Empty(Render(5000));
        Assert.Equal(_position, (await _rig.Ok<PlayerSnapshotWire>("status")).PositionSamples);
        await _rig.Ok<TransportResult>("play");
        await Check(2000, "after a pause");

        // Seek while playing: what is rendered next is the audio at the new place, none of the old queue.
        _player.Pump();
        await _rig.Ok<TransportResult>("seek", new { seconds = 30_000.0 / Rate });
        _position = 30_000;
        Assert.Equal(30_000, (await _rig.Ok<PlayerSnapshotWire>("status")).PositionSamples);
        await Check(3000, "after a seek to sample 30000");

        // Play to the end: every remaining sample is rendered, none twice, and the player says it has ended.
        long left = Samples - _position;
        int rendered = 0;
        while (_position < Samples)
            rendered += await Check((int)Math.Min(3000, Samples - _position), "to the end");
        Assert.Equal(left, rendered);
        Assert.Equal(PlayerStatus.Ended, (await _rig.Ok<PlayerSnapshotWire>("status")).Status);
        Assert.Equal(0, _player.Underruns);
    }

    [Fact]
    public async Task A_solo_with_nothing_soloed_again_brings_every_stem_back()
    {
        await _rig.Ok<LoadResult>("load", new { id = _id });
        await _rig.Ok<TransportResult>("play");
        await Solo(2, true);
        await Check(1500, "other soloed");
        await Solo(2, false);
        await Check(1500, "the solo cleared");
    }
}
