using System.Globalization;

namespace StemSplitter.Core.Localization;

/// <summary>
/// The sentences the core says to a user (capabilities, errors, setup, permissions, notices), from
/// <c>Localization/CoreStrings.resx</c>. Always English, formatted with the invariant culture: the CLI, the MCP server, the
/// control socket and the logs read these, and they stay English and machine-stable whatever the computer's language.
/// </summary>
/// <remarks>
/// The app shows them in the user's language without the core knowing: <see cref="SentenceTranslator"/> recognizes an
/// English sentence from this catalog by its template and rebuilds it from the translated template. So every user-facing
/// sentence in the core, the platform layer, the engines and the host comes from here, whole, with placeholders (never
/// glued from fragments). Platform, engine and host code uses this catalog too: it is the one list of what the app's
/// back end can say.
/// </remarks>
public static class CoreText
{
    /// <summary>The catalog (English plus any built translations).</summary>
    public static TextCatalog Catalog { get; } = new("StemSplitter.Core.Localization.CoreStrings", typeof(CoreText).Assembly);

    /// <summary>The English text of <paramref name="key"/>.</summary>
    public static string Get(string key) => Catalog.English(key);

    /// <summary>The English text of <paramref name="key"/>, formatted with the invariant culture.</summary>
    public static string Format(string key, params object?[] args) =>
        TextCatalog.SafeFormat(CultureInfo.InvariantCulture, Catalog.English(key), args);
}
