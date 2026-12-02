using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Tests.Recording;

public class RecordingFileNameTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 18, 5, 9, TimeSpan.Zero);

    [Fact]
    public void The_name_is_the_time_then_the_label()
    {
        Assert.Equal("2026-12-01 18.05.09 My Song.wav", RecordingFileName.For(At, TimeZoneInfo.Utc, "My Song"));
    }

    [Fact]
    public void The_time_is_shown_in_the_zone_it_is_given()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus5", TimeSpan.FromHours(5.5), "plus5", "plus5");
        Assert.Equal("2026-12-01 23.35.09 x.wav", RecordingFileName.For(At, zone, "x"));
    }

    [Theory]
    [InlineData("AC/DC: Back In Black?", "AC_DC_ Back In Black_")]
    [InlineData("a\\b*c\"d<e>f|g", "a_b_c_d_e_f_g")]
    [InlineData("trailing dots...", "trailing dots")]
    [InlineData("   ", "Recording")]
    [InlineData(null, "Recording")]
    [InlineData("...", "track")]
    public void The_label_goes_through_the_file_name_sanitizer(string? label, string expected)
    {
        Assert.Equal($"2026-12-01 18.05.09 {expected}.wav", RecordingFileName.For(At, TimeZoneInfo.Utc, label));
    }

    [Fact]
    public void A_long_label_is_cut_and_never_in_the_middle_of_an_emoji()
    {
        string name = RecordingFileName.For(At, TimeZoneInfo.Utc, new string('a', 99) + "😀😀😀");
        Assert.Equal($"2026-12-01 18.05.09 {new string('a', 99)}.wav", name);   // the cut at 100 would split the first emoji

        string plain = RecordingFileName.For(At, TimeZoneInfo.Utc, new string('b', 300));
        Assert.Equal($"2026-12-01 18.05.09 {new string('b', RecordingFileName.MaxLabelLength)}.wav", plain);
    }

    [Fact]
    public void Two_recordings_in_one_second_get_a_number()
    {
        var taken = new HashSet<string>();
        string a = RecordingFileName.Unused("/r", "x.wav", p => taken.Contains(p));
        taken.Add(a);
        string b = RecordingFileName.Unused("/r", "x.wav", p => taken.Contains(p));
        taken.Add(b);
        string c = RecordingFileName.Unused("/r", "x.wav", p => taken.Contains(p));
        Assert.Equal(Path.Combine("/r", "x.wav"), a);
        Assert.Equal(Path.Combine("/r", "x (2).wav"), b);
        Assert.Equal(Path.Combine("/r", "x (3).wav"), c);
    }
}
