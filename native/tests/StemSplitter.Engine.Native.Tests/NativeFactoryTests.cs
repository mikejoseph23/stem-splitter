#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>The coreml factory's checks; none of these load Core ML or need a model.</summary>
public class NativeFactoryTests : IDisposable
{
    private readonly TempPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private static ModelEntry Entry(params string[] files) => new(
        "htdemucs", NativeWindowModel.EngineKind, new[] { "drums", "bass", "other", "vocals" }, 44100, 2, 343980,
        files.Select(f => new ModelFileEntry(f, "file:///x.zip", Manifests.DummySha, 1, ModelFileEntry.Zip)).ToArray(), null);

    private static NativeWindowModelFactory Factory(string? probe = null) => new(null, null, () => probe);

    [Fact]
    public async Task An_installed_package_on_a_supported_mac_is_runnable()
    {
        if (NativeWindowModelFactory.PlatformProblem() is not null) return; // only meaningful where Core ML exists
        string dir = Manifests.FakeInstall(_paths);

        var check = await Factory().CheckAsync(Entry("htdemucs.net.mlpackage"), dir, default);

        Assert.True(check.Supported, check.Reason);
    }

    [Fact]
    public async Task A_missing_library_is_named_with_the_command_that_builds_it()
    {
        string dir = Manifests.FakeInstall(_paths);
        var check = await Factory("The Core ML engine library (libstemmodel.dylib) is not built; run native/shim/stemmodel-mac/build.sh.")
            .CheckAsync(Entry("htdemucs.net.mlpackage"), dir, default);

        Assert.False(check.Supported);
        Assert.Contains(NativeWindowModelFactory.PlatformProblem() ?? "build.sh", check.Reason);
    }

    [Fact]
    public async Task An_entry_without_exactly_one_package_is_refused()
    {
        if (NativeWindowModelFactory.PlatformProblem() is not null) return;
        string dir = Manifests.FakeInstall(_paths);

        var none = await Factory().CheckAsync(Entry("htdemucs.net.onnx"), dir, default);
        var two = await Factory().CheckAsync(Entry("a.mlpackage", "b.mlpackage"), dir, default);

        Assert.Contains("no .mlpackage", none.Reason);
        Assert.Contains("more than one", two.Reason);
    }

    [Fact]
    public async Task A_package_that_is_not_on_disk_is_not_runnable()
    {
        if (NativeWindowModelFactory.PlatformProblem() is not null) return;
        string dir = Directory.CreateDirectory(Path.Combine(_paths.ModelsRoot, "htdemucs")).FullName;

        var check = await Factory().CheckAsync(Entry("htdemucs.net.mlpackage"), dir, default);

        Assert.False(check.Supported);
        Assert.Contains("not installed", check.Reason);
    }

    [Fact]
    public void Off_macOS_or_off_Apple_Silicon_the_reason_is_one_sentence()
    {
        string? problem = NativeWindowModelFactory.PlatformProblem();
        if (OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            && OperatingSystem.IsMacOSVersionAtLeast(15))
            Assert.Null(problem);
        else
            Assert.EndsWith(".", problem);
    }

    [Fact]
    public void Create_without_a_package_throws_a_readable_engine_exception()
    {
        var ex = Assert.Throws<EngineException>(() => Factory().Create(Entry(), _paths.Root));
        Assert.Contains(NativeWindowModelFactory.PlatformProblem() ?? "no .mlpackage", ex.Message);
    }

    [Fact]
    public void The_shim_probe_on_this_machine_says_built_or_names_the_build_command()
    {
        // The fast lane builds the shim first on a Mac; anywhere else the probe must explain itself.
        string? probe = CoreMLInterop.Probe();
        if (probe is not null) Assert.Contains("native/shim/stemmodel-mac/build.sh", probe);
    }

    [Theory]
    [InlineData(System.Runtime.InteropServices.Architecture.Arm64)]
    [InlineData(System.Runtime.InteropServices.Architecture.X64)] // Intel Macs run it since M23 (a 2017 iMac: 3.4x)
    public void Apple_Silicon_and_Intel_on_macOS_14_or_later_are_supported(System.Runtime.InteropServices.Architecture arch)
    {
        Assert.Null(NativeWindowModelFactory.PlatformProblem(isMacOS: true, arch, atLeastMinimumMacOS: true));
    }

    [Fact]
    public void Older_macOS_other_architectures_and_other_systems_are_refused_with_a_reason()
    {
        Assert.Contains("macOS 14", NativeWindowModelFactory.PlatformProblem(true, System.Runtime.InteropServices.Architecture.Arm64, false));
        Assert.Contains("only on macOS", NativeWindowModelFactory.PlatformProblem(false, System.Runtime.InteropServices.Architecture.X64, true));
        Assert.NotNull(NativeWindowModelFactory.PlatformProblem(true, System.Runtime.InteropServices.Architecture.X86, true));
    }
}
