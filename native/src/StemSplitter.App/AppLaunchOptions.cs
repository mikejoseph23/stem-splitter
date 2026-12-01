namespace StemSplitter.App;

/// <summary>Command-line switches for the app: <c>--mock</c> runs the screens on pretend data, <c>--first-run</c>
/// also shows the first-run sheet, <c>--cpu</c> starts the mock on the CPU tier.</summary>
public sealed record AppLaunchOptions(bool Mock, bool FirstRun, bool CpuTier)
{
    public static AppLaunchOptions Parse(IReadOnlyList<string> args) => new(
        args.Contains("--mock"),
        args.Contains("--first-run"),
        args.Contains("--cpu"));
}
