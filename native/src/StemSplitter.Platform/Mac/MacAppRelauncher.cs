using System.Collections;
using System.Diagnostics;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// Starts the app again after it quits: a small shell waits for this process to exit, then opens the same bundle with
/// <c>open -n</c>. A copy started by <c>open</c> does not inherit this one's environment, so every <c>STEM_*</c>
/// variable (the data and library folders, the language) is handed on with <c>--env</c>, changed as asked. So is
/// <c>HOME</c>, which decides every usual folder: a copy started with a made-up home must not come back in the real one.
/// </summary>
public sealed class MacAppRelauncher : IAppRelauncher
{
    /// <summary>Waits for the pid in <c>$1</c> to exit, then runs <c>open</c> with the rest of the arguments.</summary>
    internal const string Script = "pid=$1; shift; while kill -0 \"$pid\" 2>/dev/null; do sleep 0.2; done; exec /usr/bin/open \"$@\"";

    private readonly string? _bundle;

    /// <summary>The running app's bundle, found from this process's path.</summary>
    public MacAppRelauncher() : this(Environment.ProcessPath) { }

    /// <summary>The bundle around <paramref name="processPath"/> (tests).</summary>
    public MacAppRelauncher(string? processPath) => _bundle = BundleOf(processPath);

    /// <inheritdoc />
    public Capability Supported => _bundle is null ? Capability.No(CoreText.Get("Relaunch.NotABundle")) : Capability.Yes;

    /// <inheritdoc />
    public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false)
    {
        if (_bundle is null) throw new NotSupportedException(CoreText.Get("Relaunch.NotABundle"));
        var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (var arg in Arguments(Environment.ProcessId, _bundle, CurrentStemEnvironment(), changes, behind)) psi.ArgumentList.Add(arg);
        foreach (var name in changes.Keys) psi.Environment.Remove(name); // nothing removed may leak through inheritance
        Process.Start(psi)?.Dispose();
    }

    /// <summary>The <c>.app</c> folder that holds <paramref name="processPath"/> (<c>X.app/Contents/MacOS/X</c>), or null.</summary>
    public static string? BundleOf(string? processPath)
    {
        var macOs = Path.GetDirectoryName(processPath);
        var contents = Path.GetDirectoryName(macOs);
        var bundle = Path.GetDirectoryName(contents);
        return bundle is not null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(macOs) == "MacOS" && Path.GetFileName(contents) == "Contents"
            ? bundle
            : null;
    }

    /// <summary>The arguments for <c>/bin/sh</c>: the script, the pid to wait for, then <c>open -n &lt;bundle&gt; --env K=V …</c>.</summary>
    public static IReadOnlyList<string> Arguments(int pid, string bundle, IReadOnlyDictionary<string, string> current, IReadOnlyDictionary<string, string?> changes, bool behind = false)
    {
        var env = new SortedDictionary<string, string>(current.ToDictionary(), StringComparer.Ordinal);
        foreach (var (name, value) in changes)
        {
            if (value is null) env.Remove(name);
            else env[name] = value;
        }
        var args = new List<string> { "-c", Script, "relaunch", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", bundle };
        foreach (var (name, value) in env) { args.Add("--env"); args.Add($"{name}={value}"); }
        if (behind) args.AddRange(["-g", "--args", AppRestart.BehindSwitch]); // open doesn't bring it forward, and the window doesn't ask for it
        return args;
    }

    private static Dictionary<string, string> CurrentStemEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string name && (name == "HOME" || name.StartsWith("STEM_", StringComparison.Ordinal)) && e.Value is string value) env[name] = value;
        return env;
    }
}
