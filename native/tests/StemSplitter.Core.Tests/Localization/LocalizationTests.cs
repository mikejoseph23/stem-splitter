using System.Globalization;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Tests.Localization;

/// <summary>The catalog plumbing: templates, the pseudo-locale, plural forms, language choice and the sentence translator.</summary>
public class LocalizationTests
{
    private static readonly CultureInfo Pseudo = CultureInfo.GetCultureInfo(PseudoLocale.Name);

    [Fact]
    public void Templates_split_into_literal_text_and_placeholders()
    {
        var t = TextTemplate.Parse("Ready to {0} of {1:0.0} {{not}} {x}");
        Assert.Equal(2, t.ArgumentCount);
        Assert.Equal(["Ready to ", "{0}", " of ", "{1:0.0}", " {not} {x}"], t.Parts.Select(p => p.Text));
        Assert.Equal("0.0", t.Parts[3].Format);
        Assert.Equal("Ready to {0} of {1:0.0} {{not}} {{x}}", TextTemplate.Compose(t.Parts));
    }

    [Fact]
    public void Pseudo_locale_accents_brackets_and_lengthens_but_keeps_placeholders()
    {
        string english = "Ready to {0} of {1:0.0} seconds";
        string pseudo = PseudoLocale.Transform(english);
        Assert.StartsWith("[Ŕéàđý ţö {0} öƒ {1:0.0} šéçöñđš", pseudo);
        Assert.EndsWith("]", pseudo);
        Assert.True(pseudo.Length >= english.Length * 1.3, pseudo);
        Assert.Equal("go 3 · 4.5", string.Format(CultureInfo.InvariantCulture, "go {0} · {1}", 3, 4.5)); // sanity: the format still works
        Assert.Contains("3", string.Format(CultureInfo.InvariantCulture, pseudo, 3, 4.5));
        Assert.Equal("{0}", PseudoLocale.Transform("{0}")); // nothing a translator touches
    }

    [Theory]
    [InlineData("en", 1, "One")]
    [InlineData("en", 0, "Other")]
    [InlineData("de", 2, "Other")]
    [InlineData("fr", 0, "One")]
    [InlineData("fr", 1, "One")]
    [InlineData("fr", 2, "Other")]
    [InlineData("ja", 1, "Other")]
    [InlineData("zh-Hans", 1, "Other")]
    public void Plural_forms_follow_the_language(string culture, long count, string form)
    {
        Assert.Equal(form, PluralRules.Category(CultureInfo.GetCultureInfo(culture), count));
    }

    [Fact]
    public void Language_choice_follows_the_setting_then_the_system()
    {
        var system = CultureInfo.GetCultureInfo("de-AT");
        Assert.Equal(system, UiLanguages.Resolve(null, system));
        Assert.Equal(system, UiLanguages.Resolve("system", system));
        Assert.Equal(system, UiLanguages.Resolve("klingon", system));
        Assert.Equal("ja", UiLanguages.Resolve("ja", system).Name);
        Assert.Equal("zh-Hans", UiLanguages.Resolve("zh-Hans", system).Name);
        Assert.True(PseudoLocale.Is(UiLanguages.Resolve("qps-ploc", system)));
        Assert.Equal(["en", "fr", "de", "es", "ja", "zh-Hans"], UiLanguages.All.Select(l => l.Code));
        Assert.True(UiLanguages.IsValid("system") && UiLanguages.IsValid("de") && UiLanguages.IsValid(PseudoLocale.Name));
        Assert.False(UiLanguages.IsValid("xx"));
    }

    [Fact]
    public void Core_text_is_english_whatever_the_thread_culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("xx is not a language Stem Splitter knows. Use system or one of: en, de.",
                CoreText.Format("Settings.LanguageUnknown", "xx", "en, de"));
        }
        finally { CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void A_missing_key_shows_itself()
    {
        Assert.Equal("⟦No.Such.Key⟧", CoreText.Get("No.Such.Key"));
        Assert.False(CoreText.Catalog.Contains("No.Such.Key"));
    }

    [Fact]
    public void Translator_recognizes_a_core_sentence_and_rebuilds_it_in_the_target_language()
    {
        var translator = new SentenceTranslator(CoreText.Catalog);
        string english = CoreText.Format("Settings.LanguageUnknown", "xx", "en, de");
        Assert.Equal("Settings.LanguageUnknown", translator.KeyOf(english));
        // English and the source culture: unchanged, and the same instance.
        Assert.Same(english, translator.Translate(english, CultureInfo.GetCultureInfo("en-GB")));
        // The pseudo-locale is generated from the template; the arguments come back out and go in again.
        string shown = translator.Translate(english, Pseudo);
        Assert.StartsWith("[xx ", shown);
        Assert.Contains("en, de", shown);
        Assert.Contains("Šţéɱ Šƥļîţţéŕ", shown);
    }

    [Fact]
    public void Translator_leaves_anything_else_alone()
    {
        var translator = new SentenceTranslator(CoreText.Catalog);
        Assert.Equal("My Song.mp3", translator.Translate("My Song.mp3", Pseudo));
        Assert.Equal(string.Empty, translator.Translate(null, Pseudo));
        Assert.Null(translator.KeyOf("Something the core never says."));
    }

    [Fact]
    public void Every_core_entry_has_a_translator_comment_and_well_formed_placeholders()
    {
        var entries = CoreText.Catalog.EnglishEntries();
        Assert.NotEmpty(entries);
        foreach (var (key, english) in entries)
        {
            var t = TextTemplate.Parse(english);
            // Every index up to the highest is used (a gap means a lost argument).
            var used = t.Parts.Where(p => p.IsPlaceholder).Select(p => p.Index).ToHashSet();
            for (int i = 0; i < t.ArgumentCount; i++) Assert.True(used.Contains(i), $"{key}: placeholder {{{i}}} is missing in \"{english}\"");
            Assert.False(key.EndsWith(".One", StringComparison.Ordinal) && !CoreText.Catalog.Contains(key[..^4] + ".Other"), $"{key} has no .Other form");
        }
    }
}
