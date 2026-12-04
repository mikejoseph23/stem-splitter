using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac.Capture;

/// <summary>An app as the user sees it: all the Core Audio processes that belong to it, helpers included.</summary>
/// <param name="AppId">The owning app's bundle id, or <c>exe:name</c> for a program with no bundle.</param>
/// <param name="Name">The display name.</param>
/// <param name="Playing">True while any of its processes has output running.</param>
/// <param name="Processes">Every process object of the app owned by the current user.</param>
internal sealed record MacApp(string AppId, string Name, bool Playing, IReadOnlyList<uint> Processes);

/// <summary>
/// Turns Core Audio's flat process list into apps. A browser plays audio from a helper process, never the main one, and
/// Safari from WebKit's helpers, so an app is every process the shim attributes to it, not one process. Other users'
/// processes and this app's own are never part of an app (a capture of ourselves would feed back).
/// </summary>
internal static class MacProcessGroups
{
    /// <summary>Apps with at least one process playing right now, loudest-first is not known, so by name.</summary>
    public static IReadOnlyList<MacApp> Audible(IEnumerable<MacProcess> processes, int ownPid) =>
        Group(processes, ownPid).Where(a => a.Playing).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The app with this id (every process of it), or null when none of its processes is a Core Audio client.</summary>
    public static MacApp? Find(IEnumerable<MacProcess> processes, int ownPid, string appId) =>
        Group(processes, ownPid).FirstOrDefault(a => string.Equals(a.AppId, appId, StringComparison.Ordinal));

    private static IEnumerable<MacApp> Group(IEnumerable<MacProcess> processes, int ownPid) =>
        processes
            .Where(p => p.OwnedByUser && p.Pid != ownPid && p.Pid > 0 && p.AppId.Length > 0)
            .GroupBy(p => p.AppId, StringComparer.Ordinal)
            .Select(g => new MacApp(
                g.Key,
                g.Select(p => p.AppName).FirstOrDefault(n => n.Length > 0) ?? g.Key,
                g.Any(p => p.RunningOutput),
                g.Select(p => p.ObjectId).Distinct().Order().ToList()));

    /// <summary>
    /// What the picker offers: the apps playing now first, then every other running app of the user's (marked idle), each
    /// by name. An idle app can be chosen before it plays: the capture waits for it. A program with no app bundle (a command
    /// line player) is only offered while it plays, since nothing else says it exists.
    /// </summary>
    public static IReadOnlyList<CaptureTarget> Pickable(IEnumerable<MacProcess> processes, IEnumerable<MacRunningApp> running, int ownPid)
    {
        var playing = Audible(processes, ownPid);
        var taken = playing.Select(a => a.AppId).ToHashSet(StringComparer.Ordinal);
        var idle = running
            .Where(a => a.Pid > 0 && a.Pid != ownPid && a.AppId.Length > 0 && !taken.Contains(a.AppId))
            .GroupBy(a => a.AppId, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(a => a.AppName, StringComparer.OrdinalIgnoreCase)
            .Select(a => new CaptureTarget(CaptureKind.App, a.AppId, a.AppName.Length > 0 ? a.AppName : a.AppId, Idle: true));
        return Targets(playing).Concat(idle).ToList();
    }

    /// <summary>The main processes of every running instance of the app (none when it is not running, or has no app bundle).</summary>
    public static IReadOnlyList<int> RunningPids(IEnumerable<MacRunningApp> running, int ownPid, string appId) =>
        running.Where(a => a.Pid > 0 && a.Pid != ownPid && string.Equals(a.AppId, appId, StringComparison.Ordinal))
            .Select(a => a.Pid).Distinct().Order().ToList();

    /// <summary>The capture targets for the apps, named by what the user sees.</summary>
    public static IEnumerable<CaptureTarget> Targets(IEnumerable<MacApp> apps) =>
        apps.Select(a => new CaptureTarget(CaptureKind.App, a.AppId, a.Name));
}
