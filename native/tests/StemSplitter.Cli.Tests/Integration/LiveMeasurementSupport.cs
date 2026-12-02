#pragma warning disable xUnit1051 // hardware measurements: a cancelled test run is handled by the timeouts in the tests
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests.Live;
using StemSplitter.Platform.Audio;
using StemSplitter.Tests;

namespace StemSplitter.Cli.Tests.Integration;

/// <summary>A click track: short loud clicks at a fixed interval, written as a 16-bit stereo 44.1 kHz WAV (and, for long runs, packed to ALAC).</summary>
internal static class ClickTrack
{
    public const int Rate = 44100;

    /// <summary>One click: 3 kHz, 3 ms, decaying fast, so the first samples already cross the trace's click threshold.</summary>
    public static float[] Click(double amplitude)
    {
        int n = Rate * 3 / 1000;
        var click = new float[n];
        for (int i = 0; i < n; i++) click[i] = (float)(amplitude * Math.Sin(2 * Math.PI * 3000 * (i + 1) / Rate) * Math.Exp(-i / (0.0012 * Rate)));
        return click;
    }

    /// <summary>Writes <paramref name="count"/> clicks, <paramref name="intervalSeconds"/> apart, the first after <paramref name="leadSeconds"/> of silence, and a second of silence at the end.</summary>
    public static string Write(string folder, string name, double leadSeconds, double intervalSeconds, int count, double amplitude = 0.6)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        var click = Click(amplitude);
        long frames = (long)Math.Round((leadSeconds + intervalSeconds * count + 1) * Rate);
        var samples = new short[frames * 2];
        for (int c = 0; c < count; c++)
        {
            long at = (long)Math.Round((leadSeconds + c * intervalSeconds) * Rate);
            for (int i = 0; i < click.Length && at + i < frames; i++)
            {
                short v = (short)Math.Round(click[i] * short.MaxValue);
                samples[(at + i) * 2] = v;
                samples[(at + i) * 2 + 1] = v;
            }
        }
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        int dataBytes = samples.Length * 2;
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(Rate);
        w.Write(Rate * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (short s in samples) w.Write(s);
        return path;
    }

    /// <summary>A click track of any length: a tile of <paramref name="tileSeconds"/> repeated by ffmpeg into ALAC, which packs the silence to almost nothing.</summary>
    public static async Task<string> WriteLongAsync(string folder, string name, double totalSeconds, double intervalSeconds, double amplitude = 0.6)
    {
        string tile = Write(folder, "tile.wav", 0.5, intervalSeconds, 1, amplitude); // 0.5 s + one interval + 1 s
        double tileSeconds = 0.5 + intervalSeconds + 1;
        // The tile has 1 s of tail after the click; trim it so the repeat period is exactly the interval.
        string trimmed = Path.Combine(folder, "tile-exact.wav");
        await Ffmpeg("-y", "-i", tile, "-af", $"atrim=start=0.5:end={0.5 + intervalSeconds},asetpts=N/SR/TB", trimmed);
        string path = Path.Combine(folder, name);
        int loops = (int)Math.Ceiling(totalSeconds / intervalSeconds);
        await Ffmpeg("-y", "-stream_loop", (loops - 1).ToString(CultureInfo.InvariantCulture), "-i", trimmed, "-t", totalSeconds.ToString(CultureInfo.InvariantCulture), "-c:a", "alac", path);
        _ = tileSeconds;
        return path;
    }

    private static async Task Ffmpeg(params string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.True(p.ExitCode == 0, "ffmpeg failed: " + err);
    }
}

/// <summary>Facts about the machine's audio that the delay figures depend on.</summary>
internal static class DeviceFacts
{
    /// <summary>The default output's latency as the audio shim reports it (device latency, safety offset, stream latency and buffer, plus the rate converter), by opening it for a moment in this process. Output needs no permission.</summary>
    public static async Task<double> OutputLatencySecondsAsync(string? outputDeviceId = null)
    {
        await using var engine = new MiniAudioEngine();
        engine.Open(new AudioEngineConfig(outputDeviceId, null, 4));
        engine.SetMasterGain(0f);
        engine.Start();
        await Task.Delay(400);
        double latency = engine.Clock.OutputLatencySeconds;
        engine.Close();
        return latency;
    }

    /// <summary>Runs <c>afplay</c> on a file and returns once it is a Core Audio client.</summary>
    public static async Task<Process> PlayAsync(string file)
    {
        var p = Process.Start(new ProcessStartInfo("/usr/bin/afplay", file))!;
        await Task.Delay(1500);
        return p;
    }

    /// <summary>Kills a process quietly.</summary>
    public static void Stop(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(); } }
        catch (InvalidOperationException) { /* gone */ }
        p.Dispose();
    }

    /// <summary>The app's CPU time used so far in seconds (<c>ps</c> cputime), its resident memory in MB, and the GPU's device utilization in percent (the accelerator's performance statistics, which count every process); NaN when a figure cannot be read.</summary>
    public static async Task<(double CpuSeconds, double RssMb, double GpuPercent)> LoadAsync(int pid)
    {
        double cpu = double.NaN, rss = double.NaN, gpu = double.NaN;
        string ps = (await Run("/bin/ps", "-o", "cputime=,rss=", "-p", pid.ToString(CultureInfo.InvariantCulture))).Trim();
        string[] f = ps.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length == 2)
        {
            // cputime is [[h:]m:]s.ss
            double seconds = 0;
            foreach (string part in f[0].Split(':')) seconds = seconds * 60 + double.Parse(part, CultureInfo.InvariantCulture);
            cpu = seconds;
            rss = double.Parse(f[1], CultureInfo.InvariantCulture) / 1024;
        }
        string io = await Run("/usr/sbin/ioreg", "-r", "-d", "1", "-w0", "-c", "IOAccelerator");
        int at = io.IndexOf("\"Device Utilization %\"=", StringComparison.Ordinal);
        if (at >= 0)
        {
            int start = at + "\"Device Utilization %\"=".Length;
            int end = start;
            while (end < io.Length && char.IsDigit(io[end])) end++;
            if (double.TryParse(io.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double g)) gpu = g;
        }
        return (cpu, rss, gpu);
    }

    /// <summary>The name of the default output device, for the results.</summary>
    public static async Task<string> DefaultOutputNameAsync()
    {
        await using var engine = new MiniAudioEngine();
        return engine.Devices(DeviceKind.Output).FirstOrDefault(d => d.IsDefault)?.Name ?? "?";
    }

    private static async Task<string> Run(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return text;
    }
}

/// <summary>What a measurement run found, as written next to the gate's logs for the results document.</summary>
internal sealed record LiveDelayReport(
    string Name,
    double StatedDelaySeconds,
    double OutputLatencySeconds,
    int ClicksSeen,
    IReadOnlyList<LiveDelayReport.Run> Runs,
    double FirstClickDelayMs)
{
    public sealed record Run(int Segment, string How, long Anchor, int Clicks, double MeanMs, double StdDevMs, double MinMs, double MaxMs);

    public static LiveDelayReport From(string name, LiveTraceAnalysis analysis, double statedSeconds, double outputLatency, IReadOnlyList<TracedClick> clicks, IReadOnlyList<string> hows)
    {
        var segments = analysis.Segments();
        var runs = new List<Run>();
        foreach (var segment in segments)
        {
            var stats = DelayStats.Of(clicks.Where(c => c.Segment == segment.Index).Select(c => c.DelaySeconds));
            runs.Add(new Run(segment.Index, segment.Index < hows.Count ? hows[segment.Index] : "?", segment.Anchor, stats.Count, stats.MeanMs, stats.StdDevMs, stats.MinMs, stats.MaxMs));
        }
        return new LiveDelayReport(name, statedSeconds, outputLatency, analysis.ClickCount, runs, clicks.Count > 0 ? clicks[0].DelaySeconds * 1000 : double.NaN);
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
}
