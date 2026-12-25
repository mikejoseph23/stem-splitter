using StemSplitter.Core.LocalApi;

namespace StemSplitter.Core.Platform;

/// <summary>
/// Brings a link to the copy of the app that is already running. macOS does that itself; Windows starts the program
/// again for every link, so the second copy hands it over and ends.
/// </summary>
public interface IAppLinkRelay
{
    /// <summary>Called by a copy started for a link. True when a running copy has it, so this one should end without a window.</summary>
    bool HandOver(AppLink link);

    /// <summary>Called by the copy that stays: from now on links reach <paramref name="opened"/>, on a background thread.</summary>
    IDisposable Receive(Action<AppLink> opened);
}

/// <summary>For systems that deliver links to the running app, and those with no link type.</summary>
public sealed class NoAppLinkRelay : IAppLinkRelay
{
    /// <inheritdoc />
    public bool HandOver(AppLink link) => false;

    /// <inheritdoc />
    public IDisposable Receive(Action<AppLink> opened) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }
}
