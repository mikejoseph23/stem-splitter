using System.Globalization;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;

namespace StemSplitter.Platform.Linux.Updates;

/// <summary>
/// Installs a verified AppImage update as the app quits (L2): the new file is copied next to the running AppImage, given
/// the old file's permissions, flushed to disk and renamed over it, one atomic step on the same file system. A running
/// AppImage keeps reading its own (now unlinked) file, so this is safe while the app is still up; the next start runs
/// the new version from the same path, so a desktop entry or shortcut keeps working. The app is not relaunched, like
/// Sparkle's install on quit and the Windows MSI.
/// </summary>
public sealed class AppImageInstaller : IInstallerLauncher
{
    /// <summary>The sentence when the program was not started from an AppImage (a dev build, an extracted image).</summary>
    public const string NotAnAppImageReason = "Updates install into the AppImage, and this copy was not started from one.";

    /// <summary>The sentence on Windows, where there is no AppImage.</summary>
    public const string WindowsReason = "Replacing an AppImage needs Linux.";

    private readonly string? _target;
    private readonly Lazy<Capability> _availability;

    /// <summary>The installer for the AppImage this process runs from (<see cref="AppImageEnvironment.AppImagePath"/>).</summary>
    public AppImageInstaller(AppImageEnvironment environment)
    {
        _target = Resolve(environment.AppImagePath);
        _availability = new Lazy<Capability>(Probe);
    }

    /// <summary>The AppImage file an update replaces (links followed), or null.</summary>
    public string? Target => _target;

    /// <inheritdoc />
    public Capability Availability => _availability.Value;

    /// <inheritdoc />
    public string Extension => ".AppImage";

    /// <inheritdoc />
    public void InstallAfterExit(string installerPath, string logPath)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(WindowsReason);
        if (_target is null) throw new InvalidOperationException(NotAnAppImageReason);
        var log = new List<string> { $"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)} replacing {_target} with {installerPath}" };
        try
        {
            Replace(installerPath, _target);
            log.Add("replaced");
        }
        catch (Exception ex)
        {
            log.Add($"failed: {ex.Message}");
            throw;
        }
        finally
        {
            try { File.AppendAllLines(logPath, log); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the log is a courtesy */ }
        }
    }

    /// <summary>
    /// Puts <paramref name="source"/> in place of <paramref name="target"/> atomically: a copy beside the target with the
    /// target's permissions, flushed, then renamed over it. A failure leaves the target as it was and no copy behind.
    /// </summary>
    /// <exception cref="IOException">The copy or the rename failed (the message says which, in a sentence).</exception>
    public static void Replace(string source, string target)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(WindowsReason);
        string folder = Path.GetDirectoryName(target) ?? throw new IOException($"The AppImage path {target} has no folder.");
        string temp = Path.Combine(folder, $".{Path.GetFileName(target)}.update-{Environment.ProcessId}");
        try
        {
            var mode = File.GetUnixFileMode(target);
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                input.CopyTo(output, 1 << 20);
                output.Flush(flushToDisk: true);
            }
            if (new FileInfo(temp).Length != new FileInfo(source).Length)
                throw new IOException("The copy of the update is incomplete.");
            File.SetUnixFileMode(temp, mode);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new IOException($"The AppImage could not be replaced with the update ({ex.Message}).", ex);
        }
    }

    private Capability Probe()
    {
        if (OperatingSystem.IsWindows()) return Capability.No(WindowsReason);
        if (_target is null || !File.Exists(_target)) return Capability.No(NotAnAppImageReason);
        string folder = Path.GetDirectoryName(_target)!;
        string probe = Path.Combine(folder, $".stem-splitter-write-check-{Environment.ProcessId}");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return Capability.Yes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(probe);
            return Capability.No(ReadOnlyReason(folder));
        }
    }

    /// <summary>The sentence for an AppImage in a folder this user cannot write to (such as <c>/opt</c>).</summary>
    public static string ReadOnlyReason(string folder) =>
        $"The AppImage is in a folder you cannot change ({folder}), so it cannot update itself: move it to a folder of your own, such as ~/Applications, or download the new version from the download page.";

    private static string? Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return null;
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Path.GetFullPath(path); }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nothing more to do */ }
    }
}
