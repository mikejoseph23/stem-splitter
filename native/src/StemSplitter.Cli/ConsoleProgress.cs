using System.Globalization;
using StemSplitter.Core.Commands;

namespace StemSplitter.Cli;

/// <summary>Progress lines on stderr, throttled so a fast job does not flood the terminal.</summary>
internal sealed class ConsoleProgress : IProgress<CommandProgress>
{
    private readonly TextWriter _err;
    private readonly object _gate = new();
    private string? _lastMessage;
    private double _lastFraction = -1;

    public ConsoleProgress(TextWriter err) => _err = err;

    public void Report(CommandProgress value)
    {
        lock (_gate)
        {
            bool changed = value.Message != _lastMessage;
            bool moved = value.Fraction is { } f && f - _lastFraction >= 0.05;
            bool done = value.Fraction is >= 1;
            if (!changed && !moved && !done) return;
            _lastMessage = value.Message;
            _lastFraction = value.Fraction ?? _lastFraction;
            string percent = value.Fraction is { } p ? $" ({(p * 100).ToString("0", CultureInfo.InvariantCulture)}%)" : "";
            _err.WriteLine(value.Message + percent);
        }
    }
}
