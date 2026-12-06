using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels.Tests;

/// <summary>The Settings language menu, and core sentences shown in the display language through the bus.</summary>
public class LanguageTests
{
    private sealed class Bus : ICommandBus
    {
        public string? Language { get; set; }
        public List<(string Name, JsonElement Args)> Asked { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Asked.Add((name, args));
            object result = name switch
            {
                "settings.get" => new { firstRunDone = true, language = Language },
                "doctor" => new
                {
                    tier = "gpu", tierSentence = "Fast.", engine = "coreml", modelId = "htdemucs",
                    model = new { ok = true, summary = "ready" }, ffmpeg = new { ok = true, summary = "installed" }, audio = new { ok = true, summary = "plays" },
                },
                "devices.list" => new { devices = Array.Empty<object>() },
                "models.list" => new { models = Array.Empty<object>() },
                "settings.set" => new { },
                "fail" => new { error = new { message = CoreText.Format("Settings.LanguageUnknown", "xx", "en, de"), detail = "raw" } },
                "echo" => new { id = CoreText.Format("Settings.LanguageUnknown", "id", "x"), sentence = CoreText.Format("Settings.LanguageUnknown", "yy", "fr") },
                _ => new { },
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(result, BusClient.Json));
        }
    }

    [Fact]
    public async Task Settings_reads_the_language_and_saves_a_new_choice_for_the_next_launch()
    {
        var bus = new Bus { Language = "de" };
        var settings = new SettingsViewModel(new BusClient(bus), _ => { });
        Assert.Equal(["system", "en", "fr", "de", "es", "ja", "zh-Hans"], settings.Languages.Select(l => l.Code));
        Assert.Equal("Deutsch", settings.Languages.Single(l => l.Code == "de").Name);

        await settings.Check();
        Assert.Equal("de", settings.SelectedLanguage!.Code);
        Assert.False(settings.LanguageRestartNeeded);
        Assert.DoesNotContain(bus.Asked, a => a.Name == "settings.set"); // reading is not a change

        settings.SelectedLanguage = settings.Languages.Single(l => l.Code == "ja");
        var set = Assert.Single(bus.Asked, a => a.Name == "settings.set");
        Assert.Equal("ja", set.Args.GetProperty("language").GetString());
        Assert.True(settings.LanguageRestartNeeded);
    }

    [Fact]
    public async Task No_language_setting_means_following_the_system()
    {
        var settings = new SettingsViewModel(new BusClient(new Bus()), _ => { });
        await settings.Check();
        Assert.Equal(UiLanguages.System, settings.SelectedLanguage!.Code);
    }

    [Fact]
    public async Task Core_sentences_from_the_bus_show_in_the_display_language_but_machine_fields_do_not()
    {
        var client = new BusClient(new Bus());
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(PseudoLocale.Name);
            var failed = await client.RunAsync<JsonElement>("fail", ct: TestContext.Current.CancellationToken);
            Assert.StartsWith("[xx ", failed.Error);
            Assert.Equal("raw", failed.ErrorDetail);

            var echo = await client.RunAsync<JsonElement>("echo", ct: TestContext.Current.CancellationToken);
            Assert.StartsWith("[yy ", echo.Value.GetProperty("sentence").GetString());
            Assert.StartsWith("id is not", echo.Value.GetProperty("id").GetString()); // ids are never touched
        }
        finally { CultureInfo.CurrentUICulture = before; }

        var english = await client.RunAsync<JsonElement>("fail", ct: TestContext.Current.CancellationToken);
        Assert.Equal("xx is not a language Stem Splitter knows. Use system or one of: en, de.", english.Error);
    }

    [Fact]
    public void Plural_and_number_formats_follow_the_display_culture()
    {
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            var now = DateTimeOffset.UtcNow;
            Assert.Equal("vor 12 Minuten", Display.Format.Ago(now.AddMinutes(-12), now)); // the German catalog's plural words
            Assert.Equal("8,6 s", Display.Format.Delay(8.6)); // German digits
            Assert.Equal("+3,5", Display.Format.Db(3.5));
            Assert.Equal("0:07,4", Display.Format.Elapsed(7.4));
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before; }
        Assert.Equal("1 minute ago", Display.Format.Ago(DateTimeOffset.UtcNow.AddSeconds(-90), DateTimeOffset.UtcNow));
        Assert.Equal("Bass", Display.Format.StemLabel("bass"));
        Assert.Equal("Cowbell", Display.Format.StemLabel("cowbell"));
    }
}
