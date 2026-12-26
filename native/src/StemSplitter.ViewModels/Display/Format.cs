using System.Globalization;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels.Display;

/// <summary>
/// How numbers read on screen. Shared by every surface so a time or a gain always looks the same. Decimals follow the
/// display culture (<c>+3.5</c>, <c>+3,5</c>); clock times are the same everywhere.
/// </summary>
public static class Format
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A soft solo level in whole decibels: "−18 dB" for the strip tag, "−18" (no unit) for the master strip's picker.</summary>
    public static string SoloOthers(double db, bool unit = true)
    {
        var whole = Math.Abs(Math.Round(db, MidpointRounding.AwayFromZero));
        var text = (db < 0 && whole > 0 ? "−" : "") + whole.ToString("0", CultureInfo.CurrentCulture);
        return unit ? text + " dB" : text;
    }

    /// <summary>A gain: "0.0", "+3.5", "−12.0", "−∞" (true minus sign, as on the web).</summary>
    public static string Db(double db)
    {
        if (db <= FaderLaw.MinDb) return "−∞";
        var r = Math.Round(db * 10, MidpointRounding.AwayFromZero) / 10;
        if (r == 0) return 0.0.ToString("0.0", CultureInfo.CurrentCulture);
        return (r > 0 ? "+" : "−") + Math.Abs(r).ToString("0.0", CultureInfo.CurrentCulture);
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
        return string.Create(Inv, $"{tenths / 600}:{tenths / 10 % 60:00}{CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}{tenths % 10}");
    }

    /// <summary>A live delay, short: "8.6 s".</summary>
    public static string Delay(double seconds) => UiText.Format("Format.SecondsShort", seconds);

    /// <summary>How long ago, for the library: "just now", "12 minutes ago", "yesterday", "3 days ago", "Nov 2".</summary>
    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var d = now - when;
        if (d < TimeSpan.FromMinutes(1)) return UiText.Get("Format.JustNow");
        if (d < TimeSpan.FromHours(1)) return UiText.Plural("Format.MinutesAgo", (int)d.TotalMinutes);
        if (d < TimeSpan.FromDays(1)) return UiText.Plural("Format.HoursAgo", (int)d.TotalHours);
        if (d < TimeSpan.FromDays(2)) return UiText.Get("Format.Yesterday");
        if (d < TimeSpan.FromDays(7)) return UiText.Plural("Format.DaysAgo", (int)d.TotalDays);
        return when.ToLocalTime().ToString(UiText.Get("Format.MonthDay"), CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// Disk space in gigabytes of 1024 x 1024 x 1024 bytes, as the library's limit is counted: "6.2", "20". Whatever is
    /// there at all shows as at least "0.1".
    /// </summary>
    public static string Gigabytes(long bytes)
    {
        var gb = bytes / (1024.0 * 1024 * 1024);
        return (gb is > 0 and < 0.1 ? 0.1 : gb).ToString("0.#", CultureInfo.CurrentCulture);
    }

    /// <summary>One song's size on disk, counted the same way: "2.8 GB", "724 MB". A song that uses anything shows at least 1 MB.</summary>
    public static string DiskSize(long bytes)
    {
        const double mb = 1024 * 1024, gb = 1024 * mb;
        return bytes >= 0.95 * gb
            ? UiText.Format("Format.Gigabytes", Gigabytes(bytes))
            : UiText.Format("Format.Megabytes", Math.Max(bytes > 0 ? 1 : 0, Math.Round(bytes / mb)).ToString("0", CultureInfo.CurrentCulture));
    }

    /// <summary>A date as the model setup and the library say it: "2 Dec 2026".</summary>
    public static string Day(DateTimeOffset when) => when.ToLocalTime().ToString(UiText.Get("Format.Day"), CultureInfo.CurrentCulture);

    /// <summary>A time of day: "22:41".</summary>
    public static string Clock(DateTimeOffset when) => when.ToLocalTime().ToString(UiText.Get("Format.Clock"), CultureInfo.CurrentCulture);

    /// <summary>
    /// A stem name as a strip label: the four Demucs stems by their catalog names ("bass" to "Bass"), any other stem
    /// name with a capital first letter.
    /// </summary>
    public static string StemLabel(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        string key = "Stem." + name.ToLowerInvariant();
        return UiText.Catalog.Contains(key) ? UiText.Get(key) : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
