namespace StemSplitter.Core.Platform;

/// <summary>
/// For a window that appears while the person may be in another app: the system's own signal that it wants something (the
/// Dock icon bounces, the taskbar button flashes), and the way back to that other app afterwards.
/// </summary>
public interface IAttention
{
    /// <summary>Whether this system has such a signal.</summary>
    Capability Availability { get; }

    /// <summary>Starts the signal for a window, until the person comes to the app or the result is disposed. Call both on the UI thread.</summary>
    /// <param name="window">The system's handle of the window (used on Windows only).</param>
    IDisposable Ask(IntPtr window);

    /// <summary>
    /// Notes which app the person is in. Disposing the result brings that app back to the front, if this app came forward in
    /// between and still is. Nothing happens when this app was in front all along. Call both on the UI thread.
    /// </summary>
    IDisposable RememberFront();
}

/// <summary>No signal: tests, and Linux, where no app asks for anything.</summary>
public sealed class NoAttention : IAttention
{
    /// <inheritdoc />
    public Capability Availability { get; } = Capability.No(Localization.CoreText.Get("Attention.None"));

    /// <inheritdoc />
    public IDisposable Ask(IntPtr window) => new Nothing();

    /// <inheritdoc />
    public IDisposable RememberFront() => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }
}
