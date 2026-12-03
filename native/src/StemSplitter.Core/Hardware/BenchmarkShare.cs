using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>Build settings the shared benchmark report needs.</summary>
/// <param name="RecipientEmail">
/// Where "Email Results" addresses the message: the <c>BenchmarkReportEmail</c> build setting
/// (<c>native/Directory.Build.props</c>, or the environment variable of that name when building). Empty gives a
/// message with a blank To: line that the tester fills in.
/// </param>
/// <param name="AppVersion">The app's version, such as <c>0.3.0</c>.</param>
public sealed record BenchmarkShareOptions(string? RecipientEmail, string AppVersion);

/// <summary>
/// The compact report a tester sends back: hardware and timing only. Nothing in it names the person, the machine, a
/// path, the library or a serial number; <see cref="BenchmarkShare.From"/> copies only these fields, and a test holds
/// it to that list.
/// </summary>
public sealed record BenchmarkShareReport(
    int Format,
    string App,
    string Os,
    string Arch,
    string Chip,
    int Cores,
    int RamGb,
    string? Gpu,
    string Engine,
    string? ComputeUnits,
    string Model,
    double Speed,
    double LoadS,
    double ColdChunkS,
    double WarmChunkS,
    double WindowP50S,
    double WindowP99S,
    int PeakMemoryMb,
    double LiveDelayS,
    string Tier,
    bool LiveKeepsUp,
    double ClipS,
    string Measured)
{
    /// <summary>The field names, in order, as they appear in <see cref="ToJson"/>. Adding one means a privacy review.</summary>
    public static readonly IReadOnlyList<string> FieldNames =
    [
        "format", "app", "os", "arch", "chip", "cores", "ramGb", "gpu", "engine", "computeUnits", "model", "speed", "loadS",
        "coldChunkS", "warmChunkS", "windowP50S", "windowP99S", "peakMemoryMb", "liveDelayS", "tier", "liveKeepsUp", "clipS",
        "measured",
    ];

    private static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>One line of JSON, camelCase; about half a kilobyte.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Compact);

    /// <summary>Reads a report written by <see cref="ToJson"/>.</summary>
    public static BenchmarkShareReport? FromJson(string json) => JsonSerializer.Deserialize<BenchmarkShareReport>(json, Compact);
}

/// <summary>The report plus the words and the mail message built from it.</summary>
/// <param name="Report">The compact report.</param>
/// <param name="Summary">The result in plain words, a few short lines.</param>
/// <param name="Subject">"Stem Splitter benchmark: &lt;chip&gt;, &lt;macOS version&gt;".</param>
/// <param name="Body">The plain words, then the compact JSON: what Email Results and Copy Results send.</param>
/// <param name="Recipient">The address the message goes to, or empty.</param>
/// <param name="MailtoUrl">A <c>mailto:</c> link with the subject and body filled in.</param>
public sealed record BenchmarkShareMessage(BenchmarkShareReport Report, string Summary, string Subject, string Body, string Recipient, string MailtoUrl);

/// <summary>Builds the shareable report, its plain words, and the mail message.</summary>
public static class BenchmarkShare
{
    /// <summary>
    /// The longest <c>mailto:</c> link built. Mail apps accept far more, but some browsers and mail handlers cut links
    /// near 2,000 characters; a typical report's link is well under this (a test checks), so it is a guard, not a cut.
    /// </summary>
    public const int MaxMailtoLength = 4000;

    /// <summary>Builds the share from a benchmark run and the system details.</summary>
    public static BenchmarkShareMessage From(BenchmarkReport report, SystemDetails system, BenchmarkShareOptions options)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(options);
        var m = report.Machine;
        var share = new BenchmarkShareReport(
            Format: 1,
            App: options.AppVersion,
            Os: system.OsText,
            Arch: m.Architecture,
            Chip: TidyChip(m.Cpu),
            Cores: m.LogicalCores,
            RamGb: (int)Math.Round(m.MemoryBytes / (double)(1L << 30)),
            Gpu: system.Gpu,
            Engine: report.Engine,
            ComputeUnits: report.ComputeUnits,
            Model: report.Model,
            Speed: Round(report.RealtimeFactor, 1),
            LoadS: Round(report.LoadSeconds, 2),
            ColdChunkS: Round(report.ColdChunkSeconds, 2),
            WarmChunkS: Round(report.WarmChunkSeconds, 2),
            WindowP50S: Round(report.WindowP50Seconds, 3),
            WindowP99S: Round(report.WindowP99Seconds, 3),
            PeakMemoryMb: (int)Math.Round(report.PeakMemoryBytes / (1024.0 * 1024.0)),
            LiveDelayS: Round(report.LiveDelaySeconds, 2),
            Tier: report.Tier.ToString().ToLowerInvariant(),
            LiveKeepsUp: report.Tier == HardwareTier.Gpu,
            ClipS: Round(report.ClipSeconds, 0),
            Measured: report.MeasuredAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return Build(share, options.RecipientEmail);
    }

    /// <summary>The words, subject, body and link for a report (also for one read back from a file).</summary>
    public static BenchmarkShareMessage Build(BenchmarkShareReport report, string? recipient)
    {
        string summary = Summary(report);
        string subject = $"Stem Splitter benchmark: {report.Chip}, {report.Os}";
        string body = summary + "\n\nReport (for Stem Splitter's developer):\n" + report.ToJson() + "\n";
        string to = (recipient ?? "").Trim();
        return new BenchmarkShareMessage(report, summary, subject, body, to, Mailto(to, subject, body));
    }

    /// <summary>The result in plain words: the machine, the speed, the live delay and whether live mode keeps up.</summary>
    public static string Summary(BenchmarkShareReport r)
    {
        var c = CultureInfo.InvariantCulture;
        var s = new StringBuilder();
        // No core count in the words: it is logical cores (an Intel i7-7700K has 4 cores and reports 8); the JSON has it.
        s.Append(c, $"Stem Splitter {r.App} on {r.Chip} with {r.RamGb} GB, {r.Os}.\n");
        s.Append(c, $"Speed: it separates music {r.Speed:0.0} times faster than it plays (a 10 second chunk takes {r.WarmChunkS:0.00} s).\n");
        if (r.LiveKeepsUp)
            s.Append(c, $"Live mode will keep up, with a delay of {r.LiveDelayS:0.0} seconds.");
        else
            s.Append(c, $"Live mode will not keep up on {PlatformWording.ThisComputer()}: tracks are split first and then played.");
        return s.ToString();
    }

    /// <summary>
    /// A <c>mailto:</c> link: the address (left blank when there is none), then the subject and body percent-encoded. A
    /// body that would make the link longer than <see cref="MaxMailtoLength"/> is cut to the plain words, and the link
    /// says to paste the copied report.
    /// </summary>
    public static string Mailto(string recipient, string subject, string body)
    {
        string to = Uri.EscapeDataString(recipient.Trim()).Replace("%40", "@", StringComparison.Ordinal);
        string Link(string b) => $"mailto:{to}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(b)}";
        string link = Link(body);
        if (link.Length <= MaxMailtoLength) return link;
        int cut = body.IndexOf("\n\nReport", StringComparison.Ordinal);
        string shorter = (cut > 0 ? body[..cut] : body[..Math.Min(body.Length, 500)])
            + "\n\nThe full report was too long for this message; press Copy Results in Stem Splitter and paste it here.\n";
        return Link(shorter);
    }

    /// <summary>"Intel(R) Core(TM) i7-7700K CPU @ 4.20GHz" becomes "Intel Core i7-7700K @ 4.20GHz"; Apple names stay as they are.</summary>
    public static string TidyChip(string cpu)
    {
        string s = cpu.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" CPU ", " ", StringComparison.Ordinal);
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static double Round(double value, int digits) => double.IsFinite(value) ? Math.Round(value, digits) : 0;
}
