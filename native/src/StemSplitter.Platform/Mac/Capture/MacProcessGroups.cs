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

    /// <summary>The capture targets for the apps, named by what the user sees.</summary>
    public static IEnumerable<CaptureTarget> Targets(IEnumerable<MacApp> apps) =>
        apps.Select(a => new CaptureTarget(CaptureKind.App, a.AppId, a.Name));
}
