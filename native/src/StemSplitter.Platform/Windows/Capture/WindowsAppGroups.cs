using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows.Capture;

/// <summary>An app as the user sees it: the audio sessions of one program, and the process whose tree holds them.</summary>
/// <param name="AppId">The program's executable path in lower case (its file name when the path cannot be read).</param>
/// <param name="Name">What the user calls it ("Google Chrome").</param>
/// <param name="Playing">True while any of its sessions has a stream running.</param>
/// <param name="Root">The top process of the program's tree: what a process loopback is pointed at.</param>
/// <param name="SessionPids">The processes that own its audio sessions (a browser's audio process, not its main one).</param>
internal sealed record WinApp(string AppId, string Name, bool Playing, uint Root, IReadOnlyList<uint> SessionPids);

/// <summary>
/// Turns Windows' audio sessions into apps. A browser plays from a child process (Chrome's and Edge's audio service, a
/// Firefox content process) whose parent is the browser itself, so a session's process is walked up while its parent runs
/// the same executable, and the capture includes that top process's whole tree. This app's own sessions and the system
/// sounds are never an app (capturing ourselves would feed back).
/// </summary>
internal static class WindowsAppGroups
{
    /// <summary>How far up a parent chain is walked (process ids are reused, so a chain can loop).</summary>
    private const int MaxDepth = 32;

    /// <summary>The apps playing right now, by name.</summary>
    public static IReadOnlyList<WinApp> Audible(IWindowsCaptureNative native, int ownPid) =>
        Group(native, ownPid).Where(a => a.Playing).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The app with this id, or null when none of its processes has an audio session now.</summary>
    public static WinApp? Find(IWindowsCaptureNative native, int ownPid, string appId) =>
        Group(native, ownPid).FirstOrDefault(a => string.Equals(a.AppId, appId, StringComparison.Ordinal));

    /// <summary>The capture targets for the apps, named by what the user sees.</summary>
    public static IEnumerable<CaptureTarget> Targets(IEnumerable<WinApp> apps) =>
        apps.Select(a => new CaptureTarget(CaptureKind.App, a.AppId, a.Name));

    /// <summary>Every app with an audio session, from what <paramref name="native"/> lists now.</summary>
    public static IReadOnlyList<WinApp> Group(IWindowsCaptureNative native, int ownPid) =>
        Group(native.ListSessions(), native.ListProcesses(), (uint)ownPid, native.ExePath, native.DisplayName);

    /// <summary>The grouping itself, from plain lists (tests call this directly).</summary>
    public static IReadOnlyList<WinApp> Group(IReadOnlyList<WinSession> sessions, IReadOnlyList<WinProcess> processes, uint ownPid,
        Func<uint, string?> exePath, Func<string, string> displayName)
    {
        var byPid = new Dictionary<uint, WinProcess>();
        foreach (var p in processes) byPid.TryAdd(p.Pid, p);

        var found = new List<(string Id, string Name, uint Root, WinSession Session)>();
        var described = new Dictionary<uint, (string Id, string Name)>();
        foreach (var session in sessions)
        {
            if (session.Pid == 0 || session.SystemSounds || session.Pid == ownPid) continue;
            if (!byPid.TryGetValue(session.Pid, out var process)) continue; // exited since the session list was read
            uint root = RootOf(process, byPid);
            if (root == ownPid) continue;
            if (!described.TryGetValue(root, out var what))
            {
                var path = exePath(root);
                var exe = byPid[root].ExeName;
                what = path is { Length: > 0 }
                    ? (path.ToLowerInvariant(), displayName(path))
                    : (exe.ToLowerInvariant(), Path.GetFileNameWithoutExtension(exe));
                described[root] = what;
            }
            found.Add((what.Id, what.Name, root, session));
        }

        return found
            .GroupBy(f => f.Id, StringComparer.Ordinal)
            .Select(g =>
            {
                // Two separate copies of a program each have a tree; the one that is playing is the one to capture.
                var lead = g.FirstOrDefault(f => f.Session.Active);
                if (lead.Id is null) lead = g.First();
                return new WinApp(g.Key, g.First().Name, g.Any(f => f.Session.Active), lead.Root,
                    g.Select(f => f.Session.Pid).Distinct().Order().ToList());
            })
            .ToList();
    }

    /// <summary>The top process of <paramref name="process"/>'s run of parents that share its executable.</summary>
    internal static uint RootOf(WinProcess process, IReadOnlyDictionary<uint, WinProcess> byPid)
    {
        var current = process;
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (current.ParentPid == 0 || current.ParentPid == current.Pid) break;
            if (!byPid.TryGetValue(current.ParentPid, out var parent)) break;
            if (!string.Equals(parent.ExeName, process.ExeName, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
        return current.Pid;
    }
}
