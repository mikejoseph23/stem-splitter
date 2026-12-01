#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac;

namespace StemSplitter.Platform.Tests;

public class MacShellIntegrationTests
{
    private sealed class RecordingRunner : IProcessRunner
    {
        public List<ProcessSpec> Specs { get; } = new();

        public int ExitCode { get; set; }

        public string Stderr { get; set; } = "";

        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
        {
            Specs.Add(spec);
            return Task.FromResult(new ProcessResult(ExitCode, "", Stderr));
        }

        public IRunningProcess Start(ProcessSpec spec) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Reveal_asks_the_open_command_to_select_the_file_in_Finder_without_a_shell()
    {
        var runner = new RecordingRunner();
        await new MacShellIntegration(runner).RevealFileAsync("/Users/me/My Music/song one.wav");

        var spec = Assert.Single(runner.Specs);
        Assert.Equal("/usr/bin/open", spec.FileName);
        Assert.Equal(new[] { "-R", "/Users/me/My Music/song one.wav" }, spec.Arguments); // one argument, spaces and all
    }

    [Fact]
    public async Task Opening_a_link_passes_the_absolute_URL()
    {
        var runner = new RecordingRunner();
        await new MacShellIntegration(runner).OpenUrlAsync(new Uri("https://example.com/a b"));
        Assert.Equal(new[] { "https://example.com/a%20b" }, Assert.Single(runner.Specs).Arguments);
    }

    [Fact]
    public async Task A_failing_open_command_says_what_it_printed()
    {
        var runner = new RecordingRunner { ExitCode = 1, Stderr = "The file /x does not exist.\n" };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new MacShellIntegration(runner).RevealFileAsync("/x"));
        Assert.Contains("The file /x does not exist.", ex.Message);
    }

    [Fact]
    public void Availability_follows_whether_the_open_command_is_there()
    {
        var capability = new MacShellIntegration(new RecordingRunner()).Availability;
        Assert.Equal(File.Exists("/usr/bin/open"), capability.Supported);
        if (!capability.Supported) Assert.False(string.IsNullOrEmpty(capability.Reason));
    }
}
