using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Hosting.Api;
using StemSplitter.Platform;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Platform.Windows.Api;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>Time that only moves when a test says so, timers included.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<Alarm> _alarms = new();
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (_gate) return _now; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var alarm = new Alarm(this, callback, state);
        alarm.Change(dueTime, period);
        return alarm;
    }

    public void Advance(TimeSpan by)
    {
        List<Alarm> due;
        lock (_gate)
        {
            _now += by.Ticks;
            due = _alarms.Where(a => a.Due <= _now).OrderBy(a => a.Due).ToList();
            foreach (var a in due) _alarms.Remove(a);
        }
        foreach (var a in due) a.Fire();
    }

    /// <summary>How many timers are waiting; tests use it to know that a limit is running before they move time.</summary>
    public int Waiting { get { lock (_gate) return _alarms.Count; } }

    private sealed class Alarm(ManualTime owner, TimerCallback callback, object? state) : ITimer
    {
        public long Due;
        public void Fire() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._alarms.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = owner._now + dueTime.Ticks;
                owner._alarms.Add(this);
            }
            return true;
        }
        public void Dispose() { lock (owner._gate) owner._alarms.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

/// <summary>The library side of the API, scripted.</summary>
internal sealed class FakeSongs : ISongSplitter
{
    public ApiReason? NotReady { get; set; }
    public List<SongProgress> Queue { get; } = new();
    public List<string> Calls { get; } = new();
    public Func<string, string, CancellationToken, Task<SongProgress>> OnRequest { get; set; } =
        (_, song, _) => Task.FromResult(new SongProgress(song, SongState.Queued, 0, 0, Position: 1));
    public Func<string, string, CancellationToken, Task<SongProgress>> OnCancel { get; set; } =
        (_, song, _) => Task.FromResult(new SongProgress(song, SongState.Stopped, 9, 24));

    public IReadOnlyList<SongProgress> QueueOf(string asker) { Note("queue " + asker.Split('\n')[0]); return Queue; }
    public Task<SongProgress> RequestAsync(string asker, string song, CancellationToken ct) { Note("split " + song); return OnRequest(asker, song, ct); }
    public Task<SongProgress> CancelAsync(string asker, string song, CancellationToken ct) { Note("cancel " + song); return OnCancel(asker, song, ct); }
    public event Action<string, SongProgress>? Progress;
    public void Raise(ApiCaller asker, SongProgress progress) => Progress?.Invoke(asker.Key, progress);
    private void Note(string call) { lock (Calls) Calls.Add(call); }
}

/// <summary>The user in front of the question.</summary>
internal sealed class FakePrompt : IApprovalPrompt
{
    private readonly SemaphoreSlim _shown = new(0);
    private TaskCompletionSource<ApprovalAnswer>? _answer;
    private int _open;

    public int Asked { get; private set; }
    public int Open => _open;
    public int MostAtOnce { get; private set; }
    public ApiCaller? About { get; private set; }

    public async Task<ApprovalAnswer> AskAsync(ApiCaller app, CancellationToken close)
    {
        Asked++;
        About = app;
        MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _open));
        var answer = _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _shown.Release();
        try { return await answer.Task.WaitAsync(close); }
        finally { Interlocked.Decrement(ref _open); }
    }

    public async Task Shown() => Assert.True(await _shown.WaitAsync(ApiRig.Patience), "the question never appeared");
    public void Answer(ApprovalAnswer answer) => _answer!.TrySetResult(answer);
}

/// <summary>A client that says exactly what a test tells it to.</summary>
internal sealed class ApiClient(Stream stream) : IDisposable
{
    public const string Preface = "stem-splitter-api 1\n";
    public const string HelloLine = """{"jsonrpc":"2.0","id":1,"method":"hello","params":{"app":"Play Music Online","version":"0.10.0","api":1}}""";

    private readonly List<byte> _read = new();

    public Stream Stream { get; } = stream;

    public Task Send(string text) => SendBytes(Encoding.UTF8.GetBytes(text));
    public async Task SendBytes(byte[] bytes) { await Stream.WriteAsync(bytes); await Stream.FlushAsync(); }
    public Task SendLine(string line) => Send(line + "\n");

    /// <summary>The next line, or null when the server has closed.</summary>
    public async Task<string?> Line(TimeSpan? patience = null)
    {
        using var limit = new CancellationTokenSource(patience ?? ApiRig.Patience);
        var buffer = new byte[4096];
        while (true)
        {
            int at = _read.IndexOf((byte)'\n');
            if (at >= 0)
            {
                var line = Encoding.UTF8.GetString(_read.GetRange(0, at).ToArray());
                _read.RemoveRange(0, at + 1);
                return line;
            }
            int n;
            try { n = await Stream.ReadAsync(buffer, limit.Token); }
            catch (IOException) { n = 0; }
            if (n == 0) return null;
            _read.AddRange(buffer[..n]);
        }
    }

    public async Task<JsonElement> Json() => JsonDocument.Parse(await Line() ?? throw new InvalidOperationException("the server closed the connection")).RootElement.Clone();

    public async Task<JsonElement> Call(string line) { await SendLine(line); return await Json(); }

    /// <summary>Reads until the server closes and returns how many bytes it sent before that.</summary>
    public async Task<int> BytesUntilClosed()
    {
        using var limit = new CancellationTokenSource(ApiRig.Patience);
        var buffer = new byte[4096];
        int total = _read.Count;
        while (true)
        {
            int n;
            try { n = await Stream.ReadAsync(buffer, limit.Token); }
            catch (IOException) { return total; }
            if (n == 0) return total;
            total += n;
        }
    }

    public async Task Nothing(int ms = 150)
    {
        try { Assert.Fail("not expected: " + await Line(TimeSpan.FromMilliseconds(ms))); }
        catch (OperationCanceledException) { }
    }

    public void Dispose() => Stream.Dispose();
}

/// <summary>The real server on this system's real transport (a pipe on Windows, TCP elsewhere), with a scripted library, user, clock and caller.</summary>
internal sealed class ApiRig : IAsyncDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    public static readonly ApiCaller Pmo = new("com.playmusiconline.PlayMusicOnline", "UU626VCLYW", ApiCaller.PlayMusicOnline);
    public static readonly ApiCaller PmoDev = new("com.playmusiconline.PlayMusicOnline.dev", "UU626VCLYW", ApiCaller.PlayMusicOnlineDevelopment);
    public const string Song = "9121de8acf83f7a9-htdemucs";

    private readonly string _pipe = "stem-splitter-api-test-" + Guid.NewGuid().ToString("N")[..12];
    private readonly List<ApiClient> _clients = new();

    public ApiRig(IApprovalPrompt? prompt = null, bool allowed = true)
    {
        Temp = Directory.CreateTempSubdirectory("stem-api").FullName;
        var env = AppPathsEnvironment.FromCurrentProcess() with { GetEnvironmentVariable = n => n == "STEM_DATA_DIR" ? Path.Combine(Temp, "data") : null };
        Settings = new SettingsStore(new AppPaths(env));
        Apps = new ApprovedApps(Settings, new ManualClock());
        if (allowed) Apps.Answer(Pmo, true);
        Transport = OperatingSystem.IsWindows()
            ? new WindowsPipeTransport(_pipe, _ => Identify())
            : new LoopbackTransport(EndpointFolder, (_, _) => Identify(), Capability.Yes);
        Server = new LocalApiServer(Transport, Songs, new ApprovalDesk(Apps, prompt ?? Prompt, Time), "2.2.0", Time);
    }

    public string Temp { get; }
    public string EndpointFolder => Path.Combine(Temp, "Shared Song Library", ".api");
    public string EndpointFile => Path.Combine(EndpointFolder, "endpoint.json");
    public SettingsStore Settings { get; }
    public ApprovedApps Apps { get; }
    public FakeSongs Songs { get; } = new();
    public FakePrompt Prompt { get; } = new();
    public ManualTime Time { get; } = new();
    public ILocalApiTransport Transport { get; }
    public LocalApiServer Server { get; }
    public Func<CallerVerdict> Identify { get; set; } = () => new CallerVerdict(Pmo);
    public int Port => JsonDocument.Parse(File.ReadAllText(EndpointFile)).RootElement.GetProperty("port").GetInt32();

    public static ApiRig Started(IApprovalPrompt? prompt = null, bool allowed = true)
    {
        var rig = new ApiRig(prompt, allowed);
        rig.Server.Start();
        Assert.True(rig.Server.Status.Supported, rig.Server.Status.Reason);
        return rig;
    }

    public async Task<ApiClient> Connect()
    {
        Stream stream;
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync((int)Patience.TotalMilliseconds);
            stream = pipe;
        }
        else
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(IPAddress.Loopback, Port);
            stream = new NetworkStream(socket, ownsSocket: true);
        }
        var client = new ApiClient(stream);
        _clients.Add(client);
        return client;
    }

    /// <summary>A client that has said the preface and <c>hello</c>.</summary>
    public async Task<ApiClient> Greeted()
    {
        var client = await Connect();
        await client.Send(ApiClient.Preface);
        Assert.True((await client.Call(ApiClient.HelloLine)).TryGetProperty("result", out _));
        return client;
    }

    public static async Task Until(Func<bool> met, string what)
    {
        var end = DateTime.UtcNow + Patience;
        while (!met())
        {
            Assert.True(DateTime.UtcNow < end, "never happened: " + what);
            await Task.Delay(5);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) client.Dispose();
        await Server.DisposeAsync();
        Settings.Dispose();
        Directory.Delete(Temp, recursive: true);
    }
}
