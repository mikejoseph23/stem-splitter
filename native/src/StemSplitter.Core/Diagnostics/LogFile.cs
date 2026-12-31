using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace StemSplitter.Core.Diagnostics;

/// <summary>
/// Keeps what the app logs in a file, so that a failure on somebody's computer can be looked at afterwards. At most two files
/// of the given size: the current one, and the one before it with <c>.1</c> after its name. <see cref="LogText"/> decides what
/// may be in it, and nothing is sent anywhere.
/// </summary>
/// <remarks>
/// Logging never throws and never waits for the disk: a line goes into a queue, and one thread of its own writes it (not the
/// thread pool, which may be what is stuck). When the disk can't keep up, lines are dropped and counted. A written line is with
/// the operating system, so it survives a force quit.
/// </remarks>
public sealed class LogFile : ILoggerProvider
{
    /// <summary>The window app's log inside the logs folder.</summary>
    public const string FileName = "app.log";

    /// <summary>How large one file gets.</summary>
    public const long DefaultMaxBytes = 2_000_000;

    private const int QueueLength = 4096;
    private static readonly TimeSpan LastLines = TimeSpan.FromSeconds(2);

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly TimeProvider _time;
    private readonly BlockingCollection<string> _queue = new(QueueLength);
    private readonly Thread _writer;
    private int _lost;

    /// <summary>Logs to <paramref name="path"/>. The folder is made with the first line.</summary>
    public LogFile(string path, long maxBytes = DefaultMaxBytes, TimeProvider? time = null)
    {
        _path = path;
        _maxBytes = maxBytes;
        _time = time ?? TimeProvider.System;
        _writer = new Thread(Write) { Name = "stem-log", IsBackground = true };
        _writer.Start();
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    /// <summary>Writes what is still waiting, for two seconds at most.</summary>
    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(LastLines);
    }

    private void Add(string line)
    {
        try { if (!_queue.TryAdd(line)) Interlocked.Increment(ref _lost); }
        catch (InvalidOperationException) { } // the app has closed the log
    }

    private string Line(string level, string category, string text) => string.Create(CultureInfo.InvariantCulture,
        $"{_time.GetUtcNow():yyyy-MM-dd HH:mm:ss.fff}Z {Environment.ProcessId} {level} {category}: {text}\n");

    // ------------------------------------------------------------------------------------------ the writing thread

    private void Write()
    {
        foreach (var first in _queue.GetConsumingEnumerable())
        {
            var batch = new List<string> { first };
            while (batch.Count < 256 && _queue.TryTake(out var next)) batch.Add(next);
            if (Interlocked.Exchange(ref _lost, 0) is > 0 and var lost) batch.Add(Line("WARN", nameof(LogFile), $"{lost} lines were lost"));
            int written = 0;
            try { Append(batch, ref written); }
            catch (Exception) { Interlocked.Add(ref _lost, batch.Count - written); } // no folder, no space, no access: the next line tries again
        }
    }

    private void Append(List<string> batch, ref int written)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        FileStream? file = null;
        try
        {
            foreach (var line in batch)
            {
                var bytes = Encoding.UTF8.GetBytes(line);
                file ??= Open();
                if (file.Length > 0 && file.Length + bytes.Length > _maxBytes)
                {
                    file.Dispose();
                    file = null;
                    File.Move(_path, _path + ".1", overwrite: true);
                    file = Open();
                }
                file.Write(bytes);
                written++;
            }
        }
        finally { file?.Dispose(); }
    }

    /// <summary>Unbuffered, and open to others: a second copy of the app may write a line, and the person may read it.</summary>
    private FileStream Open() => new(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);

    private sealed class Logger(LogFile owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try
            {
                string level = logLevel switch { >= LogLevel.Error => "ERROR", LogLevel.Warning => "WARN", LogLevel.Information => "INFO", _ => "DEBUG" };
                owner.Add(owner.Line(level, category, LogText.Of(state, exception)));
            }
            catch (Exception) { } // the log must not be what breaks the app
        }
    }
}
