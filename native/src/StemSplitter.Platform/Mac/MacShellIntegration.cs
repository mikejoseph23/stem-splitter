using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

/// <summary>Reveals files in Finder and opens links with the system <c>open</c> command.</summary>
public sealed class MacShellIntegration : IShellIntegration
{
    private const string OpenTool = "/usr/bin/open";
    private readonly IProcessRunner _runner;

    /// <summary>Uses <paramref name="runner"/> to run <c>open</c>.</summary>
    public MacShellIntegration(IProcessRunner runner) => _runner = runner;

    /// <inheritdoc />
    public Capability Availability => File.Exists(OpenTool)
        ? Capability.Yes
        : Capability.No("The macOS open command was not found.");

    /// <inheritdoc />
    public Task RevealFileAsync(string path, CancellationToken ct = default) =>
        RunOpen(new[] { "-R", path }, ct);

    /// <inheritdoc />
    public Task OpenUrlAsync(Uri url, CancellationToken ct = default) =>
        RunOpen(new[] { url.AbsoluteUri }, ct);

    private async Task RunOpen(IReadOnlyList<string> args, CancellationToken ct)
    {
        var result = await _runner.RunAsync(new ProcessSpec(OpenTool, args), ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"open failed: {result.StandardError.Trim()}");
    }
}
