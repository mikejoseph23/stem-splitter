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
    public static string ThisComputer(PlatformKind os) => os == PlatformKind.MacOS ? "this Mac" : "this computer";

    /// <summary><see cref="ThisComputer(PlatformKind)"/> for this OS.</summary>
    public static string ThisComputer() => ThisComputer(Current);

    /// <summary>"This Mac" or "This computer", to start a sentence.</summary>
    public static string ThisComputerCapitalized(PlatformKind os) => os == PlatformKind.MacOS ? "This Mac" : "This computer";

    /// <summary><see cref="ThisComputerCapitalized(PlatformKind)"/> for this OS.</summary>
    public static string ThisComputerCapitalized() => ThisComputerCapitalized(Current);

    /// <summary>The OS file manager: Finder, File Explorer, or "the file manager".</summary>
    public static string FileManager(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => "Finder",
        PlatformKind.Windows => "File Explorer",
        _ => "the file manager",
    };

    /// <summary>Where the output device is chosen.</summary>
    public static string SoundSettings(PlatformKind os) => os switch
    {
        PlatformKind.MacOS => "System Settings",
        PlatformKind.Windows => "Windows Settings (System, Sound)",
        _ => "the system's sound settings",
    };

    /// <summary>The sentence when the OS has the microphone switched off for the app.</summary>
    public static string MicrophoneDenied(PlatformKind os) => os switch
    {
        PlatformKind.Windows =>
            "Microphone access is turned off for Stem Splitter. Allow it in Windows Settings (Privacy & security, Microphone: turn on Microphone access and Let desktop apps access your microphone), then try again.",
        _ =>
            "Microphone access is turned off for Stem Splitter. Allow it in the system's privacy settings (on a Mac: System Settings, Privacy & Security, Microphone), then try again.",
    };

    /// <summary>The sentence when the OS has capturing other apps' audio switched off for the app.</summary>
    public static string SystemAudioDenied(PlatformKind os) => os switch
    {
        PlatformKind.Windows =>
            "Windows did not let Stem Splitter capture audio from other apps. Check that the app is still playing, then try again.",
        _ =>
            "Stem Splitter is not allowed to capture audio from other apps. Allow it in the system's privacy settings (on a Mac: System Settings, Privacy & Security, Screen & System Audio Recording), then try again.",
    };

    /// <summary>The live picker's sentence when system audio was refused (it names the switch to turn on).</summary>
    public static string SystemAudioDeniedHint(PlatformKind os) => os switch
    {
        PlatformKind.Windows =>
            "Windows did not let Stem Splitter capture audio. Check that the app is still playing, then try again.",
        _ =>
            "Stem Splitter is not allowed to capture audio. Open System Settings, Privacy & Security, Screen & System Audio Recording, and turn on Stem Splitter.",
    };

    /// <summary>The live picker's sentence when the microphone was refused.</summary>
    public static string MicrophoneDeniedHint(PlatformKind os) => os switch
    {
        PlatformKind.Windows =>
            "Stem Splitter is not allowed to use input devices. Open Windows Settings, Privacy & security, Microphone, and turn on Let desktop apps access your microphone.",
        _ =>
            "Stem Splitter is not allowed to use input devices. Open System Settings, Privacy & Security, Microphone, and turn on Stem Splitter.",
    };
}
