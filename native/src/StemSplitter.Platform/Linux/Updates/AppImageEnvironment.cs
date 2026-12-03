namespace StemSplitter.Platform.Linux.Updates;

/// <summary>
/// What the AppImage's updater and desktop entry read from the outside world, in one value so tests can supply it.
/// </summary>
/// <param name="AppImagePath">
/// The AppImage file this process runs from: <c>$APPIMAGE</c>, which the AppImage runtime sets (null when the program was
/// started any other way, such as a dev build or an extracted AppImage).
/// </param>
/// <param name="DataHome">The XDG data folder where desktop entries and icons go (<c>$XDG_DATA_HOME</c>, else <c>~/.local/share</c>).</param>
/// <param name="ProgramFolder">The folder holding the program (inside the AppImage: <c>usr/bin</c> of its mounted image).</param>
/// <param name="SkipDesktopEntry">True when <c>STEM_NO_DESKTOP_ENTRY=1</c>: the app leaves the menu alone.</param>
public sealed record AppImageEnvironment(string? AppImagePath, string DataHome, string ProgramFolder, bool SkipDesktopEntry = false)
{
    /// <summary>The environment variable that turns the desktop entry off.</summary>
    public const string SkipDesktopEntryVariable = "STEM_NO_DESKTOP_ENTRY";

    /// <summary>The real process environment.</summary>
    public static AppImageEnvironment FromCurrentProcess() => From(Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory);

    /// <summary>The environment read through <paramref name="getVariable"/> (tests).</summary>
    public static AppImageEnvironment From(Func<string, string?> getVariable, string home, string programFolder)
    {
        string? Var(string name) => getVariable(name) is { Length: > 0 } v ? v : null;
        string dataHome = Var("XDG_DATA_HOME") is { } x && Path.IsPathRooted(x) ? x : Path.Combine(home, ".local", "share");
        return new AppImageEnvironment(Var("APPIMAGE"), dataHome, programFolder, Var(SkipDesktopEntryVariable) == "1");
    }
}
