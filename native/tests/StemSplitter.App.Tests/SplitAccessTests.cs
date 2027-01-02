#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using StemSplitter.App.Controls;
using StemSplitter.App.State;
using StemSplitter.Core.Jobs;
using StemSplitter.Hosting;
using StemSplitter.ViewModels;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;

namespace StemSplitter.App.Tests;

/// <summary>Splitting for a screen reader: what the live regions raise, and that they are where a screen reader finds them.</summary>
public class SplitAccessTests
{
    /// <summary>The name changes of a live region's automation peer: what Avalonia turns into the platform's live region event.</summary>
    private static List<string> Listen(UiHarness ui, string name)
    {
        var said = new List<string>();
        ControlAutomationPeer.CreatePeerForElement(ui.Find<SpokenRegion>(name)).PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string { Length: > 0 } text) said.Add(text);
        };
        return said;
    }

    [AvaloniaFact]
    public async Task Splitting_a_song_says_its_start_and_end_and_leaves_the_focus()
    {
        var ui = new UiHarness();
        ui.Find<Button>("OpenButton").Focus();
        var said = Listen(ui, "SplitSpoken");
        var alerts = Listen(ui, "AlertSpoken");
        await ui.Vm.OpenPath("/m/My Song.mp3");
        ui.Advance(60);
        Assert.Equal(["Splitting My Song into stems.", "My Song is split. The stems are ready."], said);
        Assert.Empty(alerts);
        Assert.True(ui.Find<Button>("OpenButton").IsFocused);
    }

    [AvaloniaFact]
    public void A_song_another_app_asked_for_is_told_too()
    {
        var ui = new UiHarness();
        var said = Listen(ui, "SplitSpoken");
        ui.Mock.Tell(new SplitNews("x", "Their Song", SplitState.Splitting, 0, 10));
        ui.Mock.Tell(new SplitNews("x", "Their Song", SplitState.Failed, Error: "No luck."));
        ui.Pump();
        Assert.Equal(["Splitting Their Song into stems.", "Their Song could not be split. No luck."], said);
    }

    [AvaloniaFact]
    public async Task A_failure_in_the_alert_bar_is_said_once_and_again_when_it_comes_again()
    {
        var ui = new UiHarness(scenario: new MockScenario { FailNextLoad = true });
        var said = Listen(ui, "SplitSpoken");
        var alerts = Listen(ui, "AlertSpoken");
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Pump();
        Assert.Equal(ui.Vm.AlertText, Assert.Single(alerts));
        Assert.Empty(said);
        ui.Vm.ShowError(ui.Vm.AlertText!);
        Assert.Equal(2, alerts.Count);
    }

    [AvaloniaFact]
    public void The_regions_are_in_the_accessibility_tree_with_nothing_said_yet()
    {
        var ui = new UiHarness();
        foreach (var (name, setting) in new[] { ("SetupSpoken", AutomationLiveSetting.Polite), ("SplitSpoken", AutomationLiveSetting.Polite), ("AlertSpoken", AutomationLiveSetting.Assertive) })
        {
            var region = ui.Find<SpokenRegion>(name);
            var peer = ControlAutomationPeer.CreatePeerForElement(region);
            Assert.Equal(setting, peer.GetLiveSetting());
            Assert.True(peer.IsControlElement());
            Assert.False(peer.IsOffscreen());
            Assert.Contains(peer, peer.GetParent()!.GetChildren());
            Assert.True(region.Bounds.Height > 0);
        }
        // The visible alert is not a second live region with the same words.
        Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(ui.Find<Control>("AlertText")));
    }

    /// <summary>Fails when an Avalonia update takes away what <see cref="SpokenRegion"/> needs on Windows.</summary>
    [AvaloniaFact]
    public void The_element_Windows_listens_to_can_be_made() =>
        Assert.True(SpokenRegion.ConnectToUiAutomation(ControlAutomationPeer.CreatePeerForElement(new SpokenRegion())));

    /// <summary>It runs while the window loads: a failure inside Avalonia must not stop the app.</summary>
    [AvaloniaFact]
    public void A_failure_while_making_that_element_is_not_thrown() =>
        Assert.False(SpokenRegion.ConnectToUiAutomation(new BrokenPeer(new SpokenRegion())));

    private sealed class BrokenPeer(Control owner) : ControlAutomationPeer(owner)
    {
        protected override object? GetProviderCore(Type providerType) => throw new InvalidOperationException("broken");
    }

    [AvaloniaFact]
    public async Task The_progress_bar_has_a_name_and_a_value_in_percent()
    {
        var ui = new UiHarness(scenario: new MockScenario { Tier = HardwareTier.Cpu });
        await ui.Vm.OpenPath("/m/Song.mp3");
        ui.Advance(12);
        var peer = ControlAutomationPeer.CreatePeerForElement(ui.Find<ProgressBar>("StatusProgress"));
        Assert.Equal("Splitting before playback", peer.GetName());
        var value = peer.GetProvider<IRangeValueProvider>()!;
        Assert.Equal(100, value.Maximum);
        Assert.InRange(value.Value, 1, 99);
    }

    /// <summary>The feed over the core's worker: title, count and reason arrive, whoever asked.</summary>
    [Fact]
    public void The_feed_passes_on_every_split_with_its_title_and_what_is_left()
    {
        var splits = new StubSplits();
        var feed = new CorePlayerFeed();
        var news = new List<SplitNews>();
        feed.SplitChanged += news.Add;
        feed.AttachSplits(splits, id => "Title of " + id);
        splits.Raise(new SplitStatus("a", SplitState.Splitting));
        splits.Raise(new SplitStatus("a", SplitState.Done, 4, 4));
        splits.Raise(new SplitStatus("a", SplitState.Failed, Failure: new SplitFailure(SplitFailureKind.DiskFull, "Full.")));
        Assert.Equal([
            new SplitNews("a", "Title of a", SplitState.Splitting),
            new SplitNews("a", "Title of a", SplitState.Done, 4, 4, Left: 1),
            new SplitNews("a", "Title of a", SplitState.Failed, Error: "Full.")], news);
    }

    /// <summary>The real worker, player and command bus (a fake model): two songs opened one after the other.</summary>
    [Fact]
    public async Task Songs_split_by_the_real_worker_say_their_start_and_end_once()
    {
        string temp = Directory.CreateTempSubdirectory("stem-split-said").FullName;
        try
        {
            await using var app = AppHost.Create(HostOptions.ForTests(temp));
            await app.StartAsync();
            var ui = new PumpedDispatcher();
            var feed = new CorePlayerFeed();
            feed.Attach(app.Player);
            feed.AttachSplits(app.Jobs, id => app.Library.FindSong(id)?.Label);
            using var vm = new MainWindowViewModel(new GatedCommandBus(() => app.Commands, Task.CompletedTask, () => null), feed, ui);
            var said = new List<string>();
            vm.Splits.PropertyChanged += (_, _) => said.Add(vm.Splits.Spoken);
            foreach (string name in new[] { "One", "Two" })
            {
                string wav = Path.Combine(temp, name + ".wav");
                WriteWav(wav, seconds: 25, tone: name.Length + name[0]);
                await vm.OpenPath(wav);
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (!said.Contains($"{name} is split. The stems are ready."))
                {
                    Assert.True(DateTime.UtcNow < deadline, "said only: " + string.Join(" | ", said));
                    ui.Pump();
                    await Task.Delay(10);
                }
                app.Jobs.FlushEvents();
                ui.Pump();
            }
            Assert.Equal(["Splitting One into stems.", "One is split. The stems are ready.", "Splitting Two into stems.", "Two is split. The stems are ready."], said);
            Assert.Null(vm.AlertText);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    private static void WriteWav(string path, int seconds, int tone)
    {
        int frames = 44100 * seconds;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + frames * 4); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(frames * 4);
        for (int i = 0; i < frames; i++) { short v = (short)(8000 * Math.Sin(i * tone * 0.0005)); w.Write(v); w.Write(v); }
    }

    private sealed class StubSplits : ISplitRequests
    {
        private Action<SplitStatus>? _handler;
        public void Raise(SplitStatus s) => _handler!(s);
        public SplitStatus RequestSplit(string songId, string asker) => throw new NotSupportedException();
        public bool CancelSplit(string songId, string asker) => false;
        public SplitStatus? StatusOf(string songId) => null;
        public IReadOnlyList<SplitStatus> SplitQueue(string? asker = null) => [new("b", SplitState.Splitting)];
        public IDisposable SubscribeSplits(Action<SplitStatus> handler) { _handler = handler; return new MemoryStream(); }
    }
}
