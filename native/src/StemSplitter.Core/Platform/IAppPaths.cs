namespace StemSplitter.Core.Platform;

/// <summary>
/// Where things live on disk. Every path in the app comes from here. The environment variables
/// <c>STEM_CACHE_DIR</c> (a plain folder of songs), else <c>STEM_LIBRARY_DIR</c> (a format 3 library), and <c>STEM_DATA_DIR</c>
/// (settings, models, logs, socket) override the per-OS defaults; tests always set the first and the last to temp folders.
/// <c>STEM_RECORDINGS_DIR</c> overrides the recordings folder; when only <c>STEM_DATA_DIR</c> is set, recordings go under it.
/// </summary>
public interface IAppPaths
{
    /// <summary>
    /// The library folder this run uses, shared with the web version and Play Music Online. Asking for the first time may look
    /// at the disk (<see cref="Library.LibraryPlace"/>); it never changes afterwards.
    /// </summary>
    string LibraryRoot { get; }

    /// <summary>
    /// True when that folder is a format 3 library, false when it is a plain folder of songs: <c>STEM_CACHE_DIR</c>, or the
    /// folder of versions up to 2.1.1 while its songs are not moved.
    /// </summary>
    bool LibraryIsShared => false;

    /// <summary>Where other apps look for this one (<see cref="Library.LibraryPlace.SharedRoot"/>), shared or not; null means that there is no local API.</summary>
    string? SharedLibraryRoot => LibraryIsShared ? LibraryRoot : null;

    /// <summary>
    /// True when the songs are shared, or a variable named a shared library. False: the shared library's folder is another
    /// app's, and nothing may be made there.
    /// </summary>
    bool SharingIsOn => LibraryIsShared;

    /// <summary>Settings, models, logs and the control socket live under here.</summary>
    string DataRoot { get; }

    /// <summary>Installed model files: <c>&lt;data&gt;/models/&lt;id&gt;/</c>; the manifest is <c>manifest.json</c> in this folder.</summary>
    string ModelsRoot { get; }

    /// <summary>Log files.</summary>
    string LogsRoot { get; }

    /// <summary>The settings file.</summary>
    string SettingsFile { get; }

    /// <summary>
    /// The control endpoint: a Unix socket path on macOS and Linux (with the short-path fallback), a named-pipe name
    /// on Windows.
    /// </summary>
    string ControlEndpoint { get; }

    /// <summary>Where recordings of a live session or of the mixed result are written by default.</summary>
    string RecordingsRoot { get; }
}
