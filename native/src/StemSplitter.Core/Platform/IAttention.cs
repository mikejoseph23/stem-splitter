namespace StemSplitter.Core.Platform;

/// <summary>
/// Tells the person that a window of this app wants something, the way the system does it: the Dock icon bounces, the
/// taskbar button flashes. It never brings anything to the front.
/// </summary>
public interface IAttention
{
    /// <summary>Whether this system has such a signal.</summary>
    Capability Availability { get; }

    /// <summary>Starts the signal for a window, until the person comes to the app or the result is disposed. Call both on the UI thread.</summary>
    /// <param name="window">The system's handle of the window (used on Windows only).</param>
    IDisposable Ask(IntPtr window);
}

/// <summary>No signal: tests, and Linux, where no app asks for anything.</summary>
public sealed class NoAttention : IAttention
{
    /// <inheritdoc />
    public Capability Availability { get; } = Capability.No(Localization.CoreText.Get("Attention.None"));

    /// <inheritdoc />
    public IDisposable Ask(IntPtr window) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }
}
