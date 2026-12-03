using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Updates;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The updater shim's load check. The real test loads <c>libstemupdater</c> in this test host and calls
/// <c>ssu_abi_version</c>; it needs the shim and Sparkle (macOS only; the fast gate builds both, fetching Sparkle once).
/// Sparkle is loaded first by path: the shim finds it through <c>@executable_path/../Frameworks</c>, which exists only
/// inside the app bundle, and dyld reuses an already loaded image with the same install name.
/// </summary>
public sealed class StemUpdaterLibraryTests
{
    [Fact]
    public void The_built_library_loads_and_reports_this_assemblys_abi_version()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("libstemupdater is built for macOS only");
        NativeLibrary.Load(SparkleBinary());

        Assert.Equal(StemUpdaterNative.AbiVersion, StemUpdaterNative.ssu_abi_version());
        Assert.Equal(Capability.Yes, StemUpdaterNative.Probe());
    }

    [Fact]
    public void The_updater_is_not_started_until_ssu_start_so_checks_are_refused_and_nothing_can_be_checked()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("libstemupdater is built for macOS only");
        NativeLibrary.Load(SparkleBinary());

        Assert.Equal(1, StemUpdaterNative.ssu_check_for_updates());
        Assert.Equal(1, StemUpdaterNative.ssu_probe());
        Assert.Equal(0, StemUpdaterNative.ssu_can_check());
    }

    [Fact]
    public void A_library_with_another_abi_version_is_reported_out_of_date()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("the probe reports macOS-only first elsewhere");
        Capability c = StemUpdaterNative.Probe(() => StemUpdaterNative.AbiVersion + 1);
        Assert.False(c.Supported);
        Assert.Equal(StemUpdaterNative.StaleReason, c.Reason);
    }

    [Fact]
    public void A_missing_library_or_sparkle_is_reported_with_the_command_to_build_it()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("the probe reports macOS-only first elsewhere");
        Capability c = StemUpdaterNative.Probe(() => throw new DllNotFoundException("libstemupdater.dylib"));
        Assert.False(c.Supported);
        Assert.Contains("native/shim/stemupdater-mac/build.sh", c.Reason);
    }

    /// <summary>Sparkle.framework's binary at the version native/build/fetch-sparkle.sh pins.</summary>
    private static string SparkleBinary()
    {
        string native = NativeDir();
        string script = File.ReadAllText(Path.Combine(native, "build", "fetch-sparkle.sh"));
        string version = Regex.Match(script, "^SPARKLE_VERSION=\"([^\"]+)\"", RegexOptions.Multiline).Groups[1].Value;
        string binary = Path.Combine(native, "artifacts", "sparkle", version, "Sparkle.framework", "Sparkle");
        Assert.True(File.Exists(binary), $"Sparkle {version} is not fetched ({binary}); run native/shim/stemupdater-mac/build.sh");
        return binary;
    }

    private static string NativeDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) return dir.FullName;
        throw new InvalidOperationException("native/StemSplitter.slnx was not found above the test assembly");
    }
}
