using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Tests;

public class SystemToolLocatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("stem-tools").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Finds_a_tool_in_a_search_folder()
    {
        File.WriteAllText(Path.Combine(_dir, "ffmpeg"), "");
        var found = new SystemToolLocator(PlatformKind.MacOS, new[] { "/nonexistent", _dir }).FFmpeg;
        Assert.True(found.Availability.Supported);
        Assert.Equal(Path.Combine(_dir, "ffmpeg"), found.Path);
    }

    [Fact]
    public void A_missing_tool_says_how_to_install_it()
    {
        var missing = new SystemToolLocator(PlatformKind.MacOS, new[] { _dir }).FFprobe;
        Assert.False(missing.Availability.Supported);
        Assert.Null(missing.Path);
        Assert.Contains("brew install ffmpeg", missing.Availability.Reason);
    }

    [Fact]
    public void Tool_names_cannot_escape_the_search_folders() =>
        Assert.Throws<ArgumentException>(() => new SystemToolLocator(PlatformKind.MacOS, new[] { _dir }).Locate("../evil"));
}
