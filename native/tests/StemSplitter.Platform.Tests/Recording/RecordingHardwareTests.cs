using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Recording;
using StemSplitter.Platform.Audio;
using StemSplitter.Platform.Tests.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Recording;

/// <summary>
/// Records ten seconds of real playback through the post-master tap and checks the file. Output only: no input device is
/// opened, so no microphone prompt can appear (the input path is exercised through the app bundle in M20). The tone is
/// -30 dBFS or lower, as every hardware test is, and silent (master at 0) where <see cref="DeviceHardwareTests.Silent"/> says so.
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public class RecordingHardwareTests
{
    private const int Rate = 44100;
    private const int Stems = 4;
    private const float StemAmplitude = 0.0079f;   // four of them sum to at most 0.0316, i.e. -30 dBFS
    private const int Seconds = 10;

    private readonly ITestOutputHelper _out;

    public RecordingHardwareTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Ten_seconds_of_playback_are_recorded_with_the_right_length_and_level_and_the_file_plays_back()
    {
        string folder = Directory.CreateTempSubdirectory("rec-hw").FullName;
        try
        {
            await using var engine = new MiniAudioEngine();
            Assert.True(engine.Output.Supported, engine.Output.Reason);
            engine.Open(new AudioEngineConfig(null, null, Stems));
            // Silent on Windows (BEAST is a shared server): the master is at 0, so the post-master file must be exact zeros.
            bool silent = DeviceHardwareTests.Silent;
            if (silent) engine.SetMasterGain(0f);

            using var recorder = new Recorder(engine, new SystemClock(), new RecorderOptions { Folder = folder, TimeZone = TimeZoneInfo.Utc });
            long target = (long)Seconds * Rate;

            // Prime a second, then keep about a second queued from a feeder thread, as the player does.
            long written = 0;
            var buffer = new float[1024 * Stems * 2];
            void Fill(long upTo)
            {
                while (written < upTo)
                {
                    Tone(buffer, 1024, written);
                    int n = engine.Write(buffer, 0);
                    written += n;
                    if (n < 1024) return;
                }
            }
            Fill(Rate);

            string path = recorder.Start(new RecordRequest("hardware test", false, default));
            using var stop = new CancellationTokenSource();
            var feeder = new Thread(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    if (engine.QueuedFrames < Rate) Fill(Math.Min(written + Rate / 4, target + Rate));
                    Thread.Sleep(10);
                }
            }) { IsBackground = true, Name = "feeder" };
            feeder.Start();

            var wall = Stopwatch.StartNew();
            engine.Start();
            while (engine.Clock.FramesPlayed < target && wall.Elapsed < TimeSpan.FromSeconds(Seconds + 15))
                await Task.Delay(100, TestContext.Current.CancellationToken);
            engine.Stop();
            stop.Cancel();
            feeder.Join();
            var result = recorder.Stop();
            var clock = engine.Clock;

            // The file: a complete 24-bit 44.1 kHz stereo WAV.
            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
            Assert.Equal(Rate, (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24)));
            Assert.Equal(24, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34)));
            long dataBytes = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40));
            Assert.Equal(bytes.Length - 44, dataBytes);
            long frames = dataBytes / 6;
            Assert.Equal(frames, result.Frames);
            Assert.Null(result.Error);

            // Length: what the device played, to within a callback or two.
            Assert.True(clock.FramesPlayed >= target, $"played {clock.FramesPlayed} of {target} frames");
            Assert.InRange(frames - clock.FramesPlayed, -2048, 2048);
            Assert.InRange(frames / (double)Rate, Seconds - 0.1, Seconds + 0.5);
            Assert.Equal(0, clock.Underruns);
            Assert.Equal(0, engine.Stats.RecordOverruns);

            // Level: the peak and the RMS of what was played, from the signal itself.
            var (peak, rms) = Measure(bytes);
            var (expectedPeak, expectedRms) = ExpectedLevels(Seconds);
            double peakDb = Db(peak), rmsDb = Db(rms), expectedPeakDb = Db(expectedPeak), expectedRmsDb = Db(expectedRms);
            _out.WriteLine($"frames {frames}, played {clock.FramesPlayed}, peak {peakDb:F2} dBFS (expected {expectedPeakDb:F2}), rms {rmsDb:F2} dBFS (expected {expectedRmsDb:F2})");
            if (silent)
            {
                Assert.Equal(0, peak); // the record tap is after the master fader
            }
            else
            {
                Assert.InRange(peakDb, expectedPeakDb - 0.5, expectedPeakDb + 0.5);
                Assert.InRange(rmsDb, expectedRmsDb - 0.5, expectedRmsDb + 0.5);
                Assert.True(peakDb <= -29.5, $"the tone was louder than -30 dBFS: {peakDb:F2}");
            }

            WriteReport(path, new
            {
                measuredUtc = DateTimeOffset.UtcNow,
                device = engine.Devices(DeviceKind.Output).FirstOrDefault(d => d.IsDefault)?.Name,
                framesRecorded = frames,
                framesPlayed = clock.FramesPlayed,
                seconds = Math.Round(frames / (double)Rate, 3),
                peakDbfs = Math.Round(peakDb, 2),
                expectedPeakDbfs = Math.Round(expectedPeakDb, 2),
                rmsDbfs = Math.Round(rmsDb, 2),
                expectedRmsDbfs = Math.Round(expectedRmsDb, 2),
                underruns = clock.Underruns,
                recordOverruns = engine.Stats.RecordOverruns,
            });
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static (double Peak, double Rms) Measure(byte[] wav)
    {
        double peak = 0, sumSquares = 0;
        long count = (wav.Length - 44) / 3;
        for (long i = 0; i < count; i++)
        {
            int at = 44 + (int)i * 3;
            int v = ((wav[at] | (wav[at + 1] << 8) | (wav[at + 2] << 16)) << 8) >> 8;
            double x = v / 8388607.0;
            peak = Math.Max(peak, Math.Abs(x));
            sumSquares += x * x;
        }
        return (peak, Math.Sqrt(sumSquares / count));
    }

    /// <summary>The peak and RMS of the summed stems over the length of the test, worked out from the formula.</summary>
    private static (double Peak, double Rms) ExpectedLevels(int seconds)
    {
        var frame = new float[Stems * 2];
        double peak = 0, sumSquares = 0;
        long n = (long)seconds * Rate;
        for (long i = 0; i < n; i++)
        {
            Tone(frame, 1, i);
            float sum = 0;
            for (int s = 0; s < Stems; s++) sum += frame[s * 2];
            peak = Math.Max(peak, Math.Abs(sum));
            sumSquares += (double)sum * sum;
        }
        return (peak, Math.Sqrt(sumSquares / n));
    }

    private static double Db(double linear) => 20 * Math.Log10(Math.Max(linear, 1e-12));

    private static void Tone(float[] dest, int frames, long start)
    {
        ReadOnlySpan<double> hz = stackalloc double[] { 110, 220, 330, 440 };
        for (int i = 0; i < frames; i++)
        {
            double t = (double)(start + i) / Rate;
            for (int s = 0; s < Stems; s++)
            {
                float v = StemAmplitude * (float)Math.Sin(2 * Math.PI * hz[s] * t);
                dest[(i * Stems + s) * 2] = v;
                dest[(i * Stems + s) * 2 + 1] = v;
            }
        }
    }

    /// <summary>Leaves the numbers in native/artifacts/gate/recording-hardware.json and a copy of the file beside it, for the summary and for afinfo.</summary>
    private void WriteReport(string wavPath, object report)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.Name != "artifacts") dir = dir.Parent;
        if (dir is null) return;
        var gate = Directory.CreateDirectory(Path.Combine(dir.FullName, "gate"));
        File.WriteAllText(Path.Combine(gate.FullName, "recording-hardware.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        File.Copy(wavPath, Path.Combine(gate.FullName, "recording-hardware.wav"), overwrite: true);
        _out.WriteLine($"written to {gate.FullName}");
    }
}
