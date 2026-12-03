using StemSplitter.Platform.Mac.Capture;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// The real <c>libstemcapture</c> loaded into the test process. Only the calls that need no permission and make no tap:
/// listing the audio processes, reading the permission state, looking for leftover taps. Creating a tap, or anything
/// that could raise a prompt, is done only by the app bundle (see <c>CaptureHardwareTests</c> in the CLI tests).
/// </summary>
[Hardware]
public class CaptureShimHardwareTests(ITestOutputHelper output)
{
    private static void MacOnly()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("Core Audio process taps are macOS only");
    }

    [Fact]
    public void The_library_loads_with_the_abi_this_assembly_expects()
    {
        MacOnly();
        var native = new MacCaptureNative();
        Assert.True(native.Availability.Supported, native.Availability.Reason);
    }

    [Fact]
    public void Core_Audio_processes_are_listed_with_app_names_and_the_current_users_flag()
    {
        MacOnly();
        var native = new MacCaptureNative();
        var processes = native.ListProcesses();
        foreach (var p in processes.Take(40)) output.WriteLine($"{p.ObjectId,5} pid {p.Pid,6} {(p.OwnedByUser ? "mine " : "other")} {(p.RunningOutput ? "out" : "   ")} {p.AppName}  [{p.AppId}]");
        Assert.NotEmpty(processes);
        Assert.All(processes.Where(p => p.Pid > 0), p => Assert.NotEqual("", p.AppId));
        Assert.Contains(processes, p => p.OwnedByUser);
    }

    [Fact]
    public void Permission_state_is_read_without_asking_and_no_leftover_taps_exist()
    {
        MacOnly();
        var native = new MacCaptureNative();
        output.WriteLine($"system audio: {native.SystemAudioState()}, microphone: {native.MicrophoneState()}");
        Assert.NotEqual(StemSplitter.Core.Platform.PermissionState.Unsupported, native.SystemAudioState());
        Assert.Equal(0, native.ReapDeadTaps());
        Assert.Equal(0, native.PublicTapCount());
    }
}
