using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Updates;

/// <summary>
/// Checks a downloaded installer's signature before it may run (Windows: Authenticode, with the signer's name pinned).
/// The feed's SHA-256 proves the file is the one the feed named; this proves the publisher made it.
/// </summary>
public interface IInstallerTrust
{
    /// <summary>Whether this OS can check installer signatures, and if not, why.</summary>
    Capability Availability { get; }

    /// <summary>
    /// Null when <paramref name="installerPath"/> carries a valid signature whose signer is <paramref name="publisher"/>;
    /// otherwise one sentence saying why it is not trusted.
    /// </summary>
    string? Check(string installerPath, string publisher);

    /// <summary>
    /// The check <see cref="FeedUpdates"/> makes: as <see cref="Check(string, string)"/>, given the feed's entry for the
    /// download, for a scheme whose signature travels in the feed rather than inside the file (Linux: Ed25519 over the
    /// AppImage, <see cref="UpdateFeedItem.Signature"/>). Authenticode needs nothing from the feed, so by default this is
    /// the two-argument check.
    /// </summary>
    string? Check(string installerPath, string publisher, UpdateFeedItem release) => Check(installerPath, publisher);
}

/// <summary>
/// Installs a downloaded update as the app quits (Windows: <c>msiexec</c> once this process has exited, per user, no
/// prompts; Linux: the AppImage file replaced in place, which a running AppImage allows).
/// </summary>
public interface IInstallerLauncher
{
    /// <summary>Whether this OS can run the installer, and if not, why.</summary>
    Capability Availability { get; }

    /// <summary>The installer's file extension, with the dot (<c>.msi</c>, <c>.AppImage</c>).</summary>
    string Extension { get; }

    /// <summary>
    /// Installs <paramref name="installerPath"/> as the app quits, writing a log to <paramref name="logPath"/>. Windows
    /// starts a detached helper that waits for this process to exit and returns at once; Linux replaces the AppImage
    /// before returning. Throws when the install cannot start.
    /// </summary>
    void InstallAfterExit(string installerPath, string logPath);
}
