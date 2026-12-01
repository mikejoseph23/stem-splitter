using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Python.Tests;

/// <summary>How a scripted sidecar misbehaves. Defaults are a healthy sidecar with a 16-sample window.</summary>
internal sealed record SidecarScript
{
    public int CrashAfterInfers { get; init; } = int.MaxValue;
    public bool HangOnInfer { get; init; }
    public bool DieBeforeHello { get; init; }
    public string? InferError { get; init; }
    public string[] StderrOnHello { get; init; } = Array.Empty<string>();
}

/// <summary>
/// An <see cref="IProcessRunner"/> whose "processes" are threads speaking the sidecar protocol over real anonymous
/// pipes, so the C# client is exercised without Python. <c>script(startIndex)</c> says how each start behaves.
/// </summary>
internal sealed class ScriptedRunner : IProcessRunner
{
    public const int Segment = 16;
    private readonly Func<int, SidecarScript> _script;
    private readonly Exception? _startFailure;

    public ScriptedRunner(Func<int, SidecarScript>? script = null, Exception? startFailure = null)
    {
        _script = script ?? (_ => new SidecarScript());
        _startFailure = startFailure;
    }

    public List<ScriptedProcess> Processes { get; } = new();
    public List<ProcessSpec> Specs { get; } = new();

    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default) => throw new NotSupportedException();

    public IRunningProcess Start(ProcessSpec spec)
    {
        Specs.Add(spec);
        if (_startFailure is not null) throw _startFailure;
        var process = new ScriptedProcess(_script(Processes.Count));
        Processes.Add(process);
        return process;
    }
}

internal sealed class ScriptedProcess : IRunningProcess
{
    private readonly SidecarScript _script;
    private readonly AnonymousPipeServerStream _stdinWriter = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream _stdinReader;
    private readonly AnonymousPipeServerStream _stdoutWriter = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream _stdoutReader;
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _exited;

    public ScriptedProcess(SidecarScript script)
    {
        _script = script;
        _stdinReader = new AnonymousPipeClientStream(PipeDirection.In, _stdinWriter.ClientSafePipeHandle);
        _stdoutReader = new AnonymousPipeClientStream(PipeDirection.In, _stdoutWriter.ClientSafePipeHandle);
        new Thread(Serve) { IsBackground = true, Name = "scripted sidecar" }.Start();
    }

    public bool QuitReceived { get; private set; }
    public int InferCount { get; private set; }

    public Stream StandardInput => _stdinWriter;
    public Stream StandardOutput => _stdoutReader;
    public event Action<string>? ErrorLine;
    public bool HasExited => _exited;
    public Task<int> WaitForExitAsync(CancellationToken ct = default) => _exit.Task.WaitAsync(ct);

    public void Kill()
    {
        Close(137);
        try { _stdinWriter.Dispose(); } catch (IOException) { }
    }

    public void Dispose() => Kill();

    private void Close(int code)
    {
        _exited = true;
        try { _stdoutWriter.Dispose(); } catch (IOException) { }
        try { _stdinReader.Dispose(); } catch (IOException) { }
        _exit.TrySetResult(code);
    }

    private string? ReadLine()
    {
        var bytes = new List<byte>();
        while (true)
        {
            int b = _stdinReader.ReadByte();
            if (b < 0) return null;
            if (b == '\n') return Encoding.UTF8.GetString(bytes.ToArray());
            bytes.Add((byte)b);
        }
    }

    private void Reply(string json, ReadOnlySpan<byte> payload = default)
    {
        _stdoutWriter.Write(Encoding.UTF8.GetBytes(json + "\n"));
        if (!payload.IsEmpty) _stdoutWriter.Write(payload);
        _stdoutWriter.Flush();
    }

    private void Serve()
    {
        const int seg = ScriptedRunner.Segment;
        try
        {
            while (ReadLine() is { } line)
            {
                string op = JsonDocument.Parse(line).RootElement.GetProperty("op").GetString()!;
                if (op == "hello")
                {
                    if (_script.DieBeforeHello) { foreach (var l in _script.StderrOnHello) ErrorLine?.Invoke(l); Close(1); return; }
                    foreach (var l in _script.StderrOnHello) ErrorLine?.Invoke(l);
                    Reply($$"""{"ok":true,"model":"htdemucs","sources":["drums","bass","other","vocals"],"samplerate":44100,"channels":2,"segment_samples":{{seg}},"device":"fake"}""");
                }
                else if (op == "infer")
                {
                    var mix = new byte[2 * seg * 4];
                    _stdinReader.ReadExactly(mix);
                    InferCount++;
                    if (InferCount > _script.CrashAfterInfers) { Close(139); return; }
                    if (_script.HangOnInfer) { Thread.Sleep(Timeout.Infinite); }
                    if (_script.InferError is { } error) { Reply($$"""{"ok":false,"error":"{{error}}"}"""); continue; }
                    var x = MemoryMarshal.Cast<byte, float>(mix);
                    var stems = new float[4 * 2 * seg];
                    for (int k = 0; k < 4; k++)
                        for (int i = 0; i < 2 * seg; i++) stems[k * 2 * seg + i] = x[i] / 4;
                    Reply("""{"ok":true}""", MemoryMarshal.AsBytes<float>(stems));
                }
                else if (op == "quit")
                {
                    QuitReceived = true;
                    Close(0);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or EndOfStreamException) { }
        Close(_exited ? 0 : 1);
    }
}

/// <summary>Collects log messages so a test can see what was forwarded.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Messages) Messages.Add(formatter(state, exception));
    }
}

internal static class ScriptedFailures
{
    public static Exception MissingExecutable() => new Win32Exception("No such file or directory");
}
