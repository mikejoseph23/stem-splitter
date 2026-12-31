using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Diagnostics;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Tests.Diagnostics;

/// <summary>The app's log: how large it gets, that it never holds or breaks the app, and what may be in it.</summary>
public sealed class LogFileTests : IDisposable
{
    private const string Song = "9121de8acf83f7a9-htdemucs";

    private readonly string _temp = Directory.CreateTempSubdirectory("stem-log").FullName;

    private string FilePath => Path.Combine(_temp, "logs", LogFile.FileName);

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    /// <summary>What the file holds after <paramref name="write"/>.</summary>
    private string Logged(Action<ILogger> write, long maxBytes = LogFile.DefaultMaxBytes)
    {
        using (var file = new LogFile(FilePath, maxBytes)) write(file.CreateLogger("StemSplitter.Core.Jobs.JobManager"));
        return File.ReadAllText(FilePath);
    }

    [Fact]
    public void A_line_says_when_how_bad_and_who()
    {
        string line = Logged(log => log.LogWarning("job {Track}: chunk {Chunk} took {Seconds:0.0} s, {State}", Song, 3, 1.25, "splitting"));
        Assert.Matches(@"\A\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}Z \d+ WARN JobManager: job 9121de8acf83f7a9-htdemucs: chunk 3 took 1\.\d s, splitting\n\z", line);
    }

    [Fact]
    public void Two_files_of_the_given_size_are_the_most_it_takes_and_the_newest_lines_stay()
    {
        const int max = 5_000;
        string now = Logged(log => { for (int i = 0; i < 1_000; i++) log.LogInformation("line {Number}", i); }, max);
        Assert.InRange(new FileInfo(FilePath).Length, 1, max);
        Assert.InRange(new FileInfo(FilePath + ".1").Length, max / 2, max);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(FilePath)!).Length);
        Assert.EndsWith("line 999\n", now);
    }

    [Fact]
    public void The_next_start_goes_on_in_the_same_file()
    {
        Logged(log => log.LogInformation("first run"));
        string both = Logged(log => log.LogInformation("second run"));
        Assert.Contains("first run", both);
        Assert.Contains("second run", both);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_breaks_nothing()
    {
        File.WriteAllText(Path.Combine(_temp, "logs"), "a file where the folder should be");
        using var file = new LogFile(FilePath);
        file.CreateLogger("x").LogError(new IOException("no"), "still fine");
    }

    [Fact]
    public void A_line_after_the_end_breaks_nothing()
    {
        var file = new LogFile(FilePath);
        var log = file.CreateLogger("x");
        file.Dispose();
        log.LogInformation("too late");
    }

    [Fact]
    public void Titles_file_names_folders_and_tokens_are_never_written()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string file = Path.Combine(home, "Music", "Secret Song.wav");
        string text = Logged(log =>
        {
            log.LogWarning("could not read the tags of {Path}", file);
            log.LogInformation("{Track} by its title, {Song} too", "Secret Song", "Secret Song");
            log.LogInformation("words of ours, but a path: {State}", file);
            log.LogInformation("{Message} {Reason} {Folder} {Token}", "Secret Song was not found", file, home, "Secret0123456789");
            log.LogInformation("{Things}", new[] { "Secret Song" });
            log.LogError(new IOException($"Could not find file '{file}'.", new InvalidOperationException("Secret Song")), "job {Track}: failed", Song);
            log.Log(LogLevel.Information, default, file, null, (state, _) => state);
        });
        Assert.DoesNotContain("Secret", text);
        Assert.DoesNotContain(home, text);
        Assert.Contains($"job {Song}: failed | IOException 0x", text);
        Assert.Contains("caused by InvalidOperationException", text);
        Assert.Equal(7, text.Count(c => c == '\n'));
    }

    [Fact]
    public void An_exception_leaves_the_methods_it_came_through_without_their_files()
    {
        string text = Logged(log =>
        {
            try { SongIdOrThrow("Secret Song"); }
            catch (ArgumentException ex) { log.LogError(ex, "failed"); }
        });
        Assert.Contains($"{nameof(LogFileTests)}.{nameof(SongIdOrThrow)}", text);
        Assert.DoesNotContain(".cs", text);
        Assert.DoesNotContain("Secret", text);
    }

    private static void SongIdOrThrow(string id)
    {
        if (!SongIds.IsSong(id)) throw new ArgumentException(id);
    }

    /// <summary>The words of a template are written as they are, so nothing of the person's may be built into one.</summary>
    [Fact]
    public void No_log_call_builds_its_template_from_values()
    {
        string src = Path.Combine(SourceRoot(), "src");
        var call = new Regex(@"\.Log(Trace|Debug|Information|Warning|Error|Critical)\((\s*[A-Za-z_.]+\s*,)?\s*(\$|[A-Za-z_.]+\s*[,)])", RegexOptions.CultureInvariant);
        var found = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => call.Matches(File.ReadAllText(f)).Where(m => m.Value[^1] == '$' || !m.Groups[2].Success && m.Value[^1] == ')').Select(m => Path.GetFileName(f) + ": " + m.Value))
            .ToList();
        Assert.Empty(found);
    }

    private static string SourceRoot()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "StemSplitter.slnx"))) return at.FullName;
        Assert.Skip("The sources are not here (a remote lane).");
        return "";
    }
}
