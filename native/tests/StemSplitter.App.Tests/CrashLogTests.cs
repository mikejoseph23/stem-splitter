namespace StemSplitter.App.Tests;

/// <summary>The crash log: what it writes, that it does not repeat itself, and that a task nobody awaited is caught.</summary>
public class CrashLogTests
{
    private static CrashLog NewLog() => new(Path.Combine(Directory.CreateTempSubdirectory("stem-crashlog").FullName, "logs"));

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (InvalidOperationException ex) { return ex; }
    }

    [Fact]
    public void An_entry_says_when_what_and_the_whole_exception_and_creates_the_folder()
    {
        var log = NewLog();
        log.Write("Opening a dropped file failed.", Thrown("the decoder gave up"));

        var text = File.ReadAllText(log.FilePath);
        Assert.Equal("crash.log", Path.GetFileName(log.FilePath));
        Assert.Contains("UTC, pid " + Environment.ProcessId, text);
        Assert.Contains("Opening a dropped file failed.", text);
        Assert.Contains("System.InvalidOperationException: the decoder gave up", text);
        Assert.Contains(nameof(Thrown), text);            // the stack trace is there
    }

    [Fact]
    public void The_same_failure_repeated_at_once_is_written_once_and_a_different_one_is_written()
    {
        var log = NewLog();
        var ex = Thrown("every frame");
        for (var i = 0; i < 50; i++) log.Write("Unhandled exception on the UI thread.", ex);
        log.Write("Something else.");

        var text = File.ReadAllText(log.FilePath);
        Assert.Equal(1, Count(text, "every frame"));
        Assert.Contains("Something else.", text);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_never_throws()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("stem-crashlog").FullName, "not-a-folder");
        File.WriteAllText(file, "x");
        var log = new CrashLog(file); // a file where the folder should be
        log.Write("still fine", Thrown("x"));
    }

    [Fact]
    public async Task A_failed_task_nobody_waited_for_is_written_down()
    {
        using var log = NewLog().StartWatching();
        await FireAndForgetFailure();
        for (var i = 0; i < 20 && !(File.Exists(log.FilePath) && File.ReadAllText(log.FilePath).Contains("nobody awaited me")); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        var text = File.ReadAllText(log.FilePath);
        Assert.Contains("A background task failed and nothing was waiting for it.", text);
        Assert.Contains("nobody awaited me", text);
    }

    private static async Task FireAndForgetFailure()
    {
        // Started and dropped in a frame of its own, so nothing keeps the task alive.
        _ = Task.Run(() => throw new InvalidOperationException("nobody awaited me"));
        await Task.Delay(50);
    }

    private static int Count(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
