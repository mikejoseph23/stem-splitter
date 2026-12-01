using StemSplitter.Hosting;

namespace StemSplitter.Cli;

/// <summary>
/// <c>stem-splitter</c>. The scaffold only proves the head builds the host; M11 adds the command-line parser, the
/// verbs generated from the command catalog, remote control, <c>mcp</c> and <c>host</c>.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        await using var host = StemSplitterHost.Create(HostOptions.Production);
        Console.WriteLine("stem-splitter 0.3.0 (scaffold: no commands yet)");
        return args.Length == 0 ? 0 : 2;
    }
}
