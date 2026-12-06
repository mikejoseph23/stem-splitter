using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>Whether M4A export is offered: the OS, the shim's version, and whether the OS has an AAC encoder.</summary>
public class EncoderProbeTests
{
    [Fact]
    public void Linux_has_no_OS_encoder_and_says_so_in_a_sentence()
    {
        var linux = new ShimPlatformEncoder(PlatformKind.Linux, () => throw new InvalidOperationException("never probed"), () => 1);
        Assert.False(linux.M4a.Supported);
        Assert.EndsWith(".", linux.M4a.Reason);
        Assert.Throws<NotSupportedException>(() => linux.EncodeM4a([], 2, 44100, Path.Combine(Path.GetTempPath(), "x.m4a"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_stale_library_or_a_missing_encoder_switches_M4A_off_with_a_reason()
    {
        var stale = new ShimPlatformEncoder(PlatformKind.MacOS, () => StemAudioNative.AbiVersion - 1, () => 1);
        Assert.False(stale.M4a.Supported);
        Assert.Contains("out of date", stale.M4a.Reason);

        var none = new ShimPlatformEncoder(PlatformKind.Windows, () => StemAudioNative.AbiVersion, () => 0);
        Assert.False(none.M4a.Supported);
        Assert.False(string.IsNullOrEmpty(none.M4a.Reason));
        Assert.Equal(192_000, none.M4aBitsPerSecond);
    }

}
