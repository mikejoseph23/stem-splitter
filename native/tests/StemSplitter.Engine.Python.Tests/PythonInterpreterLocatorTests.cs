using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Python.Tests;

public class PythonInterpreterLocatorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("stem-python").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Touch(params string[] parts)
    {
        string path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private PythonInterpreterLocator Locator(string start, Dictionary<string, string>? env = null, PlatformKind os = PlatformKind.MacOS) =>
        new(name => env is not null && env.TryGetValue(name, out var v) ? v : null, start, os);

    [Fact]
    public void Finds_the_venv_by_walking_up_to_pyproject()
    {
        Touch("pyproject.toml");
        string python = Touch(".venv", "bin", "python");
        string deep = Path.Combine(_root, "native", "artifacts", "bin", "App");
        Directory.CreateDirectory(deep);

        var found = Locator(deep).Locate(null);

        Assert.Equal(python, found.Python);
        Assert.Equal(_root, found.ProjectRoot);
    }

    [Fact]
    public void Uses_the_windows_layout_on_windows()
    {
        Touch("pyproject.toml");
        string python = Touch(".venv", "Scripts", "python.exe");
        Assert.Equal(python, Locator(_root, os: PlatformKind.Windows).Locate(null).Python);
    }

    [Fact]
    public void The_setting_beats_the_environment_and_the_venv()
    {
        Touch("pyproject.toml");
        Touch(".venv", "bin", "python");
        string fromSetting = Touch("a", "python");
        string fromEnv = Touch("b", "python");
        var env = new Dictionary<string, string> { ["STEM_PYTHON"] = fromEnv };

        Assert.Equal(fromSetting, Locator(_root, env).Locate(fromSetting).Python);
        Assert.Equal(fromEnv, Locator(_root, env).Locate(null).Python);
        Assert.Equal(fromEnv, Locator(_root, env).Locate("  ").Python);
    }

    [Fact]
    public void A_setting_that_points_nowhere_says_so_in_one_sentence()
    {
        Touch("pyproject.toml");
        Touch(".venv", "bin", "python");
        var ex = Assert.Throws<EngineException>(() => Locator(_root).Locate(Path.Combine(_root, "nope", "python")));
        Assert.Contains("engine.python.path", ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
    }

    [Fact]
    public void An_environment_variable_that_points_nowhere_says_so()
    {
        var env = new Dictionary<string, string> { ["STEM_PYTHON"] = Path.Combine(_root, "nope") };
        var ex = Assert.Throws<EngineException>(() => Locator(_root, env).Locate(null));
        Assert.Contains("STEM_PYTHON", ex.Message);
    }

    [Fact]
    public void A_checkout_without_a_venv_says_what_is_missing()
    {
        Touch("pyproject.toml");
        var ex = Assert.Throws<EngineException>(() => Locator(_root).Locate(null));
        Assert.Contains("is missing", ex.Message);
        Assert.Contains(Path.Combine(".venv", "bin", "python"), ex.Message);
    }

    [Fact]
    public void No_checkout_and_no_setting_says_how_to_fix_it()
    {
        string lonely = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(lonely);
        // The temp folder has no pyproject.toml above it on this machine's temp root, so the walk ends empty.
        var ex = Assert.Throws<EngineException>(() => Locator(lonely).Locate(null));
        Assert.Contains("STEM_PYTHON", ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
    }
}
