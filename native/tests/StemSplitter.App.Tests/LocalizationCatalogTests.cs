using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StemSplitter.App.Localization;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.App.Tests;

/// <summary>
/// The window's words all come from the three catalogs (Core, view models, views): every key the code names exists, every
/// entry has a translator comment, and no view or view model shows a literal sentence. Reads the source tree, so it runs
/// on the Mac fast lane (the Windows lane does not run App tests).
/// </summary>
public class LocalizationCatalogTests
{
    private static readonly string Src = Path.Combine(NativeRoot(), "src");

    private static string NativeRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "StemSplitter.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("native/StemSplitter.slnx was not found above " + AppContext.BaseDirectory);
    }

    private static IEnumerable<string> Files(string project, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Src, project), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    private static readonly Regex KeyLiteral = new("\"([A-Z][A-Za-z0-9]*(?:\\.[A-Za-z0-9]+)+)\"", RegexOptions.Compiled);

    private static readonly (string Accessor, TextCatalog Catalog)[] Accessors =
    [
        ("CoreText.", CoreText.Catalog),
        ("UiText.", UiText.Catalog),
        ("ViewText.", ViewText.Catalog),
        ("Observe(", ViewText.Catalog), // MainWindow: a task to watch, its log line, and the alert's key
    ];

    [Fact]
    public void Every_key_used_in_code_exists_in_its_catalog()
    {
        var missing = new List<string>();
        foreach (var project in Directory.GetDirectories(Src).Select(Path.GetFileName))
        {
            foreach (var file in Files(project!, "*.cs"))
            {
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                    var catalogs = Accessors.Where(a => lines[i].Contains(a.Accessor, StringComparison.Ordinal)).Select(a => a.Catalog).ToList();
                    if (catalogs.Count == 0) continue;
                    bool plural = lines[i].Contains(".Plural(", StringComparison.Ordinal);
                    foreach (Match m in KeyLiteral.Matches(lines[i]))
                    {
                        string key = m.Groups[1].Value;
                        bool found = catalogs.Any(c => c.Contains(key)
                            || plural && c.Contains(key + "." + PluralRules.One) && c.Contains(key + "." + PluralRules.Other));
                        if (!found) missing.Add($"{Path.GetFileName(file)}:{i + 1} {key}");
                    }
                }
            }
        }
        foreach (var file in Files("StemSplitter.App", "*.axaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\{l:Tr ([A-Za-z0-9.]+)\}"))
                if (!ViewText.Catalog.Contains(m.Groups[1].Value)) missing.Add($"{Path.GetFileName(file)} {m.Groups[1].Value}");
        }
        Assert.True(missing.Count == 0, "Keys used in code but missing from the catalog:\n" + string.Join("\n", missing));
    }

    [Theory]
    [InlineData("StemSplitter.Core/Localization/CoreStrings.resx")]
    [InlineData("StemSplitter.ViewModels/Localization/UiStrings.resx")]
    [InlineData("StemSplitter.App/Localization/ViewStrings.resx")]
    public void Every_entry_has_a_translator_comment_and_a_complete_plural(string catalog)
    {
        var data = XDocument.Load(Path.Combine(Src, catalog)).Root!.Elements("data").ToList();
        Assert.NotEmpty(data);
        var names = data.Select(d => (string)d.Attribute("name")!).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        var problems = new List<string>();
        foreach (var d in data)
        {
            string name = (string)d.Attribute("name")!;
            if (string.IsNullOrWhiteSpace((string?)d.Element("comment"))) problems.Add($"{name}: no comment");
            if (name.EndsWith("." + PluralRules.One, StringComparison.Ordinal) && !names.Contains(name[..^3] + PluralRules.Other))
                problems.Add($"{name}: no .Other form");
            var value = (string?)d.Element("value") ?? string.Empty;
            var t = TextTemplate.Parse(value);
            var used = t.Parts.Where(p => p.IsPlaceholder).Select(p => p.Index).ToHashSet();
            for (int i = 0; i < t.ArgumentCount; i++)
                if (!used.Contains(i)) problems.Add($"{name}: {{{i}}} is skipped");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // ---------------------------------------------------------------- no literal user-facing text

    private static readonly Regex AxamlTextAttribute = new(
        "(?<![\\w.])(Text|Content|Header|Title|ToolTip\\.Tip|Watermark|AutomationProperties\\.Name|PlaceholderText)=\"([^\"{][^\"]*)\"",
        RegexOptions.Compiled);

    /// <summary>Literal values that are not words to translate: the brand, key caps and symbols.</summary>
    private static readonly HashSet<string> AllowedLiterals = ["Stem Splitter", "L", "0", "1", "9", "←", "→", "⇧", "·", "−∞", "∞", "+", "–", "—", "?", "WAV", "M4A", "MP3"];

    [Fact]
    public void Views_contain_no_literal_user_facing_text()
    {
        var offenders = new List<string>();
        foreach (var file in Files("StemSplitter.App", "*.axaml"))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                // A block marked mock-only (the --mock switches) is for trying screens out, in English only: skip from the
                // element after the marker to its closing tag.
                if (line.Contains("<!-- i18n: mock-only -->", StringComparison.Ordinal) && i + 1 < lines.Length)
                {
                    i = EndOfElement(lines, i + 1);
                    continue;
                }
                foreach (Match m in AxamlTextAttribute.Matches(line))
                {
                    string value = m.Groups[2].Value;
                    if (!value.Any(char.IsLetter) || value.StartsWith("&#", StringComparison.Ordinal) || AllowedLiterals.Contains(value)) continue;
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1} {m.Groups[1].Value}=\"{value}\"");
                }
            }
        }
        Assert.True(offenders.Count == 0, "Literal text in views (use {l:Tr Key}):\n" + string.Join("\n", offenders));
    }

    /// <summary>The line that closes the element starting on <paramref name="start"/> (indentation-matched closing tag).</summary>
    private static int EndOfElement(string[] lines, int start)
    {
        string open = lines[start].TrimStart();
        var tag = Regex.Match(open, @"^<([\w:.]+)").Groups[1].Value;
        int indent = lines[start].Length - open.Length;
        for (int j = start; j < lines.Length; j++)
        {
            string t = lines[j].TrimStart();
            if (j == start && Regex.IsMatch(lines[j], @"/>\s*$") && !lines[j].Contains($"</{tag}", StringComparison.Ordinal)) return j;
            if (lines[j].Length - t.Length == indent && t.StartsWith($"</{tag}", StringComparison.Ordinal)) return j;
        }
        return lines.Length - 1;
    }

    /// <summary>A literal that reads as words: a capital, a word, a space and another word.</summary>
    private static readonly Regex SentenceLiteral = new("(?<![@\\w])\\$?\"([A-Z][a-z']+ [^\"]*)\"", RegexOptions.Compiled);

    /// <summary>Lines that may hold literal words: logs, exceptions for programmers, ids and proper names.</summary>
    private static readonly string[] AllowedOnLine =
    [
        "UiText.", "ViewText.", "CoreText.", "nameof(", "JsonPropertyName", "Debug.", "Trace.", "Log", "crashLog", "CrashLog",
        "\"Core ML\"", "\"ONNX Runtime\"", "\"Stem Splitter\"", "ArgumentException", "InvalidOperationException", "NotSupportedException",
        "Description(", "[Obsolete", "Observe(", "ReportFailure", "log.Write(",
    ];

    [Theory]
    [InlineData("StemSplitter.ViewModels")]
    [InlineData("StemSplitter.App")]
    public void View_models_and_view_code_contain_no_literal_sentences(string project)
    {
        var offenders = new List<string>();
        foreach (var file in Files(project, "*.cs"))
        {
            // The mock plays the core's part (English data, as the core would send it); the offline session is a test fixture.
            if (file.Contains(Path.DirectorySeparatorChar + "Mock" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.EndsWith("OfflineSession.cs", StringComparison.Ordinal) || file.EndsWith("CrashLog.cs", StringComparison.Ordinal)
                || file.EndsWith("DisplayLanguage.cs", StringComparison.Ordinal)) // font family names
                continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("///", StringComparison.Ordinal)) continue;
                if (AllowedOnLine.Any(a => line.Contains(a, StringComparison.Ordinal))) continue;
                foreach (Match m in SentenceLiteral.Matches(line))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1} \"{m.Groups[1].Value}\"");
            }
        }
        Assert.True(offenders.Count == 0, "Literal sentences (use the catalog):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_pseudo_locale_reaches_view_model_and_view_text()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(PseudoLocale.Name);
            Assert.StartsWith("[Šéţţîñĝš", UiText.Get("Settings.Heading"));
            Assert.StartsWith("[", ViewText.Get("Settings.NeedsSection"));
            Assert.StartsWith("[", UiText.Plural("Format.MinutesAgo", 5));
        }
        finally { CultureInfo.CurrentUICulture = before; }
        Assert.Equal("Settings", UiText.Get("Settings.Heading"));
        Assert.Equal("5 minutes ago", UiText.Plural("Format.MinutesAgo", 5));
        Assert.Equal("1 minute ago", UiText.Plural("Format.MinutesAgo", 1));
    }
}
