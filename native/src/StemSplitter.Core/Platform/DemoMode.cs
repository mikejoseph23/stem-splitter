using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Platform;

/// <summary>
/// The demo mode's fixed parts (screenshots and demos): the switch, the apps its source picker lists, and the app the
/// Debug menu's live demo captures. The host swaps the seams (<c>HostOptions.Demo</c>); the Debug menu (developers,
/// macOS) restarts the app in or out of it.
/// </summary>
public static class DemoMode
{
    /// <summary><c>STEM_DEMO=1</c> starts the app in the demo mode.</summary>
    public const string EnvironmentVariable = "STEM_DEMO";

    /// <summary><c>STEM_DEMO_AUDIO=&lt;file&gt;</c> is the song the demo plays; without it, the most recently used song in the library.</summary>
    public const string AudioEnvironmentVariable = "STEM_DEMO_AUDIO";

    /// <summary>The app the live demo captures.</summary>
    public static CaptureTarget FeaturedApp { get; } = new(CaptureKind.App, "com.google.Chrome", "Google Chrome");

    /// <summary>What the demo's source picker lists.</summary>
    public static IReadOnlyList<CaptureTarget> Targets { get; } =
    [
        FeaturedApp,
        new CaptureTarget(CaptureKind.App, "com.apple.Safari", "Safari"),
        new CaptureTarget(CaptureKind.App, "com.apple.Music", "Music"),
        new CaptureTarget(CaptureKind.System, "system", "System"),
        new CaptureTarget(CaptureKind.InputDevice, "Scarlett 2i2 USB", "Scarlett 2i2 USB"),
    ];
}

/// <summary>The song the demo plays: a file, and its library track when it came from the library.</summary>
/// <param name="Path">The audio file.</param>
/// <param name="TrackId">The library track it is the source of, or null for a file named by <see cref="DemoMode.AudioEnvironmentVariable"/>.</param>
public sealed record DemoSongRef(string Path, string? TrackId);

/// <summary>Finds the demo's song: the file <see cref="DemoMode.AudioEnvironmentVariable"/> names, else the most recently used library song whose original file is still there.</summary>
public sealed class DemoSong
{
    private readonly string? _configured;
    private readonly StemLibrary _library;

    /// <summary>Uses <paramref name="configured"/> when set, else a song from <paramref name="library"/>.</summary>
    public DemoSong(string? configured, StemLibrary library)
    {
        _configured = string.IsNullOrEmpty(configured) ? null : configured;
        _library = library;
    }

    /// <summary>The song, or null when there is none.</summary>
    public DemoSongRef? Find()
    {
        if (_configured is not null) return new DemoSongRef(_configured, null);
        foreach (var track in _library.List())
        {
            if (track.Kind != TrackKind.File) continue;
            var source = _library.SourcePath(track.Id);
            if (File.Exists(source)) return new DemoSongRef(source, track.Id);
        }
        return null;
    }

    /// <summary>The song; throws <see cref="InvalidOperationException"/> with a sentence for the user when there is none.</summary>
    public DemoSongRef Require() => Find() ?? throw new InvalidOperationException(CoreText.Get("Demo.NoSong"));
}
