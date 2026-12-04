using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Tests;

/// <summary>How Core Audio's flat process list becomes the apps a person sees.</summary>
public class MacProcessGroupsTests
{
    private const int Own = 4242;

    private static MacProcess P(uint id, int pid, string app, string name, bool output = true, bool owned = true) =>
        new(id, pid, owned, output, app, app, name);

    [Fact]
    public void A_browser_is_one_app_made_of_its_helpers_and_is_audible_when_any_helper_plays()
    {
        var list = new[]
        {
            P(1, 100, "com.google.Chrome", "Google Chrome", output: false),
            P(2, 101, "com.google.Chrome", "Google Chrome", output: true),
            P(3, 102, "com.google.Chrome", "Google Chrome", output: false),
            P(4, 200, "exe:afplay", "afplay"),
        };
        var apps = MacProcessGroups.Audible(list, Own);
        Assert.Equal(["afplay", "Google Chrome"], apps.Select(a => a.Name));
        Assert.Equal([1u, 2u, 3u], apps.Single(a => a.AppId == "com.google.Chrome").Processes); // the silent helpers are tapped too: tabs start later
    }

    [Fact]
    public void Apps_with_no_output_other_users_and_this_app_itself_are_not_offered()
    {
        var list = new[]
        {
            P(1, 100, "com.example.paused", "Paused", output: false),
            P(2, 101, "com.example.other", "Other User's", owned: false),
            P(3, Own, "net.iadev.stem-splitter", "Stem Splitter"),
            P(4, 102, "com.example.playing", "Playing"),
        };
        var apps = MacProcessGroups.Audible(list, Own);
        Assert.Equal(["Playing"], apps.Select(a => a.Name));
    }

    [Fact]
    public void Find_returns_every_process_of_the_app_even_when_none_is_playing_and_null_when_it_has_none()
    {
        var list = new[] { P(1, 100, "com.example.a", "A", output: false), P(2, 101, "com.example.a", "A", output: false) };
        var app = MacProcessGroups.Find(list, Own, "com.example.a");
        Assert.NotNull(app);
        Assert.False(app!.Playing);
        Assert.Equal([1u, 2u], app.Processes);
        Assert.Null(MacProcessGroups.Find(list, Own, "com.example.b"));
    }

    [Fact]
    public void Targets_are_named_by_what_the_user_sees()
    {
        var targets = MacProcessGroups.Targets(MacProcessGroups.Audible([P(1, 100, "com.example.a", "Some App")], Own)).ToList();
        var t = Assert.Single(targets);
        Assert.Equal(new CaptureTarget(CaptureKind.App, "com.example.a", "Some App"), t);
    }

    [Fact]
    public void The_picker_offers_playing_apps_first_then_every_other_open_app_marked_idle()
    {
        var processes = new[]
        {
            P(1, 100, "com.example.zither", "Zither"),
            P(2, 200, "org.example.browser", "Browser", output: false), // has audio open, paused
            P(3, 300, "exe:afplay", "afplay"),
        };
        var running = new[]
        {
            new MacRunningApp(100, "com.example.zither", "Zither"),
            new MacRunningApp(200, "org.example.browser", "Browser"),
            new MacRunningApp(201, "org.example.browser", "Browser"), // a second instance
            new MacRunningApp(400, "com.example.notes", "Notes"),
            new MacRunningApp(Own, "net.iadev.stem-splitter", "Stem Splitter"),
        };
        var targets = MacProcessGroups.Pickable(processes, running, Own);
        Assert.Equal(
            [
                new CaptureTarget(CaptureKind.App, "exe:afplay", "afplay"),
                new CaptureTarget(CaptureKind.App, "com.example.zither", "Zither"),
                new CaptureTarget(CaptureKind.App, "org.example.browser", "Browser", Idle: true),
                new CaptureTarget(CaptureKind.App, "com.example.notes", "Notes", Idle: true),
            ],
            targets);
    }

    [Fact]
    public void Running_pids_are_every_instance_of_the_app_but_never_this_one()
    {
        var running = new[]
        {
            new MacRunningApp(201, "org.example.browser", "Browser"),
            new MacRunningApp(200, "org.example.browser", "Browser"),
            new MacRunningApp(Own, "org.example.browser", "Browser"),
            new MacRunningApp(400, "com.example.notes", "Notes"),
        };
        Assert.Equal([200, 201], MacProcessGroups.RunningPids(running, Own, "org.example.browser"));
        Assert.Empty(MacProcessGroups.RunningPids(running, Own, "com.example.gone"));
    }
}
