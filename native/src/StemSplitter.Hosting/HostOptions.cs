using StemSplitter.Core.Engine;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting;

/// <summary>How to build the host. The app, the CLI, the headless host and the tests all start from here.</summary>
public sealed record HostOptions
{
    /// <summary>
    /// Swap every real seam for a fake: <see cref="FakeAudioEngine"/>, a <see cref="ManualClock"/>,
    /// <see cref="FakeWindowModel"/>, and capture, permissions and shell integration that report they are unavailable.
    /// No audio device, no permission prompt, no network.
    /// </summary>
    public bool UseFakes { get; init; }

    /// <summary>
    /// With <see cref="UseFakes"/>: no model can be loaded (the fake engine reports it is not installed), so tests can
    /// check what a host does before the first model install. Ignored without <see cref="UseFakes"/>.
    /// </summary>
    public bool FakeModelMissing { get; init; }

    /// <summary>
    /// With <see cref="UseFakes"/>: register a scriptable <see cref="FakeCaptureProvider"/> (resolve it from the host to
    /// set its targets, permissions and audio) instead of one that reports capture is switched off. Ignored without
    /// <see cref="UseFakes"/>.
    /// </summary>
    public bool FakeCaptureSources { get; init; }

    /// <summary>
    /// Without <see cref="UseFakes"/>: swap only the audio device for a <see cref="FakeAudioEngine"/> on a
    /// <see cref="ManualClock"/> (resolve both from the host to drive it), and keep every other seam real: the real
    /// model, ffmpeg and library. For slow tests that need the real engine but no speaker. Ignored with <see cref="UseFakes"/>.
    /// </summary>
    public bool FakeAudioDevice { get; init; }

    /// <summary>
    /// Without <see cref="UseFakes"/>: register the ONNX engine on every OS, not only on Windows. For tests that run its CPU
    /// provider on a Mac (the test project adds a native ONNX Runtime; the app does not ship one there). Ignored with
    /// <see cref="UseFakes"/>.
    /// </summary>
    public bool OnnxEngineOnEveryOS { get; init; }

    /// <summary>
    /// Without <see cref="UseFakes"/>: the demo mode, for screenshots and demos. The audio device is a silent
    /// <see cref="FakeAudioEngine"/> on real time (playback, positions and meters behave as if playing, and nothing
    /// sounds), the source picker lists <see cref="DemoMode.Targets"/>, whose capture streams the demo song in real time, and every
    /// permission reports granted without a prompt. The model, library and ffmpeg stay real. Ignored with <see cref="UseFakes"/>.
    /// </summary>
    public bool Demo { get; init; }

    /// <summary>With <see cref="Demo"/>: the song the demo plays; null for the most recently used song in the library.</summary>
    public string? DemoAudio { get; init; }

    /// <summary>
    /// These options with the demo mode switched on when <paramref name="env"/> has <c>STEM_DEMO=1</c> (the song from
    /// <c>STEM_DEMO_AUDIO</c>), and unchanged otherwise. The app reads it once at launch.
    /// </summary>
    public HostOptions WithDemoFrom(Func<string, string?> env) =>
        env(DemoMode.EnvironmentVariable) == "1" ? this with { Demo = true, DemoAudio = env(DemoMode.AudioEnvironmentVariable) } : this;

    /// <summary>Overrides the OS detection (tests of the per-OS choices).</summary>
    public PlatformKind? Platform { get; init; }

    /// <summary>Library root, overriding <c>STEM_CACHE_DIR</c> and the OS default.</summary>
    public string? LibraryRoot { get; init; }

    /// <summary>
    /// The heads that move the songs of older versions into the shared library: the window app and the headless host. Only one
    /// of them runs at a time, and it stays open. Still nothing moves unless <see cref="BuildSettings.MayMoveSongs"/> agrees and
    /// the person has turned sharing on (<see cref="StemSplitter.Core.Library.LibrarySharing"/>).
    /// </summary>
    public bool MovesSongs { get; init; }

    /// <summary>Tests: stands for the whole environment (home folder and variables) the paths are made from.</summary>
    internal StemSplitter.Platform.AppPathsEnvironment? Environment { get; init; }

    /// <summary>A format 3 library, as <c>STEM_LIBRARY_DIR</c> names it. Leave <see cref="LibraryRoot"/> null with it.</summary>
    public string? SharedLibraryRoot { get; init; }

    /// <summary>Data root, overriding <c>STEM_DATA_DIR</c> and the OS default.</summary>
    public string? DataRoot { get; init; }

    /// <summary>Recordings folder, overriding the OS default (<c>~/Music/Stem Splitter/</c>). Tests always set it.</summary>
    public string? RecordingsRoot { get; init; }

    /// <summary>
    /// The app head: register this OS's updater (Sparkle on macOS), which runs inside the app's UI loop and is started by
    /// <see cref="AppHost.StartWithUi"/>. Every other head (CLI, MCP, the headless host) and every host built with
    /// <see cref="UseFakes"/> gets <c>NoUpdates("Updates come through the app.")</c>.
    /// </summary>
    public bool AppUpdates { get; init; }

    /// <summary>
    /// The app head: serve the local API to Play Music Online (<c>docs/local-api.md</c>) and take <c>stem-splitter://</c>
    /// links from other copies of the program. Every other head goes without, and so does a host built with <see cref="UseFakes"/>.
    /// </summary>
    public bool LocalApi { get; init; }

    /// <summary>The app head: keep a log in <c>app.log</c> in the logs folder (<see cref="StemSplitter.Core.Diagnostics.LogFile"/>).</summary>
    public bool KeepsLog { get; init; }

    /// <summary>Tests: serve the local API over this instead of the system's own transport.</summary>
    internal ILocalApiTransport? LocalApiTransport { get; init; }

    /// <summary>With <see cref="UseFakes"/>: what stands for restarting the app; null for one that says it can't.</summary>
    internal IAppRelauncher? Relauncher { get; init; }

    /// <summary>
    /// Makes what shows the approval question of the local API. The window app sets it; without it nothing can be shown and
    /// every app is told no.
    /// </summary>
    public Func<IServiceProvider, IApprovalPrompt>? ApprovalPrompt { get; init; }

    /// <summary>Real seams for this OS, paths from the environment (the CLI, MCP and the headless host).</summary>
    public static HostOptions Production { get; } = new();

    /// <summary>The desktop app: <see cref="Production"/> plus the platform's updater, the local API, the move of older songs and the log file.</summary>
    public static HostOptions App { get; } = new() { AppUpdates = true, LocalApi = true, MovesSongs = true, KeepsLog = true };

    /// <summary>
    /// A host for tests: fakes for every seam that touches the OS, and library and data roots under
    /// <paramref name="tempDir"/>. The real library is never touched.
    /// </summary>
    public static HostOptions ForTests(string tempDir) => new()
    {
        UseFakes = true,
        LibraryRoot = Path.Combine(tempDir, "library"),
        DataRoot = Path.Combine(tempDir, "data"),
        RecordingsRoot = Path.Combine(tempDir, "recordings"),
    };
}
