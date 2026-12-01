using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Python;

/// <summary>Where the interpreter is and where the sidecar should run.</summary>
/// <param name="Python">Full path of the interpreter.</param>
/// <param name="ProjectRoot">The folder holding <c>pyproject.toml</c> found above the executable, or null.</param>
public sealed record PythonLocation(string Python, string? ProjectRoot);

/// <summary>
/// Finds the Python interpreter for the sidecar: the setting <c>engine.python.path</c>, then the environment variable
/// <c>STEM_PYTHON</c>, then <c>.venv/bin/python</c> (<c>.venv\Scripts\python.exe</c> on Windows) in the folder holding
/// <c>pyproject.toml</c>, found by walking up from the running executable. Nothing is installed or created.
/// </summary>
public sealed class PythonInterpreterLocator
{
    /// <summary>The environment variable that names the interpreter.</summary>
    public const string EnvironmentVariable = "STEM_PYTHON";

    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly string _startDirectory;
    private readonly PlatformKind _os;

    /// <summary>Builds a locator. All arguments are optional and exist so tests can point it at a temp tree.</summary>
    public PythonInterpreterLocator(Func<string, string?>? getEnvironmentVariable = null, string? startDirectory = null, PlatformKind? os = null)
    {
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _startDirectory = startDirectory ?? AppContext.BaseDirectory;
        _os = os ?? (OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux);
    }

    /// <summary>
    /// Resolves the interpreter. Throws <see cref="EngineException"/> with one readable sentence when there is none.
    /// </summary>
    /// <param name="configuredPath">The value of the setting <c>engine.python.path</c>, or null.</param>
    public PythonLocation Locate(string? configuredPath)
    {
        string? root = FindProjectRoot();

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!File.Exists(configuredPath))
                throw new EngineException($"The Python interpreter set in engine.python.path does not exist: {configuredPath}");
            return new PythonLocation(configuredPath, root);
        }

        string? fromEnvironment = _getEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            if (!File.Exists(fromEnvironment))
                throw new EngineException($"The Python interpreter named by {EnvironmentVariable} does not exist: {fromEnvironment}");
            return new PythonLocation(fromEnvironment, root);
        }

        if (root is null)
            throw new EngineException($"No Python engine was found: set engine.python.path or {EnvironmentVariable}, or run from a checkout that has a .venv.");

        string python = _os == PlatformKind.Windows
            ? Path.Combine(root, ".venv", "Scripts", "python.exe")
            : Path.Combine(root, ".venv", "bin", "python");
        if (!File.Exists(python))
            throw new EngineException($"The Python engine is not installed: {python} is missing (create the .venv in {root}, or set engine.python.path or {EnvironmentVariable}).");
        return new PythonLocation(python, root);
    }

    private string? FindProjectRoot()
    {
        var dir = new DirectoryInfo(_startDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pyproject.toml"))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
