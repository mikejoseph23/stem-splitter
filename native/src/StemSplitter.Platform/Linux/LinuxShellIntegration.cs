using System.Diagnostics;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Linux;

/// <summary>
/// Opens links and shows files on a Linux desktop. A link opens with <c>xdg-open</c> (the freedesktop.org opener every
/// desktop provides through xdg-utils), or <c>gio open</c> (GLib) where xdg-utils is missing. A file is shown selected in
/// its folder through the file manager's D-Bus interface (<c>org.freedesktop.FileManager1.ShowItems</c>, which Nautilus,
/// Dolphin, Nemo, Caja and Thunar implement) by <c>gdbus</c>; when no file manager answers there, its folder opens instead.
/// </summary>
/// <remarks>
/// The tools are found on the process PATH and then in <c>/usr/bin</c> and <c>/bin</c>, since an app started from a
/// desktop launcher or an AppImage may not have the shell's PATH. The opener is started with no redirected streams and
/// waited for only briefly: depending on the desktop it hands over and exits, or runs the browser itself, which would
/// otherwise hold a captured stdout open for as long as the browser runs.
/// </remarks>
public sealed class LinuxShellIntegration : IShellIntegration
{
    /// <summary>What the user reads when neither opener is installed.</summary>
    public const string NoOpenerReason =
        "Opening folders and links needs xdg-open (the xdg-utils package) or gio, and neither was found on this computer.";

    private static readonly string[] StandardFolders = ["/usr/local/bin", "/usr/bin", "/bin"];

    /// <summary>How long an opener may run before it counts as having launched what it opens.</summary>
    private static readonly TimeSpan OpenerGrace = TimeSpan.FromSeconds(5);

    private readonly IProcessRunner _runner;
    private readonly Func<string, string?> _findTool;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<int?>> _launch;

    /// <summary>Runs the tools found on this computer; <paramref name="runner"/> runs <c>gdbus</c>.</summary>
    public LinuxShellIntegration(IProcessRunner runner) : this(runner, FindOnPath, Launch) { }

    /// <summary>
    /// For tests: <paramref name="findTool"/> maps a tool name to its path (null when missing) and <paramref name="launch"/>
    /// starts the opener, returning its exit code, or null when it is still running.
    /// </summary>
    internal LinuxShellIntegration(IProcessRunner runner, Func<string, string?> findTool,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<int?>> launch)
    {
        _runner = runner;
        _findTool = findTool;
        _launch = launch;
    }

    /// <inheritdoc />
    public Capability Availability => Opener() is not null ? Capability.Yes : Capability.No(NoOpenerReason);

    /// <inheritdoc />
    public async Task RevealFileAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        bool isFile = File.Exists(full);
        if (!isFile && !Directory.Exists(full)) throw new FileNotFoundException($"There is no file at {full}.", full);

        if (_findTool("gdbus") is { } gdbus)
        {
            var uri = new Uri(full).AbsoluteUri;
            var result = await _runner.RunAsync(new ProcessSpec(gdbus,
            [
                "call", "--session", "--timeout", "5",
                "--dest", "org.freedesktop.FileManager1",
                "--object-path", "/org/freedesktop/FileManager1",
                "--method", "org.freedesktop.FileManager1.ShowItems",
                $"[{GVariantString(uri)}]", "''",
            ]), ct).ConfigureAwait(false);
            if (result.ExitCode == 0) return;
        }
        // No file manager on the session bus (a bare window manager, WSL): open the folder, or the folder itself.
        await OpenAsync(isFile ? Path.GetDirectoryName(full)! : full, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task OpenUrlAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https" or "mailto"))
            throw new ArgumentException($"Only web and mail links are opened, not {url}.", nameof(url));
        return OpenAsync(url.AbsoluteUri, ct);
    }

    private (string Path, string[] Prefix)? Opener() =>
        _findTool("xdg-open") is { } xdg ? (xdg, [])
        : _findTool("gio") is { } gio ? (gio, ["open"])
        : null;

    private async Task OpenAsync(string target, CancellationToken ct)
    {
        var opener = Opener() ?? throw new NotSupportedException(NoOpenerReason);
        int? exit = await _launch(opener.Path, [.. opener.Prefix, target], ct).ConfigureAwait(false);
        if (exit is { } code and not 0)
            throw new InvalidOperationException($"{Path.GetFileName(opener.Path)} could not open {target} (exit code {code}).");
    }

    /// <summary>Starts <paramref name="program"/> with nothing redirected and waits up to <see cref="OpenerGrace"/> for it.</summary>
    private static async Task<int?> Launch(string program, IReadOnlyList<string> args, CancellationToken ct)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{program} could not be started.");
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(OpenerGrace);
        try
        {
            await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // still running: it is showing what it opened
        }
    }

    /// <summary>A GVariant text string literal: single quotes, with backslashes and single quotes escaped.</summary>
    internal static string GVariantString(string value) =>
        "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    /// <summary>The first executable file named <paramref name="tool"/> on PATH, then in the standard folders.</summary>
    internal static string? FindOnPath(string tool)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Concat(StandardFolders))
        {
            var candidate = Path.Combine(folder, tool);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
