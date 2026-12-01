using System.Text;

namespace StemSplitter.Core.Platform;

/// <summary>What to run. Arguments are passed as a list, never through a shell.</summary>
/// <param name="FileName">The program to run (a full path, as found by <see cref="IToolLocator"/>).</param>
/// <param name="Arguments">Arguments, one per element.</param>
/// <param name="WorkingDirectory">Working directory, or null for the current one.</param>
/// <param name="Environment">Extra environment variables merged over the inherited ones.</param>
public sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>The outcome of a process that ran to completion.</summary>
/// <param name="ExitCode">The exit code.</param>
/// <param name="StandardOutput">Everything written to stdout (decoded as UTF-8).</param>
/// <param name="StandardError">Everything written to stderr (decoded as UTF-8).</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>A process started with redirected streams, for long-lived children such as the Python sidecar.</summary>
public interface IRunningProcess : IDisposable
{
    /// <summary>The child's stdin.</summary>
    Stream StandardInput { get; }

    /// <summary>The child's stdout, binary.</summary>
    Stream StandardOutput { get; }

    /// <summary>Raised for each line the child writes to stderr.</summary>
    event Action<string> ErrorLine;

    /// <summary>True while the process has not exited.</summary>
    bool HasExited { get; }

    /// <summary>Completes with the exit code.</summary>
    Task<int> WaitForExitAsync(CancellationToken ct = default);

    /// <summary>Ends the process (and, where the OS allows, its children).</summary>
    void Kill();
}

/// <summary>Runs external programs (ffmpeg, ffprobe, the Python sidecar, <c>open</c>) as separate processes.</summary>
public interface IProcessRunner
{
    /// <summary>Runs a program to completion and captures its output.</summary>
    Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default);

    /// <summary>Starts a program with redirected stdin, stdout and stderr and returns without waiting.</summary>
    IRunningProcess Start(ProcessSpec spec);
}
