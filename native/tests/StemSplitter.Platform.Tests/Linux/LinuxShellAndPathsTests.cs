#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Linux;

namespace StemSplitter.Platform.Tests.Linux;

/// <summary>Opening links and showing files on a Linux desktop, with the tools and the launcher stood in for.</summary>
public class LinuxShellIntegrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-linux-shell").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Runner(int exitCode) : IProcessRunner
    {
        public List<ProcessSpec> Specs { get; } = new();

        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
        {
            Specs.Add(spec);
            return Task.FromResult(new ProcessResult(exitCode, "", exitCode == 0 ? "" : "no file manager"));
        }

        public IRunningProcess Start(ProcessSpec spec) => throw new NotSupportedException();
    }

    private sealed class Launcher(int? exitCode)
    {
        public List<(string Program, IReadOnlyList<string> Args)> Calls { get; } = new();

        public Task<int?> Launch(string program, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add((program, args));
            return Task.FromResult(exitCode);
        }
    }

    private static Func<string, string?> Tools(params string[] present) =>
        name => present.Contains(name) ? "/usr/bin/" + name : null;

    [Fact]
    public async Task A_link_opens_with_xdg_open_or_else_gio_open()
    {
        var launcher = new Launcher(0);
        await new LinuxShellIntegration(new Runner(0), Tools("xdg-open", "gio"), launcher.Launch).OpenUrlAsync(new Uri("https://example.com/a b"));
        await new LinuxShellIntegration(new Runner(0), Tools("gio"), launcher.Launch).OpenUrlAsync(new Uri("https://example.com/"));

        Assert.Equal("/usr/bin/xdg-open https://example.com/a%20b", string.Join(' ', [launcher.Calls[0].Program, .. launcher.Calls[0].Args]));
        Assert.Equal("/usr/bin/gio open https://example.com/", string.Join(' ', [launcher.Calls[1].Program, .. launcher.Calls[1].Args]));
    }

    [Fact]
    public async Task Without_an_opener_it_says_which_package_to_install()
    {
        var shell = new LinuxShellIntegration(new Runner(0), Tools(), new Launcher(0).Launch);

        Assert.False(shell.Availability.Supported);
        Assert.Contains("xdg-utils", shell.Availability.Reason);
        await Assert.ThrowsAsync<NotSupportedException>(() => shell.OpenUrlAsync(new Uri("https://example.com/")));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(null, false)] // still running after the grace period: it is showing what it opened
    public async Task An_opener_that_fails_is_reported_and_one_that_keeps_running_is_not(int? exit, bool throws)
    {
        var shell = new LinuxShellIntegration(new Runner(0), Tools("xdg-open"), new Launcher(exit).Launch);

        var open = () => shell.OpenUrlAsync(new Uri("https://example.com/"));
        if (throws) Assert.Contains("exit code 1", (await Assert.ThrowsAsync<InvalidOperationException>(open)).Message);
        else await open();
    }

    [Fact]
    public async Task Only_web_and_mail_links_are_opened()
    {
        var shell = new LinuxShellIntegration(new Runner(0), Tools("xdg-open"), new Launcher(0).Launch);
        await Assert.ThrowsAsync<ArgumentException>(() => shell.OpenUrlAsync(new Uri("file:///etc/passwd")));
    }

    [Fact]
    public async Task A_file_is_shown_through_the_file_managers_dbus_interface()
    {
        string file = Path.Combine(_dir, "it's a song.wav");
        File.WriteAllText(file, "x");
        var runner = new Runner(0);
        var launcher = new Launcher(0);

        await new LinuxShellIntegration(runner, Tools("gdbus", "xdg-open"), launcher.Launch).RevealFileAsync(file);

        var spec = Assert.Single(runner.Specs);
        Assert.Equal("/usr/bin/gdbus", spec.FileName);
        Assert.Contains("org.freedesktop.FileManager1.ShowItems", spec.Arguments);
        Assert.Equal("[" + LinuxShellIntegration.GVariantString(new Uri(file).AbsoluteUri) + "]", spec.Arguments[^2]);
        Assert.Empty(launcher.Calls);
    }

    [Fact]
    public async Task Without_a_file_manager_on_the_bus_the_files_folder_opens()
    {
        string file = Path.Combine(_dir, "song.wav");
        File.WriteAllText(file, "x");
        var launcher = new Launcher(0);

        await new LinuxShellIntegration(new Runner(1), Tools("gdbus", "xdg-open"), launcher.Launch).RevealFileAsync(file);
        await new LinuxShellIntegration(new Runner(0), Tools("xdg-open"), launcher.Launch).RevealFileAsync(_dir);

        Assert.Equal(new[] { _dir, _dir }, launcher.Calls.Select(c => c.Args.Single()));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            new LinuxShellIntegration(new Runner(0), Tools("xdg-open"), launcher.Launch).RevealFileAsync(Path.Combine(_dir, "missing.wav")));
    }

    [Theory]
    [InlineData("file:///a/b", "'file:///a/b'")]
    [InlineData("it's", @"'it\'s'")]
    [InlineData(@"a\b", @"'a\\b'")]
    public void GVariant_strings_are_quoted_and_escaped(string value, string expected) =>
        Assert.Equal(expected, LinuxShellIntegration.GVariantString(value));
}

/// <summary>The Music folder from <c>user-dirs.dirs</c>, and XDG values that are not absolute.</summary>
public class XdgUserDirsTests
{
    [Theory]
    [InlineData("XDG_MUSIC_DIR=\"$HOME/Musik\"", "/home/m/Musik")]
    [InlineData("# comment\nXDG_DESKTOP_DIR=\"$HOME/Desktop\"\nXDG_MUSIC_DIR=\"/data/music/\"\n", "/data/music")]
    [InlineData("XDG_MUSIC_DIR=\"$HOME/A\"\nXDG_MUSIC_DIR=\"$HOME/B\"", "/home/m/B")]
    [InlineData("XDG_MUSIC_DIR=\"${HOME}/My \\\"Music\\\"\"", "/home/m/My \"Music\"")]
    [InlineData("XDG_MUSIC_DIR=\"relative/music\"", null)]
    [InlineData("XDG_MUSIC_DIRX=\"$HOME/x\"", null)]
    [InlineData("", null)]
    public void The_music_folder_is_read_as_the_shell_would(string text, string? expected) =>
        Assert.Equal(expected, XdgUserDirs.Parse(text, "XDG_MUSIC_DIR", "/home/m"));

    [Fact]
    public void Xdg_values_that_are_not_absolute_paths_are_ignored()
    {
        var env = new Dictionary<string, string> { ["XDG_CACHE_HOME"] = "cache", ["XDG_DATA_HOME"] = "~/data", ["XDG_MUSIC_DIR"] = "Music" };
        var paths = new AppPaths(new AppPathsEnvironment(PlatformKind.Linux, "/home/m", n => env.GetValueOrDefault(n), "1000"));

        Assert.Equal("/home/m/.cache/stem-splitter", paths.LibraryRoot);
        Assert.Equal("/home/m/.local/share/shared-song-library", paths.SharedLibraryRoot);
        Assert.Equal("/home/m/.local/share/stem-splitter", paths.DataRoot);
        Assert.Equal("/home/m/Music/Stem Splitter", paths.RecordingsRoot);
        Assert.Equal("/home/m/.local/share/stem-splitter/ctl.sock", paths.ControlEndpoint);
    }
}
