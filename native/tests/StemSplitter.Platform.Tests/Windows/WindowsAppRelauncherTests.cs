using System.Diagnostics;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Windows;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>How the app starts itself again on Windows. Only the arguments and the wait: nothing here starts an app.</summary>
public class WindowsAppRelauncherTests
{
    [Fact]
    public void The_new_copy_waits_for_this_one_and_keeps_its_environment()
    {
        var info = WindowsAppRelauncher.StartInfo("StemSplitter.App.exe", 42, new Dictionary<string, string?> { ["STEM_X"] = "1", ["PATH"] = null }, behind: true);
        Assert.Equal(["--after", "42", "--behind"], info.ArgumentList);
        Assert.False(info.UseShellExecute); // or the environment would not go along
        Assert.Equal("1", info.Environment["STEM_X"]);
        Assert.False(info.Environment.ContainsKey("PATH"));
        Assert.Equal(["--after", "42"], WindowsAppRelauncher.StartInfo("a.exe", 42, new Dictionary<string, string?>(), behind: false).ArgumentList);
    }

    [Fact]
    public void A_copy_run_by_dotnet_cannot_restart()
    {
        Assert.False(new WindowsAppRelauncher("dotnet.exe").Supported.Supported);
        Assert.False(new WindowsAppRelauncher(null).Supported.Supported);
        Assert.Throws<NotSupportedException>(() => new WindowsAppRelauncher("dotnet.exe").RelaunchAfterExit(new Dictionary<string, string?>()));
        Assert.True(new WindowsAppRelauncher("StemSplitter.App.exe").Supported.Supported);
    }

    [Fact]
    public async Task It_waits_for_exactly_the_process_it_was_given()
    {
        AppRestart.WaitForPrevious([]);
        AppRestart.WaitForPrevious(["--mock"]);
        AppRestart.WaitForPrevious(["--after", "not a number"]);
        AppRestart.WaitForPrevious(["--after", int.MaxValue.ToString()]); // gone already
        using var other = OperatingSystem.IsWindows()
            ? Process.Start(new ProcessStartInfo("ping", "-n 30 127.0.0.1") { RedirectStandardOutput = true })!
            : Process.Start("sleep", "30");
        var waiting = Task.Run(() => AppRestart.WaitForPrevious(["--after", other.Id.ToString()]), TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);
        other.Kill();
        await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
