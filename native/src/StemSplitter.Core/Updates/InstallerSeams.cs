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
}

/// <summary>Runs a downloaded installer once this process has exited (Windows: <c>msiexec</c>, per user, no prompts).</summary>
public interface IInstallerLauncher
{
    /// <summary>Whether this OS can run the installer, and if not, why.</summary>
    Capability Availability { get; }

    /// <summary>The installer's file extension, with the dot (<c>.msi</c>).</summary>
    string Extension { get; }

    /// <summary>
    /// Starts a detached helper that waits for this process to exit, then installs <paramref name="installerPath"/>,
    /// writing the installer's log to <paramref name="logPath"/>. Returns at once. Throws when the helper cannot start.
    /// </summary>
    void InstallAfterExit(string installerPath, string logPath);
}
