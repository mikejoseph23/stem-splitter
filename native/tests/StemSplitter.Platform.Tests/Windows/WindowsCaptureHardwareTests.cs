#pragma warning disable xUnit1051 // hardware tests: a cancelled run is bounded by the timeouts below
using System.Diagnostics;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;
using StemSplitter.Platform.Tests.Audio;
using StemSplitter.Platform.Windows;
using StemSplitter.Platform.Windows.Capture;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>
/// Real WASAPI capture on a Windows machine: an app, the whole system and an input device. Skipped everywhere else.
/// <para>
/// The source is a PowerShell <c>SoundPlayer</c> looping a 440 Hz tone at -70 dBFS (inaudible in practice), started through
/// WMI so it is not in this test's process tree (the whole-system capture leaves our own tree out). When the app is
/// captured with its source muted, Windows turns it down a further 60 dB within the first poll. Every test kills its own
/// source by pid and checks the app's volume is back where it was.
/// </para>
/// </summary>
[Hardware]
[Collection(AudioDeviceCollection.Name)]
public sealed class WindowsCaptureHardwareTests : IDisposable
{
    private const double ToneHz = 440;
    private const double ToneAmplitude = 0.000316; // -70 dBFS
    private const int Rate = 44100;

    private readonly ITestOutputHelper _out;
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-wincap-hw-").FullName;

    public WindowsCaptureHardwareTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private WindowsCaptureProvider Provider(IAudioEngine audio, WindowsCaptureNative native) =>
        new(audio, new WindowsPermissions(), native, new WinStreamOptions(), Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName));

    [Fact]
    public async Task An_app_is_listed_captured_at_its_own_level_while_turned_down_and_put_back_afterwards()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI process loopback is Windows only");
        var native = new WindowsCaptureNative();
        Assert.True(native.Availability.Supported, native.Availability.Reason);
        await using var audio = new WindowsAudioEngine();
        using var source = await ToneSource.StartAsync(_dir, native, _out);
        var provider = Provider(audio, native);

        var target = (await provider.ListTargetsAsync()).FirstOrDefault(t => t.Kind == CaptureKind.App && t.Id.EndsWith("powershell.exe", StringComparison.Ordinal));
        Assert.NotNull(target);
        _out.WriteLine($"target: {target.DisplayName} [{target.Id}]");
        float before = native.AppVolume(source.Pid) ?? -1;

        var events = new List<CaptureEvent>();
        using (var stream = provider.Open(target, new CaptureOptions(MuteSource: true)))
        {
            stream.Changed += e => { lock (events) events.Add(e); };
            stream.Start();
            float during = native.AppVolume(source.Pid) ?? -1;
            var (rms, hz) = Measure(stream, TimeSpan.FromSeconds(3));
            _out.WriteLine($"volume before {before}, during {during}; captured rms {Db(rms):F2} dBFS (tone {Db(ToneAmplitude / Math.Sqrt(2)):F2}), {hz:F0} Hz");
            Assert.InRange(during, SessionDucker.Level * 0.9f, SessionDucker.Level * 1.1f);
            Assert.InRange(Db(rms), Db(ToneAmplitude / Math.Sqrt(2)) - 1.5, Db(ToneAmplitude / Math.Sqrt(2)) + 1.5);
            Assert.InRange(hz, ToneHz - 15, ToneHz + 15);

            source.Kill();
            await WaitFor(() => { lock (events) return events.Any(e => e.Kind == CaptureEventKind.SourceQuit); }, TimeSpan.FromSeconds(5));
            stream.Stop();
        }
        lock (events) foreach (var e in events) _out.WriteLine($"event {e.Kind}: {e.Message}");

        // The app quit while turned down, so its level is still owed; the next listing, with no capture running, pays it
        // back on the app's next run (Windows starts that run at the level it remembers for the program).
        using var again = await ToneSource.StartAsync(_dir, native, _out);
        float remembered = native.AppVolume(again.Pid) ?? -1;
        await provider.ListTargetsAsync();
        float restored = native.AppVolume(again.Pid) ?? -1;
        _out.WriteLine($"next run started at {remembered}, after the listing {restored}");
        Assert.Equal(before, restored, 3);
        Assert.False(File.Exists(Path.Combine(_dir, WindowsCaptureProvider.LedgerFileName)), "a volume is still owed");
    }

    [Fact]
    public async Task Stopping_puts_the_app_volume_back_while_it_still_plays()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI process loopback is Windows only");
        var native = new WindowsCaptureNative();
        await using var audio = new WindowsAudioEngine();
        using var source = await ToneSource.StartAsync(_dir, native, _out);
        float before = native.AppVolume(source.Pid) ?? -1;
        var provider = Provider(audio, native);
        var target = (await provider.ListTargetsAsync()).First(t => t.Kind == CaptureKind.App && t.Id.EndsWith("powershell.exe", StringComparison.Ordinal));

        using (var stream = provider.Open(target, new CaptureOptions(MuteSource: true)))
        {
            stream.Start();
            Measure(stream, TimeSpan.FromSeconds(1));
            stream.Stop();
        }
        float after = native.AppVolume(source.Pid) ?? -1;
        _out.WriteLine($"volume before {before}, after {after}");
        Assert.Equal(before, after, 3);
    }

    [Fact]
    public async Task The_whole_system_is_captured_without_turning_anything_down()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI process loopback is Windows only");
        var native = new WindowsCaptureNative();
        await using var audio = new WindowsAudioEngine();
        using var source = await ToneSource.StartAsync(_dir, native, _out);
        float before = native.AppVolume(source.Pid) ?? -1;
        var provider = Provider(audio, native);

        using var stream = provider.Open(new CaptureTarget(CaptureKind.System, WindowsCaptureProvider.SystemId, "System"), new CaptureOptions(MuteSource: true));
        stream.Start();
        var (rms, hz) = Measure(stream, TimeSpan.FromSeconds(3));
        _out.WriteLine($"system rms {Db(rms):F2} dBFS, {hz:F0} Hz, app volume {before} -> {native.AppVolume(source.Pid)}");
        stream.Stop();
        Assert.True(Db(rms) > Db(ToneAmplitude / Math.Sqrt(2)) - 1.5, "the tone did not reach the system capture");
        Assert.Equal(before, native.AppVolume(source.Pid) ?? -1, 3);
    }

    [Fact]
    public async Task An_input_device_is_listed_and_delivers_audio_at_the_engine_rate()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("WASAPI is the Windows backend");
        await using var audio = new WindowsAudioEngine();
        Assert.True(audio.Monitoring.Supported, audio.Monitoring.Reason);
        var input = audio.Devices(DeviceKind.Input).FirstOrDefault(d => d.IsDefault) ?? audio.Devices(DeviceKind.Input).FirstOrDefault();
        if (input is null) Assert.Skip("this machine has no input device");
        var permissions = new WindowsPermissions();
        _out.WriteLine($"input: {input.Name} [{input.Id}]; microphone privacy: {(permissions.MicrophoneAccess.Supported ? "on" : permissions.MicrophoneAccess.Reason)}");
        Assert.Equal(PermissionState.Granted, await permissions.CheckAsync(PermissionKind.Microphone));

        var provider = Provider(audio, new WindowsCaptureNative());
        var target = Assert.Single(await provider.ListTargetsAsync(), t => t.Kind == CaptureKind.InputDevice && t.Id == input.Id);
        audio.Open(new AudioEngineConfig(null, input.Id, 4));
        audio.SetMasterGain(0f);
        using var stream = provider.Open(target, new CaptureOptions());
        Assert.IsType<EngineInputCaptureStream>(stream);
        stream.Start();
        audio.Start();
        var wall = Stopwatch.StartNew();
        long frames = 0;
        var buffer = new float[4096];
        while (wall.Elapsed < TimeSpan.FromSeconds(3))
        {
            frames += stream.Read(buffer) / 2;
            await Task.Delay(10);
        }
        stream.Stop();
        audio.Stop();
        double rate = frames / wall.Elapsed.TotalSeconds;
        _out.WriteLine($"{frames} frames in {wall.Elapsed.TotalSeconds:F2} s = {rate:F0} frames/s");
        Assert.InRange(rate, Rate * 0.9, Rate * 1.1);
    }

    // ------------------------------------------------------------------------------------------- helpers

    private static (double Rms, double Hz) Measure(ICaptureStream stream, TimeSpan length)
    {
        var settle = TimeSpan.FromMilliseconds(500);
        var wall = Stopwatch.StartNew();
        var kept = new List<float>(Rate * 8);
        var buffer = new float[8192];
        while (wall.Elapsed < settle + length)
        {
            int got = stream.Read(buffer);
            if (wall.Elapsed >= settle) for (int i = 0; i < got; i += 2) kept.Add(buffer[i]);
            Thread.Sleep(10);
        }
        if (kept.Count == 0) return (0, 0);
        double sum = 0;
        int crossings = 0;
        for (int i = 0; i < kept.Count; i++)
        {
            sum += (double)kept[i] * kept[i];
            if (i > 0 && kept[i - 1] < 0 && kept[i] >= 0) crossings++;
        }
        return (Math.Sqrt(sum / kept.Count), crossings / (kept.Count / (double)Rate));
    }

    private static double Db(double linear) => 20 * Math.Log10(Math.Max(linear, 1e-12));

    private static async Task WaitFor(Func<bool> done, TimeSpan timeout)
    {
        var wall = Stopwatch.StartNew();
        while (!done() && wall.Elapsed < timeout) await Task.Delay(50);
        Assert.True(done(), "timed out");
    }

    /// <summary>A quiet looping tone in a PowerShell started through WMI (outside this process's tree), killed by pid.</summary>
    private sealed class ToneSource : IDisposable
    {
        public uint Pid { get; }

        private ToneSource(uint pid) => Pid = pid;

        public static async Task<ToneSource> StartAsync(string dir, WindowsCaptureNative native, ITestOutputHelper output)
        {
            string wav = Path.Combine(dir, "tone.wav");
            WriteTone(wav, seconds: 5);
            string play = $"(New-Object Media.SoundPlayer '{wav}').PlayLooping(); Start-Sleep -Seconds 120";
            string command = $"powershell.exe -NoProfile -NonInteractive -Command \"{play}\"";
            string create = "$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = '"
                            + command.Replace("'", "''") + "' }; Write-Output $r.ProcessId";
            var psi = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", create])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var launcher = Process.Start(psi)!;
            string text = (await launcher.StandardOutput.ReadToEndAsync()).Trim();
            await launcher.WaitForExitAsync();
            Assert.True(uint.TryParse(text.Split('\n')[^1].Trim(), out uint pid) && pid != 0, $"WMI did not start the tone: {text}");
            var source = new ToneSource(pid);
            output.WriteLine($"tone source pid {pid}");
            // Wait for its audio session to appear and run.
            var wall = Stopwatch.StartNew();
            while (wall.Elapsed < TimeSpan.FromSeconds(15) && !native.ListSessions().Any(s => s.Pid == pid && s.Active)) await Task.Delay(100);
            if (!native.ListSessions().Any(s => s.Pid == pid && s.Active))
            {
                source.Dispose();
                Assert.Fail("the tone source never started playing");
            }
            return source;
        }

        public void Kill()
        {
            try
            {
                using var p = Process.GetProcessById((int)Pid);
                p.Kill();
                p.WaitForExit(5000);
            }
            catch (ArgumentException) { } // already gone
            catch (InvalidOperationException) { }
        }

        public void Dispose() => Kill();

        private static void WriteTone(string path, int seconds)
        {
            int frames = seconds * Rate;
            using var w = new BinaryWriter(File.Create(path));
            w.Write("RIFF"u8);
            w.Write(36 + frames * 4);
            w.Write("WAVEfmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)2);
            w.Write(Rate);
            w.Write(Rate * 4);
            w.Write((short)4);
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(frames * 4);
            for (int i = 0; i < frames; i++)
            {
                short v = (short)Math.Round(ToneAmplitude * 32767 * Math.Sin(2 * Math.PI * ToneHz * i / Rate));
                w.Write(v);
                w.Write(v);
            }
        }
    }
}
