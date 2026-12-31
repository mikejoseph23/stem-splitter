using System.Globalization;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Localization;

namespace StemSplitter.ViewModels.Localization;

/// <summary>
/// Everything the window says, in the display language: the app's own words from <c>Localization/UiStrings.resx</c>
/// (views and view models), and the core's English sentences translated by <see cref="SentenceTranslator"/>.
/// </summary>
/// <remarks>
/// The language is <see cref="CultureInfo.CurrentUICulture"/>, which the app sets once at launch, before the window is
/// built (the Settings choice, else the system's); numbers and dates follow <see cref="CultureInfo.CurrentCulture"/>.
/// Changing the language takes effect at the next launch. Keys and texts are fixed; no state is kept here beyond the
/// catalogs and the translator's cache.
/// </remarks>
public static class UiText
{
    /// <summary>The app's own catalog.</summary>
    public static TextCatalog Catalog { get; } = new("StemSplitter.ViewModels.Localization.UiStrings", typeof(UiText).Assembly);

    /// <summary>Recognizes the core's English sentences and shows them in the display language.</summary>
    public static SentenceTranslator CoreSentences { get; } = new(CoreText.Catalog);

    /// <summary>The text of <paramref name="key"/> in the display language.</summary>
    public static string Get(string key) => Catalog.Get(key, CultureInfo.CurrentUICulture);

    /// <summary><see cref="Get"/> with its placeholders filled; numbers and dates in the display culture.</summary>
    public static string Format(string key, params object?[] args) =>
        TextCatalog.SafeFormat(CultureInfo.CurrentCulture, Catalog.Get(key, CultureInfo.CurrentUICulture), args);

    /// <summary>
    /// The counted form of <paramref name="key"/> (<c>key.One</c> or <c>key.Other</c> in the catalog) with
    /// <paramref name="count"/> as <c>{0}</c> and <paramref name="more"/> after it.
    /// </summary>
    public static string Plural(string key, long count, params object?[] more)
    {
        var ui = CultureInfo.CurrentUICulture;
        var rules = PseudoLocale.Is(ui) ? CultureInfo.InvariantCulture : ui;
        object?[] args = [count, .. more];
        return TextCatalog.SafeFormat(CultureInfo.CurrentCulture, Catalog.Get($"{key}.{PluralRules.Category(rules, count)}", ui), args);
    }

    /// <summary>A sentence from the core (an error, a capability's reason, a notice) in the display language.</summary>
    public static string Core(string? english) => CoreSentences.Translate(english, CultureInfo.CurrentUICulture);

    /// <summary>
    /// The message says that the model isn't set up, in English or as shown. The player's state and a refusal carry only a
    /// sentence, so the sentence is what every way to ask for a split has in common.
    /// </summary>
    public static bool IsModelNotSetUp(string? message) => message is not null
        && (message == EngineException.ModelNotSetUpSentence || message == Core(EngineException.ModelNotSetUpSentence));

    /// <summary><see cref="Core(string?)"/> that keeps null as null.</summary>
    public static string? CoreOrNull(string? english) => english is null ? null : Core(english);
}
