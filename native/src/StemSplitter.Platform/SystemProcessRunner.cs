using System.Diagnostics;
using System.Text;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform;

/// <summary>Runs external programs with <see cref="Process"/>. Arguments are never passed through a shell.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
    {
        using var process = new Process { StartInfo = BuildStartInfo(spec) };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        process.WaitForExit(); // flush the async readers
        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    /// <inheritdoc />
    public IRunningProcess Start(ProcessSpec spec) => new RunningProcess(spec);

    internal static ProcessStartInfo BuildStartInfo(ProcessSpec spec)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in spec.Arguments) info.ArgumentList.Add(arg);
        if (spec.WorkingDirectory is not null) info.WorkingDirectory = spec.WorkingDirectory;
        if (spec.Environment is not null)
            foreach (var (key, value) in spec.Environment) info.Environment[key] = value;
        return info;
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
    }

    private sealed class RunningProcess : IRunningProcess
    {
        /// <summary>Most stderr lines kept for a first subscriber; a child that talks this much before anyone listens loses the rest.</summary>
        private const int MaxBufferedLines = 2000;

        private readonly Process _process;
        private readonly object _lines = new();
        private List<string>? _early = new(); // lines read before the first subscriber; null once one has subscribed
        private Action<string>? _errorLine;

        public RunningProcess(ProcessSpec spec)
        {
            _process = new Process { StartInfo = BuildStartInfo(spec), EnableRaisingEvents = true };
            _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) OnErrorLine(e.Data); };
            _process.Start();
            _process.BeginErrorReadLine();
        }

        public Stream StandardInput => _process.StandardInput.BaseStream;
        public Stream StandardOutput => _process.StandardOutput.BaseStream;

        // Reading starts when the process does, before a caller can subscribe, so the first lines (often the only
        // explanation of a failed start) would be lost. They are kept until the first subscriber arrives and handed
        // to it, in order, before any later line. Delivery is under one lock, which is what keeps that order.
        public event Action<string> ErrorLine
        {
            add
            {
                lock (_lines)
                {
                    _errorLine += value;
                    var early = _early;
                    _early = null;
                    if (early is not null) foreach (var line in early) value(line);
                }
            }
            remove { lock (_lines) _errorLine -= value; }
        }

        private void OnErrorLine(string line)
        {
            lock (_lines)
            {
                if (_early is not null)
                {
                    if (_early.Count < MaxBufferedLines) _early.Add(line);
                    return;
                }
                _errorLine?.Invoke(line);
            }
        }
        public bool HasExited => _process.HasExited;

        public async Task<int> WaitForExitAsync(CancellationToken ct = default)
        {
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            return _process.ExitCode;
        }

        public void Kill() => TryKill(_process);

        public void Dispose()
        {
            TryKill(_process);
            _process.Dispose();
        }
    }
}
