using StemSplitter.Core.Engine;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Hosting;

namespace StemSplitter.Core.Tests.Live;

/// <summary>The composition root registers the live session factory; a session runs on the host's model and player.</summary>
public class LiveHostTests
{
    [Fact]
    public async Task The_host_starts_a_live_session_on_its_model_and_the_player_plays_it()
    {
        using var temp = new TempDir("stem-live-host");
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(temp.Path));
        host.Get<TierPolicyHolder>().Set(TierPolicyHolder.Gpu);
        var factory = host.Get<LiveSessionFactory>();
        var clock = host.Get<ManualClock>();

        var delay = factory.DelayFor(host.Get<IWindowModel>().Descriptor);
        Assert.Equal("assumed", delay.Basis); // the fake host has no calibration
        Assert.Equal(FakeWindowModel.Segment / 44100.0 + 2 * LiveDelay.AssumedWindowSeconds + LiveDelay.MarginSeconds, delay.Seconds, 9);

        var audio = LiveSessionTests.Music(1);
        using var session = factory.Start(new SyntheticCaptureSource(audio, new AudioFormat(44100, 2), clock), "Host Source", keepStems: false);
        var player = host.Get<StemPlayer>();
        player.EnterLive(session);
        Assert.Equal(PlayerMode.Live, player.Current.Mode);
        Assert.Equal("Host Source", player.Current.Live!.Source);
        Assert.Equal(delay.Samples / 44100.0, player.Current.Live.DelaySeconds, 9);
        player.ExitLive();
        Assert.Null(session.Stop());
        player.Dispose();
    }
}
