using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StemSplitter.Core.Localization;

/// <summary>
/// Shows a core sentence in the user's language. The core speaks English (<see cref="CoreText"/>), and its sentences reach
/// the app through the same JSON the CLI and MCP read, so they carry no key. This recognizes an English sentence by the
/// catalog template it was formatted from, takes its arguments back out, translates the arguments that are themselves
/// core sentences, and formats the translated template with them in the target culture. A sentence that matches no
/// template (a file name, an OS message, something not yet in the catalog) comes back unchanged.
/// </summary>
/// <remarks>
/// <para>Numbers inside a placeholder with a format (<c>{0:0.0}</c>) are formatted again for the target culture. A
/// counted template (<c>Key.One</c>, <c>Key.Other</c>) picks the target language's form for the count in <c>{0}</c>.</para>
/// <para>Where two templates match, the one with more literal text wins. Templates with fewer than three literal
/// letters are never matched (a bare <c>{0}</c> would match anything).</para>
/// </remarks>
public sealed class SentenceTranslator
{
    private const int MaxDepth = 3;
    private const int CacheLimit = 4096;

    private readonly TextCatalog _catalog;
    private readonly Lazy<IReadOnlyList<Entry>> _entries;
    private readonly ConcurrentDictionary<(string Culture, string Text), string> _cache = new();

    public SentenceTranslator(TextCatalog catalog)
    {
        _catalog = catalog;
        _entries = new Lazy<IReadOnlyList<Entry>>(Build, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary><paramref name="english"/> in <paramref name="culture"/>, or unchanged when it is not a catalog sentence.</summary>
    public string Translate(string? english, CultureInfo culture)
    {
        if (string.IsNullOrEmpty(english)) return english ?? string.Empty;
        if (IsEnglish(culture)) return english;
        if (_cache.TryGetValue((culture.Name, english), out var hit)) return hit;
        string result = Translate(english, culture, 0);
        if (_cache.Count >= CacheLimit) _cache.Clear();
        _cache[(culture.Name, english)] = result;
        return result;
    }

    /// <summary>The catalog key <paramref name="english"/> was formatted from, or null (tests, and the literal-string check).</summary>
    public string? KeyOf(string english) => Match(english)?.Entry.Key;

    private static bool IsEnglish(CultureInfo culture) =>
        culture.Equals(CultureInfo.InvariantCulture) || culture.TwoLetterISOLanguageName == "en" && !PseudoLocale.Is(culture);

    private string Translate(string english, CultureInfo culture, int depth)
    {
        if (depth > MaxDepth) return english;
        var found = Match(english);
        if (found is not { } m) return english;

        var template = m.Entry.Template;
        var args = new object?[template.ArgumentCount];
        foreach (var part in template.Parts)
        {
            if (!part.IsPlaceholder || args[part.Index] is not null) continue;
            string captured = m.Groups[part.Index];
            args[part.Index] = part.Format is { Length: > 0 } format && Reformat(captured, format, culture) is { } number
                ? number
                : Translate(captured, culture, depth + 1);
        }

        string key = m.Entry.Key;
        if (m.Entry.PluralBase is { } baseKey
            && args.Length > 0 && long.TryParse(args[0] as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
        {
            var rules = PseudoLocale.Is(culture) ? CultureInfo.InvariantCulture : culture;
            key = $"{baseKey}.{PluralRules.Category(rules, count)}";
        }
        return TextCatalog.SafeFormat(culture, _catalog.Get(key, culture), args);
    }

    /// <summary>
    /// A number formatted again for the target culture, when the placeholder's format is a decimal one (<c>0.0</c>,
    /// <c>N1</c>, <c>F2</c>) and the text is an invariant number; otherwise null (hex, dates and text stay as they came).
    /// </summary>
    private static string? Reformat(string captured, string format, CultureInfo culture)
    {
        bool numeric = format.All(c => c is '0' or '#' or '.' or ',' or '%') || format.Length <= 3 && format[0] is 'N' or 'F' or 'n' or 'f' or 'P' or 'p';
        if (!numeric || !double.TryParse(captured, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;
        try { return number.ToString(format, culture); }
        catch (FormatException) { return null; }
    }

    private (Entry Entry, string[] Groups)? Match(string text)
    {
        foreach (var e in _entries.Value)
        {
            if (!text.Contains(e.Anchor, StringComparison.Ordinal)) continue;
            var m = e.Pattern.Match(text);
            if (!m.Success) continue;
            var groups = new string[e.Template.ArgumentCount];
            for (int i = 0; i < groups.Length; i++)
                groups[i] = m.Groups[$"a{i}"] is { Success: true } g ? g.Value : string.Empty;
            return (e, groups);
        }
        return null;
    }

    private IReadOnlyList<Entry> Build()
    {
        var list = new List<Entry>();
        foreach (var (key, english) in _catalog.EnglishEntries())
        {
            var template = TextTemplate.Parse(english);
            int letters = template.Parts.Where(p => !p.IsPlaceholder).Sum(p => p.Text.Count(char.IsLetter));
            if (letters < 3) continue;

            var pattern = new StringBuilder("^");
            var seen = new HashSet<int>();
            foreach (var part in template.Parts)
            {
                if (!part.IsPlaceholder) pattern.Append(Regex.Escape(part.Text));
                else if (seen.Add(part.Index)) pattern.Append($"(?<a{part.Index}>.*?)");
                else pattern.Append($"\\k<a{part.Index}>");
            }
            pattern.Append('$');
            string anchor = template.Parts.Where(p => !p.IsPlaceholder).OrderByDescending(p => p.Text.Length).First().Text;
            string? pluralBase = key.EndsWith("." + PluralRules.One, StringComparison.Ordinal) ? key[..^(PluralRules.One.Length + 1)]
                : key.EndsWith("." + PluralRules.Other, StringComparison.Ordinal) ? key[..^(PluralRules.Other.Length + 1)]
                : null;
            list.Add(new Entry(key, template, new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant),
                anchor, template.LiteralLength, pluralBase));
        }
        // Most specific first: more literal text means a closer match.
        list.Sort((a, b) => b.Literal.CompareTo(a.Literal));
        return list;
    }

    private sealed record Entry(string Key, TextTemplate Template, Regex Pattern, string Anchor, int Literal, string? PluralBase);
}
