using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>Where sharing the songs with Play Music Online stands in this run.</summary>
public enum SharingState
{
    /// <summary>This system has no Play Music Online, so there is nothing to turn on.</summary>
    Unsupported,

    /// <summary>A variable named the song folder; the person has no say in it here.</summary>
    FolderNamed,

    /// <summary>Off: the shared folder is left alone.</summary>
    Off,

    /// <summary>Turned on, but this run still uses the older folder. The next start moves the songs.</summary>
    TurnedOn,

    /// <summary>On, and this run uses the shared folder, unless the songs don't fit there.</summary>
    On,
}

/// <summary>Sharing can't be turned on now. The message is a sentence for the person; nothing was changed.</summary>
public sealed class SharingRefusedException : InvalidOperationException
{
    /// <summary>Refuses with a sentence.</summary>
    public SharingRefusedException(string code, string message, Exception? inner = null) : base(message, inner) => Code = code;

    /// <summary>There isn't enough free space.</summary>
    public const string DiskFull = "disk_full";

    /// <summary>The folder can't be written.</summary>
    public const string NoAccess = "no_access";

    /// <summary>A newer app has updated the folder.</summary>
    public const string NewerFormat = "newer_format";

    /// <summary><c>library.json</c> can't be read.</summary>
    public const string Damaged = "damaged";

    /// <summary>Not on this system, not in this build, or not with this folder.</summary>
    public const string NotHere = "not_here";

    /// <summary>One of the words above, for programs.</summary>
    public string Code { get; }
}

/// <summary>
/// Turns sharing on: the one place that makes the shared folder while sharing is off, and only when the person said so
/// (<c>docs/library-format.md</c>, "Sharing"). It moves nothing itself. The folder in use is fixed for a whole run, so the
/// next start uses the shared one and moves the songs (<see cref="LibraryMover"/>).
/// </summary>
public sealed class LibrarySharing
{
    private readonly LibraryPlace _place;
    private readonly string _older;
    private readonly bool _hasOtherApp;
    private readonly bool _allowed;
    private readonly ILibraryFiles _files;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private volatile bool _turnedOn;

    /// <param name="place">What this run decided.</param>
    /// <param name="hasOtherApp">Play Music Online exists on this system.</param>
    /// <param name="allowed">This build may move the person's songs: a release, or a build from source that was told to.</param>
    /// <param name="files">The file operations of this system.</param>
    /// <param name="logger">The log.</param>
    public LibrarySharing(LibraryPlace place, bool hasOtherApp, bool allowed, ILibraryFiles? files = null, ILogger<LibrarySharing>? logger = null)
    {
        _place = place;
        // Off always means the older folder is the one in use; on, it is the other one unless it is in use.
        _older = place.IsShared ? place.OtherSongs ?? "" : place.Root;
        _hasOtherApp = hasOtherApp;
        _allowed = allowed;
        _files = files ?? new PortableLibraryFiles();
        _log = logger ?? NullLogger<LibrarySharing>.Instance;
    }

    /// <summary>Where it stands. Decided at the start and by <see cref="TurnOn"/>; reads nothing from the disk.</summary>
    public SharingState State =>
        !_hasOtherApp ? SharingState.Unsupported
        : _place.Usual is null ? SharingState.FolderNamed
        : _place.Sharing ? SharingState.On
        : _turnedOn ? SharingState.TurnedOn
        : SharingState.Off;

    /// <summary>The folder the songs are in, or would be in once sharing is on.</summary>
    public string Folder => _place.Usual ?? _place.Root;

    /// <summary>The folder this run uses. Not <see cref="Folder"/> while songs don't fit on the shared folder's drive.</summary>
    public string InUse => _place.Root;

    /// <summary>Saying yes would turn sharing on. False in a build from source that may not move songs.</summary>
    public bool CanTurnOn => State == SharingState.Off && _allowed;

    /// <summary>Sharing was turned on in this run. The flag says whether that was by allowing another app. Raised on the thread that did it.</summary>
    public event Action<bool>? TurnedOn;

    /// <summary>Allowing another app should have turned sharing on and could not; the sentence says why.</summary>
    public event Action<string>? Refused;

    /// <summary>The songs that would move and their size. Reads the older folder.</summary>
    public (int Songs, long Bytes) ToMove() => State == SharingState.Off ? LibraryPlace.ToMove(_older) : (0, 0);

    /// <summary>Checks everything that has to be right before sharing can be turned on. Leaves nothing behind.</summary>
    /// <exception cref="SharingRefusedException">It can't be turned on; the sentence says why.</exception>
    public void Check()
    {
        switch (State)
        {
            case SharingState.Unsupported: throw new SharingRefusedException(SharingRefusedException.NotHere, CoreText.Get("Sharing.NoOtherApp"));
            case SharingState.FolderNamed: throw new SharingRefusedException(SharingRefusedException.NotHere, CoreText.Get("Sharing.FolderNamed"));
            case SharingState.On or SharingState.TurnedOn: return;
        }
        if (!_allowed) throw new SharingRefusedException(SharingRefusedException.NotHere, CoreText.Get("Sharing.SourceBuild"));

        switch (StemLibrary.AccessOf(Folder)) // never opened as a library while sharing is off: that would clean up in it
        {
            case LibraryAccess.ReadOnly or LibraryAccess.TooNew: throw new SharingRefusedException(SharingRefusedException.NewerFormat, CoreText.Get("Sharing.Newer"));
            case LibraryAccess.Unreadable:
                string file = Path.Combine(Folder, LibraryFormat.LibraryFile);
                throw new SharingRefusedException(SharingRefusedException.Damaged, CoreText.Format("Library.Unreadable", file));
        }
        try
        {
            string probe = Path.Combine(LibraryPlace.NearestFolder(Folder), ".probe-" + LibraryIo.RandomHex(12));
            Directory.CreateDirectory(probe);
            LibraryIo.Retry(() => Directory.Delete(probe));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NoAccess(e); }
        if (LibraryPlace.MissingBytes(Folder, _older, _files) is { } missing)
            throw new SharingRefusedException(SharingRefusedException.DiskFull, CoreText.Format(OperatingSystem.IsMacOS() ? "Sharing.NoSpace" : "Sharing.NoSpaceWindows", LibraryPlace.Gigabytes(missing)));
    }

    /// <summary>
    /// Why sharing is off, for another app: what <see cref="Check"/> finds right now, the same as Settings says, or <c>off</c>
    /// when nothing stands in the way except that nobody turned it on (or nothing the other app has words for).
    /// </summary>
    public string WhyOff()
    {
        try { Check(); }
        catch (SharingRefusedException e) when (e.Code is SharingRefusedException.DiskFull or SharingRefusedException.NoAccess or SharingRefusedException.NewerFormat) { return e.Code; }
        catch (SharingRefusedException) { }
        return "off";
    }

    /// <summary>
    /// The person said yes. Checks again, makes the folder with its two files, and writes <c>sharing-on</c> last: from then
    /// on it is decided, whatever happens to this program. Does nothing when sharing is on already.
    /// </summary>
    /// <param name="byAllowing">The yes was given to another app's question.</param>
    /// <exception cref="SharingRefusedException">It can't be turned on; sharing stays off and every song is where it was.</exception>
    public void TurnOn(bool byAllowing = false)
    {
        lock (_gate)
        {
            Check();
            if (State != SharingState.Off) return;
            try
            {
                StemLibrary.CreateLibraryFiles(Folder);
                if (StemLibrary.AccessOf(Folder) != LibraryAccess.ReadWrite) throw new IOException("library.json is not there");
                Mark(Folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NoAccess(e); }
            _turnedOn = true;
        }
        _log.LogInformation("sharing was turned on; the songs move at the next start");
        TurnedOn?.Invoke(byAllowing);
    }

    /// <summary><see cref="TurnOn"/> after another app was allowed: there is no one to throw at, so a refusal is told to the window.</summary>
    public void TurnOnByAllowing()
    {
        try { TurnOn(byAllowing: true); }
        catch (SharingRefusedException e)
        {
            _log.LogWarning(e, "an app was allowed, but sharing could not be turned on");
            Refused?.Invoke(e.Message);
        }
    }

    /// <summary>
    /// Puts <c>sharing-on</c> back where sharing is on without it: a file somebody lost, or a library a variable named. For the
    /// programs that stay open, at their start, and never by a build that may not move songs. Never makes the folder of a library whose sharing is off.
    /// </summary>
    public void Restore()
    {
        bool named = _place.Usual is null;
        if (named ? !_place.IsShared : !_place.Sharing || !_allowed) return;
        if (File.Exists(Path.Combine(Folder, LibraryFormat.SharingFile))) return;
        try
        {
            if (named && StemLibrary.AccessOf(Folder) is null) StemLibrary.CreateLibraryFiles(Folder);
            if (StemLibrary.AccessOf(Folder) == LibraryAccess.ReadWrite) Mark(Folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogWarning(e, "sharing-on could not be put back"); }
    }

    private static SharingRefusedException NoAccess(Exception e) => new(SharingRefusedException.NoAccess, CoreText.Get("Sharing.NoAccess"), e);

    /// <summary>Writes the empty file that decides it, and makes sure it is there.</summary>
    private static void Mark(string folder)
    {
        using var file = new FileStream(Path.Combine(folder, LibraryFormat.SharingFile), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        file.Flush(flushToDisk: true);
    }
}
