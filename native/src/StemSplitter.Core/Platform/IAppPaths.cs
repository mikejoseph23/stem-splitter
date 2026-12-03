namespace StemSplitter.Core.Platform;

/// <summary>
/// Where things live on disk. Every path in the app comes from here. The environment variables
/// <c>STEM_CACHE_DIR</c> (library root, shared with the Python version) and <c>STEM_DATA_DIR</c>
/// (settings, models, logs, socket) override the per-OS defaults; tests always set both to temp folders.
/// <c>STEM_RECORDINGS_DIR</c> overrides the recordings folder; when only <c>STEM_DATA_DIR</c> is set, recordings go under it.
/// </summary>
public interface IAppPaths
{
    /// <summary>The library root, shared with the web version.</summary>
    string LibraryRoot { get; }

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
