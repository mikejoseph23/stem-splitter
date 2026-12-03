using StemSplitter.Core.Localization;
namespace StemSplitter.Core.Platform;

/// <summary>
/// The words that differ per OS in sentences users read: what to call the computer, and where its settings are. The macOS
/// words are the ones the Mac app has always used; Windows gets its own; anything else gets words that are true everywhere.
/// Every method takes the OS so tests can ask for each; <see cref="Current"/> is the one this process runs on.
/// </summary>
public static class PlatformWording
{
    /// <summary>The OS this process runs on.</summary>
    public static PlatformKind Current { get; } =
        OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux;

    /// <summary>"this Mac" on macOS, "this computer" elsewhere (lower case, for the middle of a sentence).</summary>
    public static string ThisComputer(PlatformKind os) => CoreText.Get(os == PlatformKind.MacOS ? "Platform.ThisComputer.Mac" : "Platform.ThisComputer.Other");

    /// <summary><see cref="ThisComputer(PlatformKind)"/> for this OS.</summary>
    public static string ThisComputer() => ThisComputer(Current);

    /// <summary>"This Mac" or "This computer", to start a sentence.</summary>
    public static string ThisComputerCapitalized(PlatformKind os) =>
        CoreText.Get(os == PlatformKind.MacOS ? "Platform.ThisComputerCapitalized.Mac" : "Platform.ThisComputerCapitalized.Other");

    /// <summary><see cref="ThisComputerCapitalized(PlatformKind)"/> for this OS.</summary>
    public static string ThisComputerCapitalized() => ThisComputerCapitalized(Current);

    /// <summary>The OS file manager: Finder, File Explorer, or "the file manager".</summary>
    public static string FileManager(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => CoreText.Get("Platform.FileManager.Mac"),
        PlatformKind.Windows => CoreText.Get("Platform.FileManager.Windows"),
        _ => CoreText.Get("Platform.FileManager.Other"),
    };

    /// <summary>Where the output device is chosen.</summary>
    public static string SoundSettings(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => CoreText.Get("Platform.SoundSettings.Mac"),
        PlatformKind.Windows => CoreText.Get("Platform.SoundSettings.Windows"),
        _ => CoreText.Get("Platform.SoundSettings.Other"),
    };

    /// <summary>The sentence when the OS has the microphone switched off for the app.</summary>
    public static string MicrophoneDenied(PlatformKind os) => os switch
    {
        PlatformKind.Windows => CoreText.Get("Platform.MicrophoneDenied.Windows"),
        _ => CoreText.Get("Platform.MicrophoneDenied.Other"),
    };

    /// <summary>The sentence when the OS has capturing other apps' audio switched off for the app.</summary>
    public static string SystemAudioDenied(PlatformKind os) => os switch
    {
        PlatformKind.Windows => CoreText.Get("Platform.SystemAudioDenied.Windows"),
        _ => CoreText.Get("Platform.SystemAudioDenied.Other"),
    };

    /// <summary>The live picker's sentence when system audio was refused (it names the switch to turn on).</summary>
    public static string SystemAudioDeniedHint(PlatformKind os) => os switch
    {
        PlatformKind.Windows => CoreText.Get("Platform.SystemAudioDeniedHint.Windows"),
        _ => CoreText.Get("Platform.SystemAudioDeniedHint.Other"),
    };

    /// <summary>The live picker's sentence when the microphone was refused.</summary>
    public static string MicrophoneDeniedHint(PlatformKind os) => os switch
    {
        PlatformKind.Windows => CoreText.Get("Platform.MicrophoneDeniedHint.Windows"),
        _ => CoreText.Get("Platform.MicrophoneDeniedHint.Other"),
    };
}
