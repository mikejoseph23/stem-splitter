using StemSplitter.Hosting;

namespace StemSplitter.Hosting.Tests;

/// <summary>The build settings the benchmark window reads (M23).</summary>
public class BuildSettingsTests
{
    [Fact]
    public void A_build_without_a_report_address_leaves_it_empty_and_the_version_has_no_commit_suffix()
    {
        var options = BuildSettings.BenchmarkShare();

        // The gate never sets BenchmarkReportEmail, so the To: line of the mail is blank.
        Assert.Null(options.RecipientEmail);
        Assert.Matches(@"^\d+\.\d+\.\d+$", options.AppVersion);
    }
}
