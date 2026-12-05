using StemSplitter.Core.Engine;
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

    /// <summary>The environment variable that switches the demo mode on: <c>STEM_DEMO=1</c>.</summary>
    public const string DemoEnvironmentVariable = "STEM_DEMO";

    /// <summary>The environment variable naming the song the demo's capture sources play: <c>STEM_DEMO_AUDIO=&lt;file&gt;</c>.</summary>
    public const string DemoAudioEnvironmentVariable = "STEM_DEMO_AUDIO";

    /// <summary>
    /// Without <see cref="UseFakes"/>: the demo mode, for screenshots and demos. The audio device is a silent
    /// <see cref="FakeAudioEngine"/> on real time (playback, positions and meters behave as if playing, and nothing
    /// sounds), the source picker lists a few apps whose capture streams <see cref="DemoAudio"/> in real time, and every
    /// permission reports granted without a prompt. The model, library and ffmpeg stay real. Ignored with <see cref="UseFakes"/>.
    /// </summary>
    public bool Demo { get; init; }

    /// <summary>With <see cref="Demo"/>: the song the demo's capture sources play.</summary>
    public string? DemoAudio { get; init; }

    /// <summary>
    /// These options with the demo mode switched on when <paramref name="env"/> has <c>STEM_DEMO=1</c> (the song from
    /// <c>STEM_DEMO_AUDIO</c>), and unchanged otherwise. The app reads it once at launch.
    /// </summary>
    public HostOptions WithDemoFrom(Func<string, string?> env) =>
        env(DemoEnvironmentVariable) == "1" ? this with { Demo = true, DemoAudio = env(DemoAudioEnvironmentVariable) } : this;

    /// <summary>Overrides the OS detection (tests of the per-OS choices).</summary>
    public PlatformKind? Platform { get; init; }

    /// <summary>Library root, overriding <c>STEM_CACHE_DIR</c> and the OS default.</summary>
    public string? LibraryRoot { get; init; }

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

    /// <summary>Real seams for this OS, paths from the environment (the CLI, MCP and the headless host).</summary>
    public static HostOptions Production { get; } = new();

    /// <summary>The desktop app: <see cref="Production"/> plus the platform's updater.</summary>
    public static HostOptions App { get; } = new() { AppUpdates = true };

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
