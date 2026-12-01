using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Tests;

/// <summary>Search order of <see cref="SystemToolLocator"/>: STEM_FFMPEG, then PATH, then the usual install folders.</summary>
public class SystemToolLocatorSearchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-tools").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Make(string folder, string name)
    {
        var path = Path.Combine(_dir, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private static Func<string, string?> Env(params (string Name, string Value)[] vars) =>
        name => vars.Where(v => v.Name == name).Select(v => v.Value).FirstOrDefault();

    [Fact]
    public void The_override_wins_over_everything_on_the_path()
    {
        var onPath = Make("path", "ffmpeg");
        var chosen = Make("mine", "my-ffmpeg");
        var locator = new SystemToolLocator(PlatformKind.MacOS, new[] { Path.GetDirectoryName(onPath)! }, Env(("STEM_FFMPEG", chosen)));
        Assert.Equal(chosen, locator.FFmpeg.Path);
    }

    [Fact]
    public void A_wrong_override_is_an_error_not_a_silent_fallback()
    {
        var onPath = Make("path", "ffmpeg");
        var locator = new SystemToolLocator(PlatformKind.MacOS, new[] { Path.GetDirectoryName(onPath)! }, Env(("STEM_FFMPEG", "/nope/ffmpeg")));
        Assert.Null(locator.FFmpeg.Path);
        Assert.False(locator.FFmpeg.Availability.Supported);
        Assert.Contains("STEM_FFMPEG", locator.FFmpeg.Availability.Reason);
        Assert.Contains("/nope/ffmpeg", locator.FFmpeg.Availability.Reason);
    }

    [Fact]
    public void ffprobe_is_found_next_to_the_overridden_ffmpeg_before_the_path()
    {
        var chosen = Make("mine", "ffmpeg");
        var sibling = Make("mine", "ffprobe");
        var onPath = Make("path", "ffprobe");
        var locator = new SystemToolLocator(PlatformKind.MacOS, new[] { Path.GetDirectoryName(onPath)! }, Env(("STEM_FFMPEG", chosen)));
        Assert.Equal(sibling, locator.FFprobe.Path);
    }

    [Fact]
    public void An_explicit_ffprobe_override_is_honoured()
    {
        var chosen = Make("mine", "probe-here");
        var locator = new SystemToolLocator(PlatformKind.Linux, new[] { _dir }, Env(("STEM_FFPROBE", chosen)));
        Assert.Equal(chosen, locator.FFprobe.Path);
    }

    [Fact]
    public void Earlier_folders_win_so_the_path_comes_before_the_fixed_install_folders()
    {
        var first = Make("a", "ffmpeg");
        Make("b", "ffmpeg");
        var locator = new SystemToolLocator(PlatformKind.MacOS, new[] { Path.GetDirectoryName(first)!, Path.Combine(_dir, "b") }, Env());
        Assert.Equal(first, locator.FFmpeg.Path);
    }

    [Fact]
    public void Windows_looks_for_an_exe()
    {
        var exe = Make("w", "ffmpeg.exe");
        Make("w", "ffmpeg");
        Assert.Equal(exe, new SystemToolLocator(PlatformKind.Windows, new[] { Path.Combine(_dir, "w") }, Env()).FFmpeg.Path);
    }

    [Fact]
    public void A_blank_override_is_ignored()
    {
        var onPath = Make("path", "ffmpeg");
        var locator = new SystemToolLocator(PlatformKind.MacOS, new[] { Path.GetDirectoryName(onPath)! }, Env(("STEM_FFMPEG", "   ")));
        Assert.Equal(onPath, locator.FFmpeg.Path);
    }

    [Theory]
    [InlineData(PlatformKind.MacOS, "brew install ffmpeg")]
    [InlineData(PlatformKind.Windows, "PATH")]
    [InlineData(PlatformKind.Linux, "package manager")]
    public void A_missing_tool_says_how_to_install_it_and_how_to_point_at_one(PlatformKind os, string hint)
    {
        var missing = new SystemToolLocator(os, new[] { _dir }, Env()).FFmpeg;
        Assert.False(missing.Availability.Supported);
        Assert.Contains(hint, missing.Availability.Reason);
        Assert.Contains("STEM_FFMPEG", missing.Availability.Reason);
        Assert.Contains("comes with ffmpeg", new SystemToolLocator(os, new[] { _dir }, Env()).FFprobe.Availability.Reason);
    }
}
