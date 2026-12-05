namespace StemSplitter.Core.Platform;

/// <summary>Starts the app again once this copy has quit (the Debug menu's switch in and out of the demo mode).</summary>
public interface IAppRelauncher
{
    /// <summary>Whether this build can start itself again.</summary>
    Capability Supported { get; }

    /// <summary>
    /// Arranges for a new copy of the app to start as soon as this process has exited, with the <c>STEM_*</c> environment
    /// this copy has, changed by <paramref name="changes"/> (a null value removes a variable). The caller quits the app next.
    /// </summary>
    void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes);
}
