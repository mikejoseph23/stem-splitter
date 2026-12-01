using StemSplitter.Hosting;

namespace StemSplitter.Cli;

/// <summary>
/// <c>stem-splitter</c>: the command catalog as verbs, plus <c>host</c>. Everything is in <see cref="CliApp"/>, which
/// the tests drive with their own console and host options.
/// </summary>
internal static class Program
{
    private static Task<int> Main(string[] args) =>
        new CliApp(new CliOptions(HostOptions.Production, Console.Out, Console.Error)).RunAsync(args);
}
