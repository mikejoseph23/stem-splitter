namespace StemSplitter.Core.Platform;

/// <summary>Starts the app again once this copy has quit: to move the songs after sharing was turned on, and for the Debug menu's demo mode.</summary>
public interface IAppRelauncher
{
    /// <summary>Whether this build can start itself again.</summary>
    Capability Supported { get; }

    /// <summary>
    /// Arranges for a new copy of the app to start as soon as this process has exited, with the <c>STEM_*</c> environment
    /// this copy has, changed by <paramref name="changes"/> (a null value removes a variable). The caller quits the app next.
    /// </summary>
    /// <param name="changes">Variables to set or remove.</param>
    /// <param name="behind">The new window opens behind the app the person is in.</param>
    void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false);
}
