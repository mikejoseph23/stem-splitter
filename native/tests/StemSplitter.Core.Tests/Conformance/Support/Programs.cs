using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace StemSplitter.Conformance;

/// <summary>Where things are, found by walking up from the test binary. Nothing here touches the real library.</summary>
internal static class Repo
{
    private static readonly Lazy<string> _root = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "stem_splitter", "cache.py"))) return dir.FullName;
        throw new DirectoryNotFoundException("the repo root (stem_splitter/cache.py) was not found above " + AppContext.BaseDirectory);
    });

    public static string Root => _root.Value;

    public static string Native => Path.Combine(Root, "native");

    /// <summary>Test data made once per machine and kept (gitignored, under <c>native/artifacts</c>).</summary>
    public static string Fixtures => Path.Combine(Native, "artifacts", "test-fixtures", "m8");

    public static string Python
    {
        get
        {
            var python = Path.Combine(Root, ".venv", "bin", "python");
            if (!File.Exists(python)) Assert.Fail("the repo's .venv is missing; the cross-language tests need it: " + python);
            return python;
        }
    }

    public static string Peer => Path.Combine(Native, "tests", "tools", "library_peer.py");

    /// <summary>The newest built LibraryProbe (Debug or Release). The solution build makes it; so does <c>native/dotnet.sh build native/tests/tools/LibraryProbe</c>.</summary>
    public static string Probe
    {
        get
        {
            var found = new[] { "debug", "release" }
                .Select(c => Path.Combine(Native, "artifacts", "bin", "LibraryProbe", c, "LibraryProbe"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (found is null) Assert.Fail("LibraryProbe is not built. Run: native/dotnet.sh build native/tests/tools/LibraryProbe");
            return found!;
        }
    }

    /// <summary>One of the owner's songs. They are not in git, so a clean checkout fails here with the reason.</summary>
    public static string TestTrack(int number)
    {
        var path = Path.Combine(Root, "test-tracks", number + ".m4a");
        if (!File.Exists(path)) Assert.Fail($"{path} is missing; the slow lane needs the owner's test tracks (they are not in git).");
        return path;
    }
}

/// <summary>A program (the C# probe or the Python peer) that takes the commands of <c>Program.cs</c> and <c>library_peer.py</c>.</summary>
internal sealed class Peer
{
    private readonly string[] _prefix;
    private readonly string _cacheDir;

    private Peer(string name, string[] prefix, string cacheDir)
    {
        Name = name;
        _prefix = prefix;
        _cacheDir = cacheDir;
    }

    public string Name { get; }

    public string[] Prefix => _prefix;

    public static Peer Python(string cacheDir) => new("python", [Repo.Python, "-I", Repo.Peer], cacheDir);

    public static Peer CSharp(string cacheDir) => new("csharp", [Repo.Probe], cacheDir);

    /// <summary>Alternating key and value; a <c>true</c> value is a flag, <c>null</c> or <c>false</c> leaves the option out.</summary>
    public string[] Argv(string command, params object?[] options)
    {
        var argv = new List<string>(_prefix) { command };
        for (int i = 0; i < options.Length; i += 2)
        {
            var key = (string)options[i]!;
            var value = options[i + 1];
            if (value is null or false) continue;
            argv.Add("--" + key);
            if (value is not true) argv.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!);
        }
        return argv.ToArray();
    }

    public Session Start(string command, params object?[] options)
    {
        var argv = Argv(command, options);
        var info = new ProcessStartInfo(argv[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in argv.Skip(1)) info.ArgumentList.Add(a);
        info.Environment["STEM_CACHE_DIR"] = _cacheDir; // the real library is never the default for a test
        info.Environment["PATH"] = "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin";
        info.Environment.Remove("STEM_ENGINE");
        return new Session(argv, Process.Start(info)!);
    }

    public IReadOnlyList<JsonElement> Run(string command, params object?[] options)
    {
        using var session = Start(command, options);
        return session.Finish();
    }

    /// <summary>Runs to completion and returns the last event with this name.</summary>
    public JsonElement Last(string command, string eventName, params object?[] options) =>
        Run(command, options).Last(e => e.GetProperty("event").GetString() == eventName);

    /// <summary>Runs and returns the exit code instead of asserting success (for usage errors).</summary>
    public int ExitCode(string command, params object?[] options)
    {
        using var session = Start(command, options);
        session.Process.StandardInput.Close();
        session.Process.WaitForExit(30_000);
        return session.Process.ExitCode;
    }
}

/// <summary>A running peer: its JSON lines are collected as they arrive.</summary>
internal sealed class Session : IDisposable
{
    private readonly string[] _argv;
    private readonly BlockingCollection<JsonElement> _queue = new();
    private readonly List<JsonElement> _events = new();
    private readonly Task _reader;
    private readonly Task<string> _stderr;

    public Session(string[] argv, Process process)
    {
        _argv = argv;
        Process = process;
        _stderr = process.StandardError.ReadToEndAsync();
        _reader = Task.Run(() =>
        {
            string? line;
            while ((line = process.StandardOutput.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var element = JsonDocument.Parse(line).RootElement.Clone();
                lock (_events) _events.Add(element);
                _queue.Add(element);
            }
            _queue.CompleteAdding();
        });
    }

    public Process Process { get; }

    public IReadOnlyList<JsonElement> Events { get { lock (_events) return _events.ToList(); } }

    public IEnumerable<JsonElement> Of(string name) => Events.Where(e => e.GetProperty("event").GetString() == name);

    /// <summary>Blocks until an event with this name arrives.</summary>
    public JsonElement WaitFor(string name, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !_queue.TryTake(out var e, left))
            {
                Assert.Fail($"no '{name}' event within {seconds}s from {string.Join(' ', _argv.Skip(1))}; got {string.Join(" ", Events.Select(x => x.GetProperty("event").GetString()))}");
                return default;
            }
            if (e.GetProperty("event").GetString() == name) return e;
        }
    }

    public void Send(string line = "go")
    {
        Process.StandardInput.WriteLine(line);
        Process.StandardInput.Flush();
    }

    /// <summary>Closes stdin, waits for the exit and asserts it was clean. Returns every event printed.</summary>
    public IReadOnlyList<JsonElement> Finish(int seconds = 600)
    {
        try { Process.StandardInput.Close(); } catch (IOException) { }
        Assert.True(Process.WaitForExit(seconds * 1000), $"{string.Join(' ', _argv.Skip(1))} did not exit in {seconds}s");
        _reader.Wait(TimeSpan.FromSeconds(10));
        Assert.True(Process.ExitCode == 0, $"{string.Join(' ', _argv.Skip(1))} exited {Process.ExitCode}: {_stderr.GetAwaiter().GetResult()}");
        return Events;
    }

    public void Dispose()
    {
        try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        Process.Dispose();
    }
}
