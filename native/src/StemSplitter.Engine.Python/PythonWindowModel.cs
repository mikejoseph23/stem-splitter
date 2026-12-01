using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Python;

/// <summary>
/// An <see cref="IWindowModel"/> that runs one window per request in a long-lived Python sidecar
/// (<c>python -m stem_splitter.sidecar</c>): the oracle the C# grid is checked against, and the engine the app runs
/// when no native route passes the speed and quality gate. See "Sidecar protocol" in the native plan's Contracts.
/// </summary>
/// <remarks>
/// The sidecar starts in the constructor (loading the model takes seconds) and ends on <see cref="Dispose"/>. If it
/// dies in the middle of a window, that window is retried once on a freshly started sidecar; a second failure throws
/// <see cref="EngineException"/>. A reply of <c>ok: false</c> is an error from the model, not a crash, and does not
/// restart anything. Stderr lines are forwarded to the logger.
/// </remarks>
public sealed class PythonWindowModel : IWindowModel
{
    private const int MaxLine = 1 << 20;
    private const int StderrTail = 8;

    private readonly IProcessRunner _runner;
    private readonly PythonWindowModelOptions _options;
    private readonly PythonInterpreterLocator _locator;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private Session? _session;
    private bool _disposed;

    /// <summary>
    /// Starts the sidecar and waits for its <c>hello</c>. Throws <see cref="EngineException"/> with one readable
    /// sentence if the interpreter is missing or the sidecar does not come up.
    /// </summary>
    public PythonWindowModel(IProcessRunner runner, PythonWindowModelOptions options, PythonInterpreterLocator locator,
        ILogger<PythonWindowModel>? logger = null)
    {
        _runner = runner;
        _options = options;
        _locator = locator;
        _logger = logger ?? NullLogger<PythonWindowModel>.Instance;
        _session = StartSession();
        Descriptor = _session.Descriptor;
    }

    /// <inheritdoc />
    public ModelDescriptor Descriptor { get; }

    /// <summary>The device the sidecar reported in <c>hello</c> (<c>mps</c>, <c>cpu</c>, <c>fake</c>).</summary>
    public string Device => _session?.Device ?? "";

    /// <summary>How many times the sidecar had to be restarted after a crash.</summary>
    public int RestartCount { get; private set; }

    /// <inheritdoc />
    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        int per = Descriptor.Channels * Descriptor.SegmentSamples;
        if (mix.Length != per) throw new ArgumentException($"Expected {per} mix samples, got {mix.Length}.", nameof(mix));
        if (stems.Length != Descriptor.Sources.Count * per)
            throw new ArgumentException($"Expected {Descriptor.Sources.Count * per} stem samples, got {stems.Length}.", nameof(stems));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    _session ??= StartSession(expected: Descriptor);
                    _session.Infer(mix, stems, _options.RequestTimeout);
                    return;
                }
                catch (SidecarGoneException ex)
                {
                    _logger.LogWarning(ex, "The Python engine stopped during a window.");
                    _session?.Dispose();
                    _session = null;
                    if (attempt >= 1)
                        throw new EngineException($"The Python engine stopped and did not recover: {ex.Message}", ex);
                    RestartCount++;
                    _logger.LogInformation("Restarting the Python engine.");
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _session?.Dispose();
            _session = null;
        }
    }

    private Session StartSession(ModelDescriptor? expected = null)
    {
        var location = _locator.Locate(_options.PythonPath);
        var args = new List<string> { "-m", "stem_splitter.sidecar", "--model", _options.Model };
        if (_options.Device is not null) { args.Add("--device"); args.Add(_options.Device); }
        if (_options.Fake) args.Add("--fake");
        if (_options.Fake && _options.FakeSegmentSamples is int seg) { args.Add("--segment-samples"); args.Add(seg.ToString(System.Globalization.CultureInfo.InvariantCulture)); }

        var spec = new ProcessSpec(location.Python, args, location.ProjectRoot,
            new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1" });

        IRunningProcess process;
        try { process = _runner.Start(spec); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new EngineException($"The Python engine could not be started ({location.Python}): {ex.Message}", ex);
        }

        var session = new Session(process, _logger);
        try
        {
            session.Hello(_options.StartupTimeout);
        }
        catch (SidecarGoneException ex)
        {
            session.Dispose();
            throw new EngineException(session.DescribeFailure($"The Python engine did not start: {ex.Message}"), ex);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        if (expected is not null && (session.Descriptor.SegmentSamples != expected.SegmentSamples
            || session.Descriptor.Sources.Count != expected.Sources.Count))
        {
            session.Dispose();
            throw new EngineException("The restarted Python engine reports a different model than before.");
        }
        _logger.LogInformation("Python engine ready: {Model} on {Device}, window {Segment} samples.",
            session.Descriptor.Id, session.Device, session.Descriptor.SegmentSamples);
        return session;
    }

    /// <summary>The sidecar died, hung, or sent something that is not the protocol.</summary>
    private sealed class SidecarGoneException : Exception
    {
        public SidecarGoneException(string message, Exception? inner = null) : base(message, inner) { }
    }

    private sealed class Session : IDisposable
    {
        private readonly IRunningProcess _process;
        private readonly ILogger _logger;
        private readonly Stream _in;
        private readonly Stream _out;
        private readonly ConcurrentQueue<string> _stderr = new();
        private ModelDescriptor? _descriptor;

        public Session(IRunningProcess process, ILogger logger)
        {
            _process = process;
            _logger = logger;
            _process.ErrorLine += OnErrorLine;
            _in = process.StandardInput;
            _out = new BufferedStream(process.StandardOutput, 64 * 1024);
        }

        public ModelDescriptor Descriptor => _descriptor ?? throw new InvalidOperationException("hello has not run");

        public string Device { get; private set; } = "";

        private void OnErrorLine(string line)
        {
            _logger.LogInformation("python: {Line}", line);
            _stderr.Enqueue(line);
            while (_stderr.Count > StderrTail && _stderr.TryDequeue(out _)) { }
        }

        public string DescribeFailure(string message)
        {
            string? last = _stderr.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
            return last is null ? message : $"{message} ({last.Trim()})";
        }

        public void Hello(TimeSpan timeout) =>
            Exchange("""{"op":"hello"}""", ReadOnlySpan<byte>.Empty, timeout, reply =>
            {
                var root = reply.RootElement;
                int rate = root.GetProperty("samplerate").GetInt32();
                int channels = root.GetProperty("channels").GetInt32();
                int seg = root.GetProperty("segment_samples").GetInt32();
                var sources = root.GetProperty("sources").EnumerateArray().Select(e => e.GetString()!).ToArray();
                if (rate != 44100 || channels != 2 || seg <= 0 || sources.Length == 0)
                    throw new SidecarGoneException($"the sidecar describes an unsupported model ({rate} Hz, {channels} channels, window {seg}, {sources.Length} stems)");
                Device = root.TryGetProperty("device", out var d) ? d.GetString() ?? "" : "";
                _descriptor = new ModelDescriptor(root.GetProperty("model").GetString()!, sources, rate, channels, seg, "python");
            }, stemBytes: default);

        public void Infer(ReadOnlySpan<float> mix, Span<float> stems, TimeSpan timeout) =>
            Exchange("""{"op":"infer"}""", MemoryMarshal.AsBytes(mix), timeout, reply =>
            {
                if (!reply.RootElement.GetProperty("ok").GetBoolean())
                {
                    string error = reply.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "unknown error" : "unknown error";
                    throw new EngineException($"The Python engine could not separate a window: {error}");
                }
            }, MemoryMarshal.AsBytes(stems));

        // Sends one request, reads the JSON line that answers it, lets the handler look at it, then reads the reply
        // payload into stemBytes (when the reply was ok and a buffer was given). A watchdog kills the sidecar if it
        // hangs, which shows up as the end of its stdout. Anything that is not a clean exchange is "gone".
        private void Exchange(string json, ReadOnlySpan<byte> payload, TimeSpan timeout, Action<JsonDocument> onReply, Span<byte> stemBytes)
        {
            bool timedOut = false;
            using var timer = new Timer(_ => { timedOut = true; _process.Kill(); }, null, timeout, Timeout.InfiniteTimeSpan);
            try
            {
                if (_process.HasExited) throw new SidecarGoneException("the sidecar is not running");
                _in.Write(Encoding.UTF8.GetBytes(json + "\n"));
                if (!payload.IsEmpty) _in.Write(payload);
                _in.Flush();
                using var reply = JsonDocument.Parse(ReadLine());
                onReply(reply);
                if (!stemBytes.IsEmpty) _out.ReadExactly(stemBytes);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or EndOfStreamException or JsonException
                                          or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new SidecarGoneException(
                    timedOut ? "it did not answer in time"
                    : ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException ? "it sent something that is not the protocol"
                    : "it closed its pipes", ex);
            }
        }

        private string ReadLine()
        {
            var bytes = new List<byte>(256);
            while (true)
            {
                int b = _out.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                if (b == '\n') break;
                bytes.Add((byte)b);
                if (bytes.Count > MaxLine) throw new JsonException("line too long");
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _in.Write("""{"op":"quit"}"""u8);
                    _in.WriteByte((byte)'\n');
                    _in.Flush();
                    _process.WaitForExitAsync().Wait(TimeSpan.FromSeconds(3));
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or AggregateException)
            {
                // already gone
            }
            _process.ErrorLine -= OnErrorLine;
            _process.Dispose(); // kills it if it is still running
        }
    }
}
