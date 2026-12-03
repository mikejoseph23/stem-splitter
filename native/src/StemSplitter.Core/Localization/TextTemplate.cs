using System.Text;

namespace StemSplitter.Core.Localization;

/// <summary>
/// A catalog string in composite-format syntax (<c>"Ready to {0} of {1}"</c>, <c>"{0:0.0} seconds"</c>, <c>{{</c> for a
/// literal brace), split into its literal text and its placeholders. The translator and the pseudo-locale work on these
/// parts so a placeholder is never translated, accented or matched as text.
/// </summary>
public sealed class TextTemplate
{
    /// <summary>One part: literal text (<see cref="Index"/> is -1), or a placeholder with its index and its raw text.</summary>
    /// <param name="Text">The literal text, unescaped; for a placeholder, the placeholder as written (<c>{0:0.0}</c>).</param>
    /// <param name="Index">The argument index, or -1 for literal text.</param>
    /// <param name="Format">The placeholder's format string (<c>0.0</c>), or null.</param>
    public readonly record struct Part(string Text, int Index, string? Format)
    {
        /// <summary>True for a placeholder.</summary>
        public bool IsPlaceholder => Index >= 0;
    }

    private TextTemplate(string source, IReadOnlyList<Part> parts)
    {
        Source = source;
        Parts = parts;
    }

    /// <summary>The template as written.</summary>
    public string Source { get; }

    /// <summary>Literal text and placeholders, in order.</summary>
    public IReadOnlyList<Part> Parts { get; }

    /// <summary>The literal characters (placeholders left out).</summary>
    public int LiteralLength => Parts.Where(p => !p.IsPlaceholder).Sum(p => p.Text.Length);

    /// <summary>The highest placeholder index plus one.</summary>
    public int ArgumentCount => Parts.Where(p => p.IsPlaceholder).Select(p => p.Index + 1).DefaultIfEmpty(0).Max();

    /// <summary>Splits a composite-format string. A malformed one is read as literal text, so nothing throws.</summary>
    public static TextTemplate Parse(string source)
    {
        var parts = new List<Part>();
        var literal = new StringBuilder();
        int i = 0;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '{' && i + 1 < source.Length && source[i + 1] == '{') { literal.Append('{'); i += 2; continue; }
            if (c == '}' && i + 1 < source.Length && source[i + 1] == '}') { literal.Append('}'); i += 2; continue; }
            if (c == '{')
            {
                int close = source.IndexOf('}', i + 1);
                if (close > i && TryPlaceholder(source.AsSpan(i + 1, close - i - 1), out int index, out string? format))
                {
                    if (literal.Length > 0) { parts.Add(new Part(literal.ToString(), -1, null)); literal.Clear(); }
                    parts.Add(new Part(source[i..(close + 1)], index, format));
                    i = close + 1;
                    continue;
                }
            }
            literal.Append(c);
            i++;
        }
        if (literal.Length > 0) parts.Add(new Part(literal.ToString(), -1, null));
        return new TextTemplate(source, parts);
    }

    /// <summary>Writes parts back as a composite-format string (literal braces escaped again).</summary>
    public static string Compose(IEnumerable<Part> parts)
    {
        var sb = new StringBuilder();
        foreach (var p in parts)
            sb.Append(p.IsPlaceholder ? p.Text : p.Text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static bool TryPlaceholder(ReadOnlySpan<char> body, out int index, out string? format)
    {
        index = -1;
        format = null;
        int colon = body.IndexOf(':');
        var head = colon >= 0 ? body[..colon] : body;
        int comma = head.IndexOf(',');
        var number = comma >= 0 ? head[..comma] : head;
        if (number.Length == 0 || number.Length > 2) return false;
        foreach (char d in number) if (d is < '0' or > '9') return false;
        index = int.Parse(number, provider: System.Globalization.CultureInfo.InvariantCulture);
        if (colon >= 0) format = body[(colon + 1)..].ToString();
        return true;
    }
}
