using System.Reflection;
using System.Runtime.InteropServices;

namespace StemSplitter.App;

/// <summary>
/// The app's crash log, <c>&lt;data&gt;/logs/crash.log</c> (on a Mac
/// <c>~/Library/Application Support/stem-splitter/logs/crash.log</c>). It records every exception that escapes: on the
/// UI thread, on any other thread, in a task nobody awaited, and when the window's event loop stops on one. It also
/// records a quit asked for by a signal (another program ending the app), which leaves no macOS crash report either.
/// A normal quit writes nothing. Writing never throws: the log must not be what takes the app down.
/// </summary>
public sealed class CrashLog : IDisposable
{
    /// <summary>The file name inside the logs folder.</summary>
    public const string FileName = "crash.log";

    private const long MaxBytes = 1_000_000;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly List<IDisposable> _subscriptions = [];
    private string? _lastText;
    private DateTimeOffset _lastAt;

    public CrashLog(string folder) => Folder = folder;

    /// <summary>The logs folder.</summary>
    public string Folder { get; }

    /// <summary>The log file.</summary>
    public string FilePath => Path.Combine(Folder, FileName);

    /// <summary>
    /// Appends one entry: when (UTC), which process and version, what happened, and the exception in full. The same
    /// exception repeated within a few seconds (a failure on every frame, say) is written once.
    /// </summary>
    public void Write(string what, Exception? ex = null)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var text = ex is null ? what : $"{what}{Environment.NewLine}{ex}";
            lock (_gate)
            {
                if (text == _lastText && now - _lastAt < RepeatWindow) return;
                _lastText = text;
                _lastAt = now;
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath,
                    $"{now:yyyy-MM-dd HH:mm:ss.fff} UTC, pid {Environment.ProcessId}, version {Version}{Environment.NewLine}{text}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Nowhere left to report it.
        }
    }

    /// <summary>
    /// Starts recording exceptions from any thread, tasks whose failure nobody observed (they are then marked observed,
    /// which is the runtime's default anyway), and quit signals. The UI thread's own exceptions are hooked by the app,
    /// which owns the dispatcher. Dispose to stop.
    /// </summary>
    public CrashLog StartWatching()
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        if (!OperatingSystem.IsWindows())
        {
            foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGHUP })
            {
                // Recorded only; the signal then does what it always does (a clean quit).
                _subscriptions.Add(PosixSignalRegistration.Create(signal, c => Write($"Asked to quit by {c.Signal} (another program ended the app, or the system is logging out).")));
            }
        }
        return this;
    }

    private void OnUnhandled(object? sender, UnhandledExceptionEventArgs e) =>
        Write(e.IsTerminating ? "Unhandled exception; the app is closing." : "Unhandled exception.", e.ExceptionObject as Exception);

    private void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Write("A background task failed and nothing was waiting for it.", e.Exception);
        e.SetObserved();
    }

    private static string Version =>
        typeof(CrashLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(CrashLog).Assembly.GetName().Version?.ToString() ?? "unknown";

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        TaskScheduler.UnobservedTaskException -= OnUnobserved;
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();
    }
}
