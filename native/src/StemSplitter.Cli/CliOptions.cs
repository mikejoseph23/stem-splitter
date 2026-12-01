using StemSplitter.Hosting;

namespace StemSplitter.Cli;

/// <summary>What <see cref="CliApp"/> needs from its surroundings, so a test can supply its own.</summary>
/// <param name="Host">How to build the host: real seams in the app, fakes and a temp folder in a test.</param>
/// <param name="Out">Where results go.</param>
/// <param name="Err">Where errors and progress go.</param>
/// <param name="CurrentDirectory">What a relative path on the command line is relative to; null means the process's.</param>
public sealed record CliOptions(HostOptions Host, TextWriter Out, TextWriter Err, string? CurrentDirectory = null);
