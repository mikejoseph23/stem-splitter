using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;

namespace StemSplitter.App;

/// <summary>
/// Command-line switches for the app: <c>--mock</c> runs the screens on pretend data, <c>--first-run</c> also shows the
/// first-run sheet, <c>--cpu</c> starts the mock on the CPU tier, and <c>--simulate-source</c> (or the environment
/// variable <c>STEM_SIMULATE_SOURCE=1</c>) adds a test-only row to the source picker that plays a file in as if it were
/// being captured. A normal launch shows none of these.
/// </summary>
public sealed record AppLaunchOptions(bool Mock, bool FirstRun, bool CpuTier, bool SimulateSource = false)
{
    /// <summary>The environment variable that switches the simulated source on without a command-line switch (<c>open --env</c>).</summary>
    public const string SimulateEnvironmentVariable = "STEM_SIMULATE_SOURCE";

    /// <summary>
    /// Testing only: <c>STEM_SHOW=settings</c>, <c>settings-songs</c>, <c>picker</c>, <c>library</c>, <c>library-review</c> or <c>guide</c> (with <c>STEM_SHOW_FILE</c>) opens that sheet or drawer once the window
    /// is ready, so a screenshot of it needs no clicking (<c>open -n --env STEM_SHOW=picker …</c>).
    /// </summary>
    public const string ShowEnvironmentVariable = "STEM_SHOW";

    /// <summary>What <see cref="ShowEnvironmentVariable"/> asks to open, or null.</summary>
    public string? Show { get; init; }

    /// <summary>The window opens without coming to the front: the app restarted itself while the person was in another one.</summary>
    public bool Behind { get; init; }

    /// <summary>The <c>stem-splitter://</c> link Windows started the app with, or null. (macOS delivers links as events.)</summary>
    public AppLink? Link { get; init; }

    /// <summary>Reads the switches. Behind a link nothing else counts: any web page can write what follows it.</summary>
    public static AppLaunchOptions Parse(IReadOnlyList<string> args) =>
        AppLinks.FromArguments(args) is { } link ? ParseSwitches([]) with { Link = link } : ParseSwitches(args);

    private static AppLaunchOptions ParseSwitches(IReadOnlyList<string> args) => new(
        args.Contains("--mock"),
        args.Contains("--first-run"),
        args.Contains("--cpu"),
        args.Contains("--simulate-source") || Environment.GetEnvironmentVariable(SimulateEnvironmentVariable) == "1")
    {
        Behind = args.Contains(AppRestart.BehindSwitch),
        Show = Environment.GetEnvironmentVariable(ShowEnvironmentVariable) is { Length: > 0 } show ? show : null,
    };
}
