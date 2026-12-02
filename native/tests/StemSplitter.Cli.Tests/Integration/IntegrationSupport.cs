using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Cli;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Hardware;
using StemSplitter.Engine.Native.Tests;
using StemSplitter.Hosting;

namespace StemSplitter.Cli.Tests.Integration;

// M12 integration tests: the real engine, the real ffmpeg and the real audio engine, driven through the command line.
// Everything here uses temp library roots; the real library and the running player on port 8377 are never touched.

/// <summary>Where things are, found by walking up from the test binaries.</summary>
internal static class Where
{
    public static string Native { get; } = FindNative();
    public static string Repo { get; } = Path.GetDirectoryName(Native)!;
    public static string TestTracks { get; } = Path.Combine(Repo, "test-tracks");
    public static string DotnetSh { get; } = Path.Combine(Native, "dotnet.sh");
    public static string Python { get; } = Path.Combine(Repo, ".venv", "bin", "python");
    public static string StemPlayer { get; } = Path.Combine(Repo, ".venv", "bin", "stem-player");

    /// <summary>Gitignored: where this milestone appends what it measures, next to the gate's logs.</summary>
    public static string Measurements { get; } = Path.Combine(Native, "artifacts", "gate", "m12-measurements.txt");

    /// <summary>The CLI the solution just built, in the same configuration as this test assembly.</summary>
    public static string CliDll
    {
        get
        {
            string configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
            return Path.Combine(Native, "artifacts", "bin", "StemSplitter.Cli", configuration, "stem-splitter.dll");
        }
    }

    public static string TestTrack(int number)
    {
        string path = Path.Combine(TestTracks, number + ".m4a");
        Assert.True(File.Exists(path), $"{path} is missing; the slow lane needs the three files in test-tracks/");
        return path;
    }

    private static string FindNative()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("native/StemSplitter.slnx was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>What a spawned process did.</summary>
internal sealed record ProcessOutcome(int Exit, string Out, string Err, double Seconds);

/// <summary>Runs the built <c>stem-splitter</c> as its own process, with the library and data roots in a temp folder.</summary>
internal static class CliProcess
{
    /// <summary>Variables a developer's shell may have set that would change what the engine does.</summary>
    private static readonly string[] Scrubbed = { "STEM_ENGINE", "STEM_MODEL_MANIFEST", "STEM_TIER", "STEM_PYTHON", "PYTORCH_ENABLE_MPS_FALLBACK" };

    internal static ProcessStartInfo Start(string libraryRoot, string dataRoot, IReadOnlyDictionary<string, string>? extraEnvironment, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Where.DotnetSh)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(libraryRoot)!,
        };
        psi.ArgumentList.Add(Where.CliDll);
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        foreach (string name in Scrubbed) psi.Environment.Remove(name);
        psi.Environment["STEM_CACHE_DIR"] = libraryRoot;
        psi.Environment["STEM_DATA_DIR"] = dataRoot;
        if (extraEnvironment is not null) foreach (var (name, value) in extraEnvironment) psi.Environment[name] = value;
        return psi;
    }

    public static Task<ProcessOutcome> RunAsync(string libraryRoot, string dataRoot, TimeSpan timeout, params string[] args) =>
        RunAsync(libraryRoot, dataRoot, null, timeout, args);

    /// <param name="extraEnvironment">Variables to set on top of the roots (<c>STEM_TIER</c> to fix the tier, for one).</param>
    public static async Task<ProcessOutcome> RunAsync(string libraryRoot, string dataRoot, IReadOnlyDictionary<string, string>? extraEnvironment, TimeSpan timeout, params string[] args)
    {
        var psi = Start(libraryRoot, dataRoot, extraEnvironment, args);

        var watch = Stopwatch.StartNew();
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"stem-splitter {string.Join(' ', args)} did not finish in {timeout.TotalSeconds:0} s.\n{await stdout}\n{await stderr}");
        }
        return new ProcessOutcome(process.ExitCode, await stdout, await stderr, watch.Elapsed.TotalSeconds);
    }
}

/// <summary>The headless host, <c>stem-splitter host</c>, as its own process: started, waited for, stopped with Ctrl-C.</summary>
internal sealed class HostProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stderr;
    private readonly List<string> _lines = new();

    private HostProcess(Process process)
    {
        _process = process;
        _stderr = process.StandardError.ReadToEndAsync();
    }

    public static async Task<HostProcess> StartAsync(string libraryRoot, string dataRoot, IReadOnlyDictionary<string, string>? extraEnvironment, TimeSpan timeout)
    {
        var host = new HostProcess(Process.Start(CliProcess.Start(libraryRoot, dataRoot, extraEnvironment, new[] { "host" }))!);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var read = host._process.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, (timeout - watch.Elapsed).TotalMilliseconds)))) != read || await read is not { } line)
            {
                host._process.Kill(entireProcessTree: true);
                Assert.Fail($"stem-splitter host did not report it was running within {timeout.TotalSeconds:0} s.\n{string.Join("\n", host._lines)}\n{await host._stderr}");
            }
            else
            {
                host._lines.Add(line);
                if (line.Contains("host is running")) break;
            }
        }
        host.StartSeconds = watch.Elapsed.TotalSeconds;
        _ = Task.Run(async () => { while (await host._process.StandardOutput.ReadLineAsync() is { } rest) lock (host._lines) host._lines.Add(rest); });
        return host;
    }

    public double StartSeconds { get; private set; }

    public IReadOnlyList<string> Output { get { lock (_lines) return _lines.ToList(); } }

    /// <summary>Ctrl-C, as a person stops it; waits for the clean shutdown.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_process.HasExited) { _process.Dispose(); return; }
        using (var kill = Process.Start("kill", $"-INT {_process.Id}")) await kill!.WaitForExitAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await _process.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { _process.Kill(entireProcessTree: true); }
        _process.Dispose();
    }
}

/// <summary>The command line, run in this process against a host that is already running (reached through its control socket).</summary>
internal sealed class InProcessCli
{
    private readonly HostOptions _host;
    private readonly string _cwd;

    public InProcessCli(HostOptions host, string cwd)
    {
        _host = host;
        _cwd = cwd;
    }

    public async Task<(int Exit, string Out, string Err)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = await new CliApp(new CliOptions(_host, output, error, _cwd)).RunAsync(args);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>Runs a verb with <c>--json</c> that must succeed, and returns its result.</summary>
    public async Task<JsonElement> Json(params string[] args)
    {
        var (exit, output, error) = await Run(args.Append("--json").ToArray());
        Assert.True(exit == 0, $"stem-splitter {string.Join(' ', args)} exited {exit}: {error.Trim()} {output.Trim()}");
        return JsonDocument.Parse(output).RootElement.Clone();
    }
}

/// <summary>
/// Plays the part of a sound card: moves the fake engine's clock forward at the pace of the real one, so a host with
/// <see cref="HostOptions.FakeAudioDevice"/> plays in real time with no speaker.
/// </summary>
internal sealed class RealTimeDevice : IDisposable
{
    private readonly ManualClock _clock;
    private readonly Thread _thread;
    private volatile bool _stop;

    public RealTimeDevice(ManualClock clock)
    {
        _clock = clock;
        _thread = new Thread(Run) { Name = "fake-sound-card", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        var watch = Stopwatch.StartNew();
        var last = TimeSpan.Zero;
        while (!_stop)
        {
            Thread.Sleep(1);
            var now = watch.Elapsed;
            _clock.Advance(now - last);
            last = now;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join();
    }
}

/// <summary>Writes what this milestone measures to the test output and to <c>native/artifacts/gate/m12-measurements.txt</c>.</summary>
internal static class Measurements
{
    private static readonly object Gate = new();

    public static void Record(ITestOutputHelper output, string line)
    {
        string stamped = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  load {LoadAverage()}  {line}";
        Console.WriteLine(stamped);
        output.WriteLine(stamped);
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Where.Measurements)!);
            File.AppendAllText(Where.Measurements, stamped + Environment.NewLine);
        }
    }

    /// <summary>The one, five and fifteen minute load averages, as <c>sysctl vm.loadavg</c> says them.</summary>
    public static string LoadAverage()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("sysctl", "-n vm.loadavg") { RedirectStandardOutput = true })!;
            string text = process.StandardOutput.ReadToEnd().Trim('{', '}', ' ', '\n');
            process.WaitForExit();
            return text.Replace("  ", " ");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return "n/a"; }
    }

    public static string Seconds(double seconds) => seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";
}

/// <summary>
/// One temp data root with the native model installed (<see cref="NativeModelFixture"/>, the M6 export), shared by every
/// slow and hardware class here: the model is installed and compiled once. Libraries are per test.
/// </summary>
public sealed class IntegrationEnvironment : IAsyncLifetime
{
    private readonly NativeModelFixture _model = new();
    private readonly string _temp = Directory.CreateTempSubdirectory("m12").FullName;
    private int _libraries;

    /// <summary>A data root (settings, models, compiled model cache, control socket) with the native model in it.</summary>
    public string DataRoot => _model.DataRoot;

    public async ValueTask InitializeAsync() => await _model.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        await _model.DisposeAsync();
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>A new, empty library root. Short path: the control socket lives next to the data root, not here, but output folders go here.</summary>
    public string NewFolder(string name)
    {
        string path = Path.Combine(_temp, $"{name}{Interlocked.Increment(ref _libraries)}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Options for a host in this process on the real engine, ffmpeg and library, in a new library root.</summary>
    public HostOptions Host(string library, bool fakeAudioDevice) => new()
    {
        LibraryRoot = library,
        DataRoot = DataRoot,
        FakeAudioDevice = fakeAudioDevice,
    };

    /// <summary>
    /// The audio device sits behind <see cref="HostOptions.FakeAudioDevice"/>, so a test can tell which engine it ran on
    /// (the doctor check names it): this is what each measurement is stamped with.
    /// </summary>
    internal static async Task<string> EngineOf(InProcessCli cli) =>
        (await cli.Json("doctor")).GetProperty("engine").GetString() ?? "?";

    /// <summary>The tier the hosts here use: GPU, as measured on this machine in M5, so a busy build machine cannot turn the player into split-first.</summary>
    public static AppHostOptions AppOptions { get; } = new() { TierPolicy = TierPolicyHolder.Gpu, ShutdownTimeout = TimeSpan.FromSeconds(60) };
}

/// <summary>Every slow and hardware class here shares one collection, so one of them runs at a time and they share the installed model.</summary>
[CollectionDefinition("m12-native", DisableParallelization = true)]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationEnvironment>;

/// <summary>A host running in this process with its control socket open, and the command line pointed at it.</summary>
internal sealed class RunningHost : IAsyncDisposable
{
    private readonly RealTimeDevice? _device;

    private RunningHost(AppHost app, InProcessCli cli, string library, RealTimeDevice? device)
    {
        App = app;
        Cli = cli;
        Library = library;
        _device = device;
    }

    public AppHost App { get; }
    public InProcessCli Cli { get; }
    public string Library { get; }
    public StemPlayer Player => App.Host.Get<StemPlayer>();

    /// <summary>Starts the host, loads the model (so no measurement pays for it) and opens the control socket.</summary>
    public static async Task<RunningHost> StartAsync(IntegrationEnvironment env, bool fakeAudioDevice, string cwd)
    {
        string library = env.NewFolder("lib");
        var options = env.Host(library, fakeAudioDevice);
        var app = AppHost.Create(options, IntegrationEnvironment.AppOptions);
        await app.StartAsync();
        _ = await Task.Run(() => app.Host.Get<StemSplitter.Core.Engine.IWindowModel>()); // loads the model once, off the clock
        await app.Control.StartAsync();
        RealTimeDevice? device = fakeAudioDevice ? new RealTimeDevice(app.Host.Get<ManualClock>()) : null;
        return new RunningHost(app, new InProcessCli(options, cwd), library, device);
    }

    public async ValueTask DisposeAsync()
    {
        _device?.Dispose();
        await App.DisposeAsync();
    }

    public PlayerSnapshot Now => App.Player.Current;

    /// <summary>Waits until <paramref name="condition"/> holds on the player's state, polling every few milliseconds.</summary>
    public async Task<double> WaitFor(Func<PlayerSnapshot, bool> condition, string what, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (!condition(Now))
        {
            if (watch.Elapsed.TotalSeconds > seconds)
                Assert.Fail($"timed out after {seconds:0} s waiting for {what}; the player is {Now.Status} at {Now.Position:0.00} s, error: {Now.Error ?? "none"}");
            await Task.Delay(5);
        }
        return watch.Elapsed.TotalSeconds;
    }
}

/// <summary>
/// An hour of music for the tests that seek into audio that is not separated yet. The native engine separates a track in
/// well under a tenth of its length, so a track of a few minutes is finished before a test has played 20 seconds of it.
/// Built once from the three test tracks (ffmpeg, 64 kbit/s MP3) into the gitignored <c>native/artifacts/test-fixtures/m12</c>.
/// </summary>
internal static class LongMix
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public const int Rounds = 4;

    public static async Task<string> PathAsync()
    {
        string folder = Path.Combine(Where.Native, "artifacts", "test-fixtures", "m12");
        string path = Path.Combine(folder, "long-mix.mp3");
        await Gate.WaitAsync();
        try
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(folder);
            string list = Path.Combine(folder, "long-mix.txt");
            var lines = new List<string>();
            for (int round = 0; round < Rounds; round++)
                for (int track = 1; track <= 3; track++) lines.Add($"file '{Where.TestTrack(track)}'");
            File.WriteAllLines(list, lines);

            string partial = path + ".partial.mp3";
            var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string a in new[] { "-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-ac", "2", "-ar", "44100", "-c:a", "libmp3lame", "-b:a", "64k", partial })
                psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)!;
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) Assert.Fail($"ffmpeg could not build the long test file:\n{await stderr}");
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally { Gate.Release(); }
    }
}
