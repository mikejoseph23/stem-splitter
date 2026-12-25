using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Live;

/// <summary>What <see cref="LiveSessionRecovery.Run"/> did with the <c>.live-*</c> folders it found.</summary>
/// <param name="Recovered">Track ids of the folders finalized as kept sessions.</param>
/// <param name="Deleted">Folder names removed (too little audio, no recovery notes, or already finalized).</param>
/// <param name="Failed">Folder names left alone because recovering them failed; the next start tries again.</param>
/// <param name="Skipped">Folder names left alone because a live session (in another process) still holds them.</param>
public sealed record LiveRecoveryResult(IReadOnlyList<string> Recovered, IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed, IReadOnlyList<string>? Skipped = null)
{
    /// <summary>Nothing was found.</summary>
    public static LiveRecoveryResult None { get; } = new([], [], []);
}

/// <summary>
/// Cleans up after a crash during a kept live session. A session that keeps its stems writes a growing
/// <c>.live-&lt;id&gt;</c> folder in the library root and removes it when it stops. One a crash left behind is finalized
/// as a kept track when it holds at least <see cref="MinimumSeconds"/> of audio that was both captured and separated, and
/// is deleted otherwise (a session with no recovery notes, or too short to be worth keeping, is removed). Both libraries
/// already ignore these folders; this only gives the disk space back.
/// </summary>
/// <remarks>
/// Run it once at startup, by the one process that owns the library root (the app or the headless host). It runs in the
/// background, so a capture can start before it has looked: every folder this process creates is <see cref="Claim"/>ed
/// first, and the pass leaves claimed folders alone (on a slow machine it once removed a running session's folder). A
/// session in another process (the app, the CLI host and the MCP server can run at once) is known by the folder's
/// <c>writer.lock</c>, see <see cref="LiveFolderLock"/>: the pass leaves a folder whose lock is live alone, and removes
/// one whose lock is stale or whose holder's process is gone.
/// </remarks>
public sealed class LiveSessionRecovery
{
    /// <summary>The least audio a crashed session needs to be kept: one chunk.</summary>
    public const double DefaultMinimumSeconds = 10;

    private readonly StemLibrary _library;
    private readonly ILogger _log;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _claimed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Builds the recovery over <paramref name="library"/>.</summary>
    public LiveSessionRecovery(StemLibrary library, ILogger<LiveSessionRecovery>? logger = null)
    {
        _library = library;
        _log = logger ?? NullLogger<LiveSessionRecovery>.Instance;
    }

    /// <summary>The audio a folder needs to be kept, in seconds.</summary>
    public double MinimumSeconds { get; init; } = DefaultMinimumSeconds;

    /// <summary>
    /// Marks the folder <paramref name="folderName"/> (a name, not a path) as belonging to a session of this process, so
    /// <see cref="Run"/> never touches it. Call it before the folder is created.
    /// </summary>
    public void Claim(string folderName) => _claimed[folderName] = true;

    /// <summary>Recovers or deletes every <c>.live-*</c> folder in the library root that no session of this process owns.</summary>
    public LiveRecoveryResult Run()
    {
        string[] folders;
        try
        {
            if (_library.Access != LibraryAccess.ReadWrite || !Directory.Exists(_library.SongsRoot)) return LiveRecoveryResult.None;
            folders = Directory.GetDirectories(_library.SongsRoot, LiveSessionFolder.Prefix + "*");
        }
        catch (IOException ex)
        {
            _log.LogWarning(ex, "the library folder could not be searched for unfinished live sessions");
            return LiveRecoveryResult.None;
        }
        if (folders.Length == 0) return LiveRecoveryResult.None;
        Array.Sort(folders, StringComparer.Ordinal);

        var recovered = new List<string>();
        var deleted = new List<string>();
        var failed = new List<string>();
        var skipped = new List<string>();
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(folder);
            if (_claimed.ContainsKey(name)) continue;
            if (LiveFolderLock.IsLive(folder))
            {
                _log.LogInformation("leaving {Folder}: a live session still holds it", name);
                skipped.Add(name);
                continue;
            }
            try
            {
                switch (RecoverOne(folder, out string? trackId))
                {
                    case Outcome.Recovered: recovered.Add(trackId!); break;
                    case Outcome.Deleted: deleted.Add(name); break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                _log.LogWarning(ex, "the unfinished live session {Folder} could not be recovered; it stays for the next start", name);
                failed.Add(name);
            }
        }
        _log.LogInformation("unfinished live sessions: {Recovered} recovered, {Deleted} deleted, {Failed} left, {Skipped} in use", recovered.Count, deleted.Count, failed.Count, skipped.Count);
        return new LiveRecoveryResult(recovered, deleted, failed, skipped);
    }

    private enum Outcome { Recovered, Deleted }

    private Outcome RecoverOne(string folder, out string? trackId)
    {
        trackId = null;
        var reopened = LiveSessionFolder.Reopen(folder, out var meta);
        if (reopened is null)
        {
            _log.LogInformation("removing {Folder}: it has no recovery notes", Path.GetFileName(folder));
            LibraryIo.Discard(_library.SongsRoot, folder, Path.GetFileName(folder)[LiveSessionFolder.Prefix.Length..]);
            return Outcome.Deleted;
        }

        using (reopened)
        {
            double seconds = (double)reopened.StemFrames / reopened.SampleRate;
            if (seconds < MinimumSeconds)
            {
                _log.LogInformation("removing {Folder}: only {Seconds:0.0} s of finished audio", Path.GetFileName(folder), seconds);
                reopened.Delete();
                return Outcome.Deleted;
            }

            // A crash in the middle of finalizing left a half-written track under the same id. A plain folder starts it
            // again; in a format 3 library it is a song like any other, perhaps with parts by now, so it is finished.
            var existing = _library.TryInfo(reopened.TrackId);
            if (existing is { Complete: true })
            {
                _log.LogInformation("removing {Folder}: the session was already finalized", Path.GetFileName(folder));
                reopened.Delete();
                return Outcome.Deleted;
            }
            if (existing is not null && (_library.Options.Layout == LibraryLayout.Plain || existing.NumSamples != reopened.StemFrames)) _library.Delete(reopened.TrackId);

            var info = reopened.Finalize(_library, meta!.Title + " (recovered)", meta.Model, meta.Sources);
            if (info is null)
            {
                reopened.Delete();
                return Outcome.Deleted;
            }
            _log.LogInformation("recovered a live session as {Track}, {Seconds:0.0} s", info.Id, seconds);
            trackId = info.Id;
            return Outcome.Recovered;
        }
    }
}
