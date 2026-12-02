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

    public static AppLaunchOptions Parse(IReadOnlyList<string> args) => new(
        args.Contains("--mock"),
        args.Contains("--first-run"),
        args.Contains("--cpu"),
        args.Contains("--simulate-source") || Environment.GetEnvironmentVariable(SimulateEnvironmentVariable) == "1");
}
