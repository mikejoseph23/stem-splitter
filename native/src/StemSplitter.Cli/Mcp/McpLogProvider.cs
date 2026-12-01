using Microsoft.Extensions.Logging;

namespace StemSplitter.Cli.Mcp;

/// <summary>
/// Log lines for the MCP server: to stderr (a client shows it in its server log) and appended to a file. Never stdout,
/// which belongs to the protocol. A file that cannot be written is skipped, not an error.
/// </summary>
internal sealed class McpLogProvider : ILoggerProvider
{
    private readonly TextWriter _stderr;
    private readonly Func<string> _file;
    private readonly object _gate = new();
    private bool _fileBroken;

    public McpLogProvider(TextWriter stderr, Func<string> file)
    {
        _stderr = stderr;
        _file = file;
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private void Write(string line)
    {
        lock (_gate)
        {
            try { _stderr.WriteLine(line); _stderr.Flush(); } catch (IOException) { }
            if (_fileBroken) return;
            try
            {
                string path = _file();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _fileBroken = true;
            }
        }
    }

    private sealed class Logger : ILogger
    {
        private readonly McpLogProvider _owner;
        private readonly string _category;

        public Logger(McpLogProvider owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string text = $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z [{logLevel}] {_category}: {formatter(state, exception)}";
            if (exception is not null) text += Environment.NewLine + exception;
            _owner.Write(text);
        }
    }
}
