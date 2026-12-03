using System.Globalization;
using Avalonia.Media;
using StemSplitter.Core.Localization;

namespace StemSplitter.App.Localization;

/// <summary>
/// The window's language and fonts, chosen once at launch before anything is built: the <c>STEM_LANGUAGE</c> environment
/// variable (testing: <c>open -n --env STEM_LANGUAGE=qps-ploc …</c>), else the Settings choice, else the system's.
/// </summary>
internal static class DisplayLanguage
{
    /// <summary>The environment variable that overrides the setting for one launch.</summary>
    public const string EnvironmentVariable = "STEM_LANGUAGE";

    /// <summary>Sets the process's UI culture (catalog lookups) and culture (numbers, dates) for every thread.</summary>
    public static CultureInfo Apply(string? setting)
    {
        string? choice = Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } env ? env : setting;
        var ui = UiLanguages.Resolve(choice, CultureInfo.CurrentUICulture);
        // The pseudo-locale has no number formats of its own; numbers keep the system's.
        var formats = PseudoLocale.Is(ui) || ui.Equals(CultureInfo.CurrentUICulture) ? CultureInfo.CurrentCulture : ui;
        CultureInfo.DefaultThreadCurrentUICulture = ui;
        CultureInfo.DefaultThreadCurrentCulture = formats;
        CultureInfo.CurrentUICulture = ui;
        CultureInfo.CurrentCulture = formats;
        return ui;
    }

    /// <summary>
    /// The fonts for characters the UI fonts (Avenir Next, Segoe UI, Inter) do not have: the system's CJK fonts on macOS,
    /// Windows and Linux, the display language's own first so Japanese and Chinese each get their own forms of shared
    /// characters. Nothing is bundled; a family the system lacks is skipped.
    /// </summary>
    public static FontManagerOptions Fonts(CultureInfo ui)
    {
        string[] japanese = ["Hiragino Sans", "Hiragino Kaku Gothic ProN", "Yu Gothic UI", "Meiryo UI", "Noto Sans CJK JP"];
        string[] chinese = ["PingFang SC", "Hiragino Sans GB", "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "WenQuanYi Micro Hei"];
        string[] korean = ["Apple SD Gothic Neo", "Malgun Gothic", "Noto Sans CJK KR"];
        var order = ui.TwoLetterISOLanguageName switch
        {
            "ja" => japanese.Concat(chinese).Concat(korean),
            "ko" => korean.Concat(japanese).Concat(chinese),
            _ => chinese.Concat(japanese).Concat(korean),
        };
        return new FontManagerOptions
        {
            DefaultFamilyName = "fonts:Inter#Inter",
            FontFallbacks = order.Select(name => new FontFallback { FontFamily = new FontFamily(name) }).ToArray(),
        };
    }
}
