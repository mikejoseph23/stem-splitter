#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Hardware;

namespace StemSplitter.Core.Tests.Hardware;

/// <summary>The short report a tester sends back: what it holds, what it never holds, and the mail message.</summary>
public class BenchmarkShareTests
{
    // The 2017 iMac's numbers (M23), with an OS description that carries a kernel build path, as macOS's does.
    private static readonly MachineInfo IMac = new("Intel(R) Core(TM) i7-7700K CPU @ 4.20GHz", 8, 32L << 30,
        "Darwin 24.6.0 Darwin Kernel Version 24.6.0: root:xnu-11417.140.69~1/RELEASE_X86_64", "macOS", "x64");

    private static BenchmarkReport Report(MachineInfo machine, HardwareTier tier = HardwareTier.Gpu) => new(
        Format: 1,
        MeasuredAt: new DateTimeOffset(2026, 12, 2, 13, 5, 0, TimeSpan.Zero),
        Machine: machine,
        Engine: "coreml",
        Model: "htdemucs",
        LoadSeconds: 4.812,
        ChunkSeconds: 10,
        ColdChunkSeconds: 2.153,
        WarmChunkSeconds: 2.061,
        WarmChunkRuns: [2.06, 2.061, 2.07],
        ClipSource: "synthetic",
        ClipSeconds: 60,
        ClipProcessSeconds: 17.4,
        RealtimeFactor: 3.448,
        PeakMemoryBytes: 1_692L * 1024 * 1024,
        WindowP50Seconds: 1.0213,
        WindowP99Seconds: 1.0261,
        WindowCount: 12,
        Tier: tier,
        ComputeUnits: "cpuAndGPU",
        LiveDelaySeconds: 10.352);

    private static readonly SystemDetails Sequoia = new("macOS", "15.7.4", "Radeon Pro 580");

    private static BenchmarkShareMessage Share(string? email = null, HardwareTier tier = HardwareTier.Gpu) =>
        BenchmarkShare.From(Report(IMac, tier), Sequoia, new BenchmarkShareOptions(email, "0.3.0"));

    [Fact]
    public void The_report_holds_hardware_and_timing_only_and_nothing_that_names_the_person_or_the_machine()
    {
        var share = Share("owner@example.com");
        string json = share.Report.ToJson();

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(BenchmarkShareReport.FieldNames, doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string text in new[] { json, share.Body, share.Subject, share.MailtoUrl })
        {
            Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
            if (home.Length > 1) Assert.DoesNotContain(home, text, StringComparison.Ordinal);
            Assert.DoesNotContain("/Users/", text, StringComparison.Ordinal);
            Assert.DoesNotContain("xnu", text, StringComparison.Ordinal); // the kernel build string in MachineInfo.Os is not copied
            Assert.DoesNotContain("serial", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_report_carries_the_numbers_a_hardware_row_needs()
    {
        var r = Share().Report;

        Assert.Equal("0.3.0", r.App);
        Assert.Equal("macOS 15.7.4", r.Os);
        Assert.Equal("x64", r.Arch);
        Assert.Equal("Intel Core i7-7700K @ 4.20GHz", r.Chip);
        Assert.Equal(8, r.Cores);
        Assert.Equal(32, r.RamGb);
        Assert.Equal("Radeon Pro 580", r.Gpu);
        Assert.Equal("coreml", r.Engine);
        Assert.Equal("cpuAndGPU", r.ComputeUnits);
        Assert.Equal(3.4, r.Speed);
        Assert.Equal(2.06, r.WarmChunkS);
        Assert.Equal(1.021, r.WindowP50S);
        Assert.Equal(1.026, r.WindowP99S);
        Assert.Equal(1692, r.PeakMemoryMb);
        Assert.Equal(10.35, r.LiveDelayS);
        Assert.Equal("gpu", r.Tier);
        Assert.True(r.LiveKeepsUp);
        Assert.Equal("2026-12-02", r.Measured);
        Assert.Equal(r, BenchmarkShareReport.FromJson(r.ToJson()));
    }

    [Fact]
    public void The_words_say_the_speed_the_delay_and_whether_live_mode_keeps_up()
    {
        var fast = Share();
        Assert.Equal("Stem Splitter benchmark: Intel Core i7-7700K @ 4.20GHz, macOS 15.7.4", fast.Subject);
        Assert.StartsWith("Stem Splitter 0.3.0 on Intel Core i7-7700K @ 4.20GHz with 32 GB, macOS 15.7.4.\n", fast.Summary);
        Assert.Contains("3.4 times faster than it plays", fast.Summary);
        Assert.Contains("Live mode will keep up, with a delay of 10.4 seconds", fast.Summary);

        var slow = Share(tier: HardwareTier.Cpu);
        Assert.Contains("Live mode will not keep up", slow.Summary);
        Assert.False(slow.Report.LiveKeepsUp);
    }

    [Fact]
    public void The_mail_link_is_addressed_when_a_build_sets_an_address_and_blank_when_not()
    {
        Assert.StartsWith("mailto:owner@example.com?subject=Stem%20Splitter%20benchmark", Share("owner@example.com").MailtoUrl);
        Assert.StartsWith("mailto:?subject=", Share(null).MailtoUrl);
        Assert.StartsWith("mailto:?subject=", Share("  ").MailtoUrl);
    }

    [Fact]
    public void The_body_is_the_words_then_the_compact_json_and_fits_a_mailto_link()
    {
        var share = Share("owner@example.com");

        Assert.StartsWith(share.Summary, share.Body);
        Assert.EndsWith(share.Report.ToJson() + "\n", share.Body);
        Assert.InRange(share.Report.ToJson().Length, 300, 1100);       // "about 1 KB"
        Assert.InRange(share.MailtoUrl.Length, 1, BenchmarkShare.MaxMailtoLength);

        // The link decodes back to exactly the subject and body.
        var query = share.MailtoUrl[(share.MailtoUrl.IndexOf('?') + 1)..].Split('&')
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(share.Subject, query["subject"]);
        Assert.Equal(share.Body, query["body"]);
    }

    [Fact]
    public void A_body_too_long_for_a_link_keeps_the_words_and_asks_for_a_paste()
    {
        string body = "Speed: fine.\n\nReport (for Stem Splitter's developer):\n" + new string('x', 5000);

        string link = BenchmarkShare.Mailto("", "Subject", body);

        Assert.True(link.Length <= BenchmarkShare.MaxMailtoLength);
        Assert.Contains(Uri.EscapeDataString("Speed: fine."), link);
        Assert.Contains("Copy%20Results", link);
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i5-7500 CPU @ 3.40GHz", "Intel Core i5-7500 @ 3.40GHz")]
    [InlineData("Apple M3 Ultra", "Apple M3 Ultra")]
    public void Chip_names_lose_their_trademark_marks(string raw, string tidy) => Assert.Equal(tidy, BenchmarkShare.TidyChip(raw));

    [Fact]
    public void The_gpu_comes_from_system_profiler_without_anything_else_it_lists()
    {
        const string json = """
            { "SPDisplaysDataType": [
              { "_name": "Radeon Pro 580", "sppci_model": "Radeon Pro 580", "spdisplays_vram": "8 GB",
                "spdisplays_ndrvs": [ { "_name": "iMac", "_spdisplays_display-serial-number": "SECRET123" } ] },
              { "_name": "Apple M3 Ultra", "sppci_model": "Apple M3 Ultra", "sppci_cores": "80" } ] }
            """;

        Assert.Equal("Radeon Pro 580 + Apple M3 Ultra (80 cores)", SystemDetailsProvider.ParseMacGpus(json));
        Assert.Null(SystemDetailsProvider.ParseMacGpus("not json"));
        Assert.Null(SystemDetailsProvider.ParseMacGpus("""{ "SPDisplaysDataType": [] }"""));
    }
}
