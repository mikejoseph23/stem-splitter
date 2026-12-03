using System.Globalization;

namespace StemSplitter.Core.Localization;

/// <summary>
/// Which plural form a count takes, for the app's languages (the CLDR cardinal rules, whole numbers only). A counted
/// string has two catalog entries, <c>Key.One</c> and <c>Key.Other</c>; languages without a singular (Japanese,
/// Chinese) set both to the same text.
/// </summary>
public static class PluralRules
{
    /// <summary>The catalog suffix for the singular form.</summary>
    public const string One = "One";

    /// <summary>The catalog suffix for every other count.</summary>
    public const string Other = "Other";

    /// <summary><see cref="One"/> or <see cref="Other"/> for <paramref name="count"/> in <paramref name="culture"/>.</summary>
    public static string Category(CultureInfo culture, long count)
    {
        string language = culture.TwoLetterISOLanguageName;
        return language switch
        {
            "ja" or "zh" or "ko" => Other,
            "fr" => count is 0 or 1 ? One : Other,
            _ => count == 1 ? One : Other,
        };
    }
}
