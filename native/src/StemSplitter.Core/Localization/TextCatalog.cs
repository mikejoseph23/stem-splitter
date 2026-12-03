using System.Collections;
using System.Globalization;
using System.Resources;

namespace StemSplitter.Core.Localization;

/// <summary>
/// One <c>.resx</c> catalog: English (the neutral resources, the source every translation is made from) plus whatever
/// satellite languages are built. Lookups name the culture every time; nothing here reads or sets the thread's culture.
/// </summary>
/// <remarks>
/// A key that is not in the catalog returns <c>⟦key⟧</c>, so a typo shows on screen and in tests instead of throwing.
/// Under the <see cref="PseudoLocale"/> a string with no satellite of its own is pseudo-localized from the English.
/// </remarks>
public sealed class TextCatalog
{
    private readonly ResourceManager _resources;

    /// <param name="baseName">The resources' manifest name (<c>StemSplitter.Core.Localization.CoreStrings</c>).</param>
    /// <param name="assembly">The assembly the <c>.resx</c> is embedded in.</param>
    public TextCatalog(string baseName, System.Reflection.Assembly assembly) =>
        _resources = new ResourceManager(baseName, assembly);

    /// <summary>The English text of <paramref name="key"/>, never translated.</summary>
    public string English(string key) => _resources.GetString(key, CultureInfo.InvariantCulture) ?? Missing(key);

    /// <summary>True when the catalog has <paramref name="key"/>.</summary>
    public bool Contains(string key) => _resources.GetString(key, CultureInfo.InvariantCulture) is not null;

    /// <summary>The text of <paramref name="key"/> in <paramref name="culture"/>, falling back to English.</summary>
    public string Get(string key, CultureInfo culture)
    {
        string english = English(key);
        if (culture.Equals(CultureInfo.InvariantCulture)) return english;
        string text = _resources.GetString(key, culture) ?? english;
        return PseudoLocale.Is(culture) && text == english ? PseudoLocale.Transform(english) : text;
    }

    /// <summary><see cref="Get"/>, formatted with <paramref name="args"/> in <paramref name="culture"/>.</summary>
    public string Format(string key, CultureInfo culture, params object?[] args) => SafeFormat(culture, Get(key, culture), args);

    /// <summary>
    /// The counted form of <paramref name="key"/> (<c>key.One</c> or <c>key.Other</c>, by <see cref="PluralRules"/>),
    /// formatted with the count as <c>{0}</c> and <paramref name="more"/> after it.
    /// </summary>
    public string Plural(string key, CultureInfo culture, long count, params object?[] more)
    {
        // The rule is the display language's; the pseudo-locale has English's forms.
        var rules = PseudoLocale.Is(culture) ? CultureInfo.InvariantCulture : culture;
        string form = $"{key}.{PluralRules.Category(rules, count)}";
        object?[] args = [count, .. more];
        return SafeFormat(culture, Get(form, culture), args);
    }

    /// <summary>Every key and its English text.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> EnglishEntries()
    {
        var set = _resources.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true);
        var list = new List<KeyValuePair<string, string>>();
        if (set is null) return list;
        foreach (DictionaryEntry entry in set)
            if (entry.Key is string k && entry.Value is string v) list.Add(new(k, v));
        list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return list;
    }

    /// <summary>A format that cannot throw: a translation with a broken placeholder shows unformatted, not a crash.</summary>
    public static string SafeFormat(CultureInfo culture, string template, object?[] args)
    {
        if (args.Length == 0 && !template.Contains('{', StringComparison.Ordinal)) return template;
        try { return string.Format(culture, template, args); }
        catch (FormatException) { return template; }
    }

    private static string Missing(string key) => $"⟦{key}⟧";
}
