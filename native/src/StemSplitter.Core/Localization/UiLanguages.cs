using System.Globalization;

namespace StemSplitter.Core.Localization;

/// <summary>One language the app can be shown in.</summary>
/// <param name="Code">The setting's value and the culture name (<c>de</c>, <c>zh-Hans</c>).</param>
/// <param name="NativeName">The language's name in itself, as a language menu shows it (<c>Deutsch</c>).</param>
public sealed record UiLanguage(string Code, string NativeName);

/// <summary>
/// The app's display languages and the one rule for choosing among them: the Settings choice when there is one, else the
/// system's language. The CLI, the MCP server and the logs are always English and never ask this.
/// </summary>
public static class UiLanguages
{
    /// <summary>The setting value meaning "follow the system" (also what a missing setting means).</summary>
    public const string System = "system";

    /// <summary>English, the source language.</summary>
    public const string English = "en";

    /// <summary>
    /// The languages, in menu order. Names are the languages' own and are not translated. A language listed here with no
    /// catalog built yet shows English (the resources fall back), which is what I1 ships.
    /// </summary>
    public static IReadOnlyList<UiLanguage> All { get; } =
    [
        new(English, "English"),
        new("fr", "Français"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("ja", "日本語"),
        new("zh-Hans", "简体中文"),
    ];

    /// <summary>The pseudo-locale, offered only to developers (<see cref="PseudoLocale"/>).</summary>
    public static UiLanguage Pseudo { get; } = new(PseudoLocale.Name, "Pseudo (testing)");

    /// <summary>True when <paramref name="code"/> is a value the setting accepts (a language, the pseudo-locale, or "system").</summary>
    public static bool IsValid(string? code) =>
        code is null || code.Length == 0 || string.Equals(code, System, StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, PseudoLocale.Name, StringComparison.OrdinalIgnoreCase)
        || All.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The culture to show the app in. <paramref name="choice"/> is the setting (a code, "system" or null);
    /// <paramref name="system"/> is the system's UI culture. Following the system keeps the system's own culture (so its
    /// number and date formats stay), and the catalogs fall back to English for a language that has none.
    /// </summary>
    public static CultureInfo Resolve(string? choice, CultureInfo system)
    {
        if (choice is null || choice.Length == 0 || string.Equals(choice, System, StringComparison.OrdinalIgnoreCase) || !IsValid(choice))
            return system;
        try { return CultureInfo.GetCultureInfo(choice); }
        catch (CultureNotFoundException) { return system; }
    }
}
