using System.Globalization;
using System.Text;

namespace StemSplitter.Core.Localization;

/// <summary>
/// The test language: every catalog string accented, about 40 percent longer and bracketed (<c>[Ŝéţţîñĝš ·····]</c>), so
/// a hard-coded string shows up plain and a clipped one loses its closing bracket. Generated from the English catalog
/// when it is shown; placeholders are kept as they are. A catalog file for <c>qps-ploc</c> (from a tool that writes its
/// own) is used as it is instead.
/// </summary>
public static class PseudoLocale
{
    /// <summary>The culture name (Windows' pseudo-locale name, which .NET accepts on every OS).</summary>
    public const string Name = "qps-ploc";

    /// <summary>True for the pseudo-locale.</summary>
    public static bool Is(CultureInfo culture) => string.Equals(culture.Name, Name, StringComparison.OrdinalIgnoreCase);

    private const string Plain = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Accented = "àƀçđéƒĝĥîĵķļɱñöƥʠŕšţûṽŵẋýžÀƁÇĐÉƑĜĤÎĴĶĻṀÑÖƤɊŔŠŢÛṼŴẊÝŽ";

    /// <summary>The pseudo form of a composite-format string; its placeholders are unchanged.</summary>
    public static string Transform(string template)
    {
        var parsed = TextTemplate.Parse(template);
        var parts = new List<TextTemplate.Part>(parsed.Parts.Count + 2);
        int letters = 0;
        foreach (var p in parsed.Parts)
        {
            if (p.IsPlaceholder) { parts.Add(p); continue; }
            var sb = new StringBuilder(p.Text.Length);
            foreach (char c in p.Text)
            {
                int at = Plain.IndexOf(c, StringComparison.Ordinal);
                sb.Append(at >= 0 ? Accented[at] : c);
                if (at >= 0) letters++;
            }
            parts.Add(p with { Text = sb.ToString() });
        }
        // About 40 percent longer (German runs about 30 percent over English), at least a little for short words.
        int pad = Math.Max(2, (int)Math.Ceiling(template.Length * 0.4) - 2);
        if (letters == 0) return template; // nothing a translator would touch (a bare placeholder, a symbol)
        parts.Insert(0, new TextTemplate.Part("[", -1, null));
        parts.Add(new TextTemplate.Part(" " + new string('·', pad) + "]", -1, null));
        return TextTemplate.Compose(parts);
    }
}
