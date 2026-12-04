using StemSplitter.ViewModels.Display;

namespace StemSplitter.ViewModels.Tests;

public class DisplayTests
{
    [Theory]
    [InlineData(-60, 0)]
    [InlineData(-40, 0.12)]
    [InlineData(-12, 0.51)]
    [InlineData(0, 0.79)]
    [InlineData(6, 1)]
    [InlineData(-100, 0)]
    [InlineData(12, 1)]
    public void Fader_law_matches_the_web_taper(double db, double pos)
    {
        Assert.Equal(pos, FaderLaw.DbToPosition(db), 6);
    }

    [Theory]
    [InlineData(-55.5)]
    [InlineData(-25)]
    [InlineData(-3.2)]
    [InlineData(0)]
    [InlineData(4.4)]
    public void Fader_law_round_trips(double db)
    {
        Assert.Equal(db, FaderLaw.PositionToDb(FaderLaw.DbToPosition(db)), 9);
    }

    [Fact]
    public void Snap_clamps_and_rounds_to_a_tenth()
    {
        Assert.Equal(-60, FaderLaw.Snap(-80));
        Assert.Equal(6, FaderLaw.Snap(9));
        Assert.Equal(-3.3, FaderLaw.Snap(-3.26));
    }

    [Fact]
    public void Meter_travel_uses_the_fader_law()
    {
        Assert.Equal(0, FaderLaw.LevelToPosition(0));
        Assert.Equal(0.79, FaderLaw.LevelToPosition(1), 6);          // 0 dBFS sits at the fader's 0 dB mark
        Assert.Equal(0.51, FaderLaw.LevelToPosition(Math.Pow(10, -12 / 20.0)), 6);
    }

    [Theory]
    [InlineData(0, "0.0")]
    [InlineData(-0.04, "0.0")]
    [InlineData(3.25, "+3.3")]
    [InlineData(-12, "−12.0")]
    [InlineData(-60, "−∞")]
    public void Gains_read_like_the_web_version(double db, string text)
    {
        Assert.Equal(text, Format.Db(db));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(65.9, "1:05")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-3, "0:00")]
    public void Times_read_as_minutes_and_seconds(double s, string text)
    {
        Assert.Equal(text, Format.Time(s));
    }

    [Fact]
    public void Ages_are_plain_words()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("just now", Format.Ago(now.AddSeconds(-20), now));
        Assert.Equal("14 minutes ago", Format.Ago(now.AddMinutes(-14), now));
        Assert.Equal("1 hour ago", Format.Ago(now.AddMinutes(-61), now));
        Assert.Equal("yesterday", Format.Ago(now.AddHours(-30), now));
        Assert.Equal("3 days ago", Format.Ago(now.AddDays(-3), now));
    }

    [Fact]
    public void Every_contract_shortcut_is_in_the_legend()
    {
        var texts = ShortcutHint.All.Select(h => h.Text).ToList();
        foreach (var expected in new[] { "Play or pause", "Seek 5 seconds", "Mute a strip", "Solo a strip", "Clear mutes and solos", "Loop start, end", "Loop on or off", "Clear the loop", "Library", "Close" })
            Assert.Contains(expected, texts);
    }
}
