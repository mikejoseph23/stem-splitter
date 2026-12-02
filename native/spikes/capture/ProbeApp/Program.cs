// M15 capture probe. Launched inside "Stem Splitter Probe.app" with `open` (so macOS attributes the permission prompts to
// the bundle, bundle id net.iadev.stem-splitter), except for the file-only modes, which run anywhere.
//
//   open -n -W --stdout out.txt --stderr err.txt "Stem Splitter Probe.app" --args <mode> [options]
//
// Modes:
//   list                                   Core Audio process objects (pid, bundle id, running output)
//   tap  [--pid N|self]... [--bundle ID]... [--system] [--exclude-self]
//        [--mute unmuted|muted|whentapped] [--seconds S] [--until FILE] [--out X.wav] [--json X.json]
//        [--no-read] [--restore] [--mono] [--no-subdevice] [--own tone|beeps|clicks] [--own-freq F] [--own-db D]
//        [--freq F]... [--kill-after S] [--wait-for-pid-audio S]
//                                          create a tap and a private aggregate device, read it into a WAV
//   input [--device NAME] [--seconds S] [--out X.wav] [--json X.json]
//                                          capture an input device through libstemaudio (microphone prompt)
//   tcc                                    print the private TCC preflight for audio capture and microphone
//   gen-tone --out X.wav [--freq F] [--db D] [--seconds S] [--rate R] [--channels C]     (file only)
//   analyze X.wav [--freq F]...                                                           (file only)

using System.Diagnostics;
using System.Text.Json;
using StemCaptureProbe;

var opts = Options.Parse(args);
var json = new JsonSerializerOptions { WriteIndented = true };
void Log(string s) { Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {s}"); Console.Out.Flush(); }

try
{
    switch (opts.Mode)
    {
        case "gen-tone":
            WavReader.WriteTone(opts.Get("out")!, opts.Num("freq", 440), opts.Num("db", -20), opts.Num("seconds", 10),
                (int)opts.Num("rate", 44100), (int)opts.Num("channels", 2), opts.Num("lead", 0));
            Log($"wrote {opts.Get("out")}");
            return 0;
        case "analyze":
        {
            var (s, rate, ch) = WavReader.Read(opts.Positional[0]);
            var r = Analysis.Analyze(s, rate, ch, opts.All("freq").Select(double.Parse).ToArray());
            Console.WriteLine(JsonSerializer.Serialize(r, json));
            return 0;
        }
        case "list":
            Scp.CheckAbi();
            ListProcesses(Log);
            return 0;
        case "tcc":
            Scp.CheckAbi();
            Log($"TCCAccessPreflight kTCCServiceAudioCapture = {Scp.scp_tcc_preflight("kTCCServiceAudioCapture")}");
            Log($"TCCAccessPreflight kTCCServiceMicrophone = {Scp.scp_tcc_preflight("kTCCServiceMicrophone")}");
            return 0;
        case "tap":
            Scp.CheckAbi();
            return Tap.Run(opts, Log, json);
        case "input":
            Scp.CheckAbi();
            return Input.Run(opts, Log, json);
        default:
            Console.Error.WriteLine("usage: see the header of Program.cs");
            return 2;
    }
}
catch (Exception ex)
{
    Log($"ERROR {ex}");
    return 1;
}

static unsafe void ListProcesses(Action<string> log)
{
    var buf = new ScpProc[512];
    int n;
    fixed (ScpProc* p = buf) n = Scp.scp_list_processes(p, buf.Length);
    log($"{n} process objects");
    for (int i = 0; i < Math.Min(n, buf.Length); i++)
    {
        string name = "";
        try { name = Process.GetProcessById(buf[i].Pid).ProcessName; } catch { }
        log($"  obj {buf[i].ObjectId,5} pid {buf[i].Pid,6} out {buf[i].RunningOutput} in {buf[i].RunningInput} run {buf[i].Running}  {buf[i].Bundle,-50} {name}");
    }
}

internal sealed class Options
{
    public string Mode = "";
    public List<string> Positional = [];
    private readonly List<(string Key, string Value)> _kv = [];

    public static Options Parse(string[] args)
    {
        var o = new Options();
        int i = 0;
        if (args.Length > 0) o.Mode = args[i++];
        string[] flags = ["system", "exclude-self", "no-read", "restore", "mono", "no-subdevice", "private"];
        for (; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                var k = args[i][2..];
                if (flags.Contains(k)) o._kv.Add((k, "1"));
                else o._kv.Add((k, args[++i]));
            }
            else o.Positional.Add(args[i]);
        }
        return o;
    }

    public string? Get(string k) => _kv.LastOrDefault(x => x.Key == k).Value;
    public bool Has(string k) => _kv.Any(x => x.Key == k);
    public IEnumerable<string> All(string k) => _kv.Where(x => x.Key == k).Select(x => x.Value);
    public double Num(string k, double d) => Get(k) is { } v ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
}

internal static unsafe class Tap
{
    public static int Run(Options o, Action<string> log, JsonSerializerOptions json)
    {
        var summary = new Dictionary<string, object?>
        {
            ["args"] = Environment.GetCommandLineArgs().Skip(1).ToArray(),
            ["selfPid"] = Environment.ProcessId,
            ["tccAudioCaptureBefore"] = Scp.scp_tcc_preflight("kTCCServiceAudioCapture"),
        };
        byte* uid = stackalloc byte[256]; byte* name = stackalloc byte[256];
        Scp.scp_default_output(uid, 256, name, 256, out double devRate);
        summary["defaultOutput"] = $"{System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)name)} ({devRate} Hz)";
        log($"self pid {Environment.ProcessId}; default output {summary["defaultOutput"]}; TCC preflight {summary["tccAudioCaptureBefore"]}");

        // own playback first, so this process has a Core Audio process object before a tap names it
        string? own = o.Get("own");
        if (own != null)
        {
            int mode = own switch { "tone" => 0, "clicks" => 1, "beeps" => 2, _ => throw new ArgumentException("--own tone|beeps|clicks") };
            byte* err0 = stackalloc byte[512];
            float amp = (float)Math.Pow(10, o.Num("own-db", -20) / 20);
            if (Scp.scp_out_start(mode, o.Num("own-freq", 660), amp, o.Num("click-period", 0.25), err0, 512) != 0)
                throw new InvalidOperationException(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)err0));
            Thread.Sleep(600);
        }

        var pids = new List<int>();
        foreach (var p in o.All("pid")) pids.Add(p == "self" ? Environment.ProcessId : int.Parse(p));
        bool global = o.Has("system");
        if (global && o.Has("exclude-self")) pids.Add(Environment.ProcessId);
        var bundles = string.Join("\n", o.All("bundle"));
        int mute = o.Get("mute") switch { null or "unmuted" => 0, "muted" => 1, "whentapped" => 2, var m => throw new ArgumentException(m) };

        // a pid only gets a Core Audio process object once it plays; wait for it if asked
        double waitPid = o.Num("wait-for-pid-audio", 0);
        var sw0 = Stopwatch.StartNew();
        while (waitPid > 0 && pids.Any(p => Scp.scp_pid_to_process(p) == 0) && sw0.Elapsed.TotalSeconds < waitPid) Thread.Sleep(50);

        var pidArr = pids.ToArray();
        byte* err = stackalloc byte[512];
        IntPtr tap;
        var tCreate = Stopwatch.StartNew();
        fixed (int* pp = pidArr)
            tap = Scp.scp_tap_create(global ? 1 : 0, pp, pidArr.Length, bundles.Length > 0 ? bundles : null, mute, o.Has("mono") ? 1 : 0,
                o.Has("restore") ? 1 : 0, o.Has("private") ? 1 : 0, o.Has("no-subdevice") ? 0 : 1, (int)(o.Num("ring-seconds", 4) * 48000), err, 512);
        summary["createMs"] = tCreate.Elapsed.TotalMilliseconds;
        foreach (var e in Scp.DrainEvents()) log("  " + e);
        if (tap == IntPtr.Zero)
        {
            var msg = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)err);
            log($"tap create failed: {msg}");
            summary["error"] = msg;
            WriteJson(o, summary, json);
            Scp.scp_out_stop();
            return 1;
        }
        Scp.scp_tap_format(tap, out double rate, out int channels, out int bits, out uint flags);
        summary["tapFormat"] = new { rate, channels, bits, flags = $"0x{flags:x}" };
        log($"tap format {rate} Hz, {channels} ch, {bits} bits, flags 0x{flags:x}");

        double seconds = o.Num("seconds", 10);
        string? until = o.Get("until");
        double killAfter = o.Num("kill-after", -1);
        string? killFile = o.Get("kill-file");
        bool read = !o.Has("no-read");
        string? outPath = o.Get("out");
        WavWriter? wav = null;
        var timings = new List<ScpTiming>();
        var reads = new List<(long Frame, int Count, ulong Ns)>();
        var clicks = new List<ScpClick>();
        var perSecond = new List<object>();

        if (read)
        {
            var tStart = Stopwatch.StartNew();
            if (Scp.scp_tap_start(tap, err, 512) != 0)
                throw new InvalidOperationException(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)err));
            summary["startMs"] = tStart.Elapsed.TotalMilliseconds;
            if (outPath != null) wav = new WavWriter(outPath, (int)rate, channels);
        }
        foreach (var e in Scp.DrainEvents()) log("  " + e);

        var buf = new float[48000 * channels];
        var tbuf = new ScpTiming[1024];
        var cbuf = new ScpClick[256];
        long frame = 0;
        var sw = Stopwatch.StartNew();
        double nextStat = 1;
        var events = new List<string>();
        double stopAfterSignal = o.Num("stop-after-signal", -1);
        long signalFrames = 0;
        double firstSignalS = -1;
        string? follow = o.Get("follow-name");
        int[] followed = pidArr.OrderBy(p => p).ToArray();
        double nextFollow = 0;
        while (true)
        {
            double t = sw.Elapsed.TotalSeconds;
            if (t >= seconds) break;
            if (stopAfterSignal > 0 && signalFrames >= stopAfterSignal * rate) { log($"{stopAfterSignal} s of non-zero audio seen; stopping at {t:F2} s"); break; }
            if (until != null && File.Exists(until)) { log($"stop file seen at {t:F2} s"); break; }
            if ((killAfter >= 0 && t >= killAfter) || (killFile != null && File.Exists(killFile)))
            {
                log($"killing self (SIGKILL) at {t:F2} s with the tap {(read ? "running" : "created")}");
                wav?.Patch();
                Process.GetCurrentProcess().Kill();
            }
            if (read)
            {
                int n;
                fixed (float* bp = buf) n = Scp.scp_tap_read(tap, bp, buf.Length / channels);
                if (n > 0)
                {
                    ulong ns = Scp.scp_now_ns();
                    reads.Add((frame, n, ns));
                    bool any = false;
                    for (int i = 0; i < n * channels && !any; i++) any = buf[i] != 0f;
                    if (any) { signalFrames += n; if (firstSignalS < 0) { firstSignalS = t; log($"first non-zero audio at {t:F2} s"); } }
                    wav?.Write(buf.AsSpan(0, n * channels));
                    frame += n;
                }
                int nt;
                fixed (ScpTiming* tp = tbuf) nt = Scp.scp_tap_read_timing(tap, tp, tbuf.Length);
                for (int i = 0; i < nt; i++) timings.Add(tbuf[i]);
            }
            int nc;
            fixed (ScpClick* cp = cbuf) nc = Scp.scp_out_read_clicks(cp, cbuf.Length);
            for (int i = 0; i < nc; i++) clicks.Add(cbuf[i]);
            foreach (var e in Scp.DrainEvents()) { log("  " + e); events.Add(e); }
            if (follow != null && t >= nextFollow)
            {
                // re-resolve processes by executable name; when the set of pids with an audio object changes, retarget
                nextFollow = t + 0.25;
                var now = Process.GetProcessesByName(follow).Select(p => p.Id).Where(p => Scp.scp_pid_to_process(p) != 0).OrderBy(p => p).ToArray();
                if (now.Length > 0 && !now.SequenceEqual(followed))
                {
                    fixed (int* fp = now) Scp.scp_tap_set_pids(tap, fp, now.Length);
                    log($"retargeted to pids {string.Join(",", now)} at {t:F2} s");
                    followed = now;
                }
            }
            if (t >= nextStat)
            {
                nextStat += 1;
                Scp.scp_tap_stats(tap, out var st);
                perSecond.Add(new { t = Math.Round(t, 1), st.Callbacks, st.ZeroCallbacks, peakDbfs = Analysis.Db(st.Peak), st.CbLast, st.OverrunFrames });
                log($"t={t,5:F1}s callbacks {st.Callbacks} zero {st.ZeroCallbacks} frames {st.FramesTotal} cb {st.CbMin}..{st.CbMax} last {st.CbLast} " +
                    $"peak {Analysis.Db(st.Peak)} dBFS overrun {st.OverrunFrames} ev fmt {st.EvFormat} alive {st.EvAlive} defout {st.EvDefaultOut} " +
                    $"procs {st.EvProcList} rate {st.EvRate} streams {st.EvStreams} desc {st.EvTapDesc}");
                wav?.Patch();
            }
            Thread.Sleep(1);
        }

        Scp.scp_tap_stats(tap, out var fin);
        var tStop = Stopwatch.StartNew();
        Scp.scp_tap_destroy(tap);
        summary["destroyMs"] = tStop.Elapsed.TotalMilliseconds;
        Scp.scp_out_stop();
        foreach (var e in Scp.DrainEvents()) { log("  " + e); events.Add(e); }
        wav?.Dispose();

        summary["framesRead"] = frame;
        summary["firstNonZeroAudioS"] = firstSignalS;
        summary["stats"] = new
        {
            fin.Callbacks, fin.ZeroCallbacks, fin.FramesTotal, fin.OverrunFrames, fin.CbMin, fin.CbMax,
            fin.EvFormat, fin.EvAlive, fin.EvDefaultOut, fin.EvProcList, fin.EvRate, fin.EvStreams, fin.EvOverload, fin.EvTapDesc,
        };
        summary["perSecond"] = perSecond;
        summary["events"] = events;
        summary["tccAudioCaptureAfter"] = Scp.scp_tcc_preflight("kTCCServiceAudioCapture");
        if (timings.Count > 0)
        {
            summary["callbackFrames"] = timings.GroupBy(x => x.Frames).OrderByDescending(g => g.Count()).Take(5)
                .Select(g => new { frames = g.Key, count = g.Count() }).ToArray();
            var gaps = new List<double>();
            for (int i = 1; i < timings.Count; i++) gaps.Add((timings[i].NowHostNs - timings[i - 1].NowHostNs) / 1e6);
            if (gaps.Count > 0) summary["callbackIntervalMs"] = Pct(gaps);
            var inToNow = timings.Where(x => x.InputHostNs > 0).Select(x => ((double)x.NowHostNs - x.InputHostNs) / 1e6).ToList();
            if (inToNow.Count > 0) summary["inputTimestampToCallbackMs"] = Pct(inToNow);
            var readDelay = new List<double>();
            int ti = 0;
            foreach (var rd in reads)
            {
                // the callback that delivered the last frame of this read
                long last = rd.Frame + rd.Count - 1;
                while (ti + 1 < timings.Count && (long)timings[ti + 1].FirstFrame <= last) ti++;
                if (ti < timings.Count && (long)timings[ti].FirstFrame <= last) readDelay.Add(((double)rd.Ns - timings[ti].NowHostNs) / 1e6);
            }
            if (readDelay.Count > 0) summary["callbackToDotnetReadMs"] = Pct(readDelay);
        }
        if (own == "clicks" && outPath != null) summary["latency"] = Latency(outPath, rate, channels, timings, reads, clicks);
        if (outPath != null && File.Exists(outPath))
        {
            var (s, r, c) = WavReader.Read(outPath);
            var freqs = o.All("freq").Select(double.Parse).ToList();
            if (own is "tone" or "beeps") freqs.Add(o.Num("own-freq", 660));
            summary["analysis"] = Analysis.Analyze(s, r, c, freqs.Distinct().ToArray());
        }
        WriteJson(o, summary, json);
        log("done");
        return 0;
    }

    private static object Latency(string wavPath, double rate, int channels, List<ScpTiming> timings, List<(long Frame, int Count, ulong Ns)> reads, List<ScpClick> clicks)
    {
        var (s, _, ch) = WavReader.Read(wavPath);
        int frames = s.Length / ch;
        // onsets: first frame above 0.02 after at least 50 ms of quiet
        var onsets = new List<long>();
        long quiet = 0;
        for (long i = 0; i < frames; i++)
        {
            float v = Math.Abs(s[i * ch]);
            if (v > 0.02f) { if (quiet > rate * 0.05) onsets.Add(i); quiet = 0; }
            else quiet++;
        }
        var srcToCb = new List<double>(); var srcToRead = new List<double>(); var cbToRead = new List<double>(); var presToInput = new List<double>();
        int ti = 0, ri = 0;
        foreach (var f in onsets)
        {
            while (ti + 1 < timings.Count && (long)timings[ti + 1].FirstFrame <= f) ti++;
            while (ri + 1 < reads.Count && reads[ri].Frame + reads[ri].Count <= f) ri++;
            if (ti >= timings.Count || ri >= reads.Count) break;
            var tm = timings[ti];
            double cbNs = tm.NowHostNs;
            double inputNs = tm.InputHostNs + (f - (long)tm.FirstFrame) / rate * 1e9;
            double readNs = reads[ri].Ns;
            // the click written most recently before the tap's callback ran
            var c = clicks.LastOrDefault(k => k.RenderNowNs <= cbNs);
            if (c.RenderNowNs == 0) continue;
            double writeNs = c.RenderNowNs;
            double presNs = c.RenderTsNs + c.Offset / rate * 1e9;
            srcToCb.Add((cbNs - writeNs) / 1e6);
            srcToRead.Add((readNs - writeNs) / 1e6);
            cbToRead.Add((readNs - cbNs) / 1e6);
            presToInput.Add((inputNs - presNs) / 1e6);
        }
        return new
        {
            clicksPlayed = clicks.Count,
            onsetsDetected = onsets.Count,
            sourceRenderToTapCallbackMs = Pct(srcToCb),
            sourceRenderToDotnetReadMs = Pct(srcToRead),
            tapCallbackToDotnetReadMs = Pct(cbToRead),
            sourceTimestampToTapInputTimestampMs = Pct(presToInput),
        };
    }

    internal static object? Pct(List<double> v)
    {
        if (v.Count == 0) return null;
        var a = v.OrderBy(x => x).ToArray();
        double P(double q) => Math.Round(a[(int)Math.Min(a.Length - 1, Math.Floor(q * a.Length))], 3);
        return new { n = a.Length, min = Math.Round(a[0], 3), p50 = P(0.5), p95 = P(0.95), p99 = P(0.99), max = Math.Round(a[^1], 3), mean = Math.Round(a.Average(), 3) };
    }

    internal static void WriteJson(Options o, object summary, JsonSerializerOptions json)
    {
        var path = o.Get("json");
        var text = JsonSerializer.Serialize(summary, json);
        if (path != null) File.WriteAllText(path, text);
        else Console.WriteLine(text);
    }
}

internal static unsafe class Input
{
    public static int Run(Options o, Action<string> log, JsonSerializerOptions json)
    {
        var summary = new Dictionary<string, object?> { ["tccMicrophoneBefore"] = Scp.scp_tcc_preflight("kTCCServiceMicrophone") };
        log($"libstemaudio ABI {Sa.sa_abi_version()}; TCC microphone preflight {summary["tccMicrophoneBefore"]}");
        IntPtr e = Sa.sa_create();
        if (Sa.sa_configure(e, 1, 88200) != 0) throw new InvalidOperationException(Sa.LastError(e));
        int rec = Sa.sa_device_rec_size();
        var recs = new byte[rec * 64];
        int n;
        fixed (byte* rp = recs) n = Sa.sa_devices(e, Sa.KindInput, rp, 64);
        string? want = o.Get("device"), chosenId = null, chosenName = null;
        var devices = new List<string>();
        for (int i = 0; i < Math.Min(n, 64); i++)
        {
            string id = System.Text.Encoding.UTF8.GetString(recs, i * rec, 256).TrimEnd('\0');
            string nm = System.Text.Encoding.UTF8.GetString(recs, i * rec + 256, 256).TrimEnd('\0');
            int def = BitConverter.ToInt32(recs, i * rec + 512);
            devices.Add($"{nm} [{id}]{(def != 0 ? " (default)" : "")}");
            if ((want != null && nm.Contains(want, StringComparison.OrdinalIgnoreCase)) || (want == null && def != 0)) { chosenId = id; chosenName = nm; }
        }
        summary["inputDevices"] = devices;
        foreach (var d in devices) log("  input: " + d);
        if (chosenId == null) throw new InvalidOperationException("no matching input device");
        summary["device"] = chosenName;
        log($"opening input {chosenName}");
        var sw = Stopwatch.StartNew();
        if (Sa.sa_open(e, null, chosenId) != 0) throw new InvalidOperationException(Sa.LastError(e));
        Sa.sa_enable_tap(e, Sa.TapInput, 1);
        if (Sa.sa_start(e) != 0) throw new InvalidOperationException(Sa.LastError(e));
        summary["openStartMs"] = sw.Elapsed.TotalMilliseconds;
        string outPath = o.Get("out") ?? "input.wav";
        using (var wav = new WavWriter(outPath, 44100, 2))
        {
            var buf = new float[44100 * 2];
            double seconds = o.Num("seconds", 5);
            sw.Restart();
            double next = 1;
            float peak = 0;
            double stopAfterSignal = o.Num("stop-after-signal", -1);
            long signalFrames = 0;
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                if (stopAfterSignal > 0 && signalFrames >= stopAfterSignal * 44100) { log($"{stopAfterSignal} s of non-zero input seen; stopping"); break; }
                int got;
                fixed (float* bp = buf) got = Sa.sa_read_input(e, bp, 44100);
                bool any = false;
                for (int i = 0; i < got * 2; i++) { peak = Math.Max(peak, Math.Abs(buf[i])); any |= buf[i] != 0f; }
                if (any) { if (signalFrames == 0) { log($"first non-zero input at {sw.Elapsed.TotalSeconds:F2} s"); summary["firstNonZeroInputS"] = sw.Elapsed.TotalSeconds; } signalFrames += got; }
                wav.Write(buf.AsSpan(0, got * 2));
                if (sw.Elapsed.TotalSeconds >= next) { next += 1; log($"t={sw.Elapsed.TotalSeconds:F1}s frames {wav.Frames} peak {Analysis.Db(peak)} dBFS"); peak = 0; }
                Thread.Sleep(5);
            }
        }
        Sa.sa_stop(e); Sa.sa_close(e); Sa.sa_destroy(e);
        var (s, r, c) = WavReader.Read(outPath);
        summary["analysis"] = Analysis.Analyze(s, r, c, []);
        summary["tccMicrophoneAfter"] = Scp.scp_tcc_preflight("kTCCServiceMicrophone");
        Tap.WriteJson(o, summary, json);
        log("done");
        return 0;
    }
}
