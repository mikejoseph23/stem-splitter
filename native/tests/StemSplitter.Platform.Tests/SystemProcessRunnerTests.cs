#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform;

namespace StemSplitter.Platform.Tests;

[Collection("child-process")]
public class SystemProcessRunnerTests
{
    private static ProcessSpec Shell(string script) => new("/bin/sh", new[] { "-c", script });

    [Fact]
    public async Task Stderr_written_before_anyone_subscribes_reaches_the_first_subscriber_in_order()
    {
        if (OperatingSystem.IsWindows()) return;
        using var process = new SystemProcessRunner().Start(Shell("echo one >&2; echo two >&2; sleep 0.4; echo three >&2"));

        // Long enough for the two early lines to be read with nobody listening, short of the third.
        await Task.Delay(200);
        var lines = new List<string>();
        process.ErrorLine += line => { lock (lines) lines.Add(line); };
        await process.WaitForExitAsync();
        await Task.Delay(100);

        lock (lines) Assert.Equal(new[] { "one", "two", "three" }, lines);
    }

    [Fact]
    public async Task A_second_subscriber_gets_only_later_lines()
    {
        if (OperatingSystem.IsWindows()) return;
        using var process = new SystemProcessRunner().Start(Shell("echo early >&2; sleep 0.4; echo late >&2"));

        await Task.Delay(200);
        var first = new List<string>();
        var second = new List<string>();
        process.ErrorLine += line => { lock (first) first.Add(line); };
        process.ErrorLine += line => { lock (second) second.Add(line); };
        await process.WaitForExitAsync();
        await Task.Delay(100);

        lock (first) Assert.Equal(new[] { "early", "late" }, first);
        lock (second) Assert.Equal(new[] { "late" }, second);
    }

    [Fact]
    public async Task A_subscriber_that_is_early_loses_nothing()
    {
        if (OperatingSystem.IsWindows()) return;
        using var process = new SystemProcessRunner().Start(Shell("sleep 0.1; echo a >&2; echo b >&2"));
        var lines = new List<string>();
        process.ErrorLine += line => { lock (lines) lines.Add(line); };
        await process.WaitForExitAsync();
        await Task.Delay(100);

        lock (lines) Assert.Equal(new[] { "a", "b" }, lines);
    }
}
