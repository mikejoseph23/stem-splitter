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
        private readonly Process _process;

        public RunningProcess(ProcessSpec spec)
        {
            _process = new Process { StartInfo = BuildStartInfo(spec), EnableRaisingEvents = true };
            _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) ErrorLine?.Invoke(e.Data); };
            _process.Start();
            _process.BeginErrorReadLine();
        }

        public Stream StandardInput => _process.StandardInput.BaseStream;
        public Stream StandardOutput => _process.StandardOutput.BaseStream;
        public event Action<string>? ErrorLine;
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
