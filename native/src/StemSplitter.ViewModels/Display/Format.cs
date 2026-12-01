using System.Globalization;

namespace StemSplitter.ViewModels.Display;

/// <summary>How numbers read on screen. Shared by every surface so a time or a gain always looks the same.</summary>
public static class Format
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A gain: "0.0", "+3.5", "−12.0", "−∞" (true minus sign, as on the web).</summary>
    public static string Db(double db)
    {
        if (db <= FaderLaw.MinDb) return "−∞";
        var r = Math.Round(db * 10, MidpointRounding.AwayFromZero) / 10;
        if (r == 0) return "0.0";
        return (r > 0 ? "+" : "−") + Math.Abs(r).ToString("0.0", Inv);
    }

    /// <summary>A position or length: "3:07", "1:02:09" past an hour.</summary>
    public static string Time(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var s = (long)Math.Floor(seconds);
        return s >= 3600
            ? string.Create(Inv, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}")
            : string.Create(Inv, $"{s / 60}:{s % 60:00}");
    }

    /// <summary>A recording clock with tenths: "0:07.4".</summary>
    public static string Elapsed(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var tenths = (long)Math.Floor(seconds * 10);
        return string.Create(Inv, $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}");
    }

    /// <summary>A delay in plain words: "8.6 seconds".</summary>
    public static string Seconds(double seconds) =>
        seconds.ToString("0.0", Inv) + (Math.Abs(seconds - 1) < 0.05 ? " second" : " seconds");

    /// <summary>How long ago, for the library: "just now", "12 minutes ago", "yesterday", "3 days ago", "Nov 2".</summary>
    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var d = now - when;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return Plural((int)d.TotalMinutes, "minute") + " ago";
        if (d < TimeSpan.FromDays(1)) return Plural((int)d.TotalHours, "hour") + " ago";
        if (d < TimeSpan.FromDays(2)) return "yesterday";
        if (d < TimeSpan.FromDays(7)) return Plural((int)d.TotalDays, "day") + " ago";
        return when.ToLocalTime().ToString("MMM d", Inv);
    }

    /// <summary>A stem name as a strip label: "bass" to "Bass".</summary>
    public static string StemLabel(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    private static string Plural(int n, string unit) => n == 1 ? $"1 {unit}" : string.Create(Inv, $"{n} {unit}s");
}
