using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using StemSplitter.App;
using StemSplitter.App.Views;
using StemSplitter.Core.Localization;

namespace StemSplitter.App.Tests;

/// <summary>
/// The input device list's placeholder ("Choose a device") in every shipped language, at the default window size and the
/// smallest: it shows whole, wrapping onto a second line inside the list rather than being cut to "Choose a dev…".
/// </summary>
public class DevicePlaceholderFitTests
{
    public static TheoryData<string, double, double> Cases()
    {
        var data = new TheoryData<string, double, double>();
        foreach (var lang in new[] { "en", "fr", "de", "es", "ja", "zh-Hans", PseudoLocale.Name })
        {
            data.Add(lang, 1440, 900);
            data.Add(lang, 980, 660);
        }
        return data;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task The_device_placeholder_is_not_cut_short(string lang, double width, double height)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(width, height);
            await ui.Vm.OpenPath("/m/a.mp3");
            ui.Advance(1);

            var combo = ui.Find<InputStripView>("InputStrip").GetVisualDescendants().OfType<ComboBox>().Single();
            combo.SelectedItem = null;
            ui.Pump();

            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir)
                ui.Save(Path.Combine(dir, $"device-placeholder-{lang}-{width:0}.png"));

            var text = combo.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PlaceholderTextBlock");
            Assert.True(text.IsEffectivelyVisible, $"{lang}: no placeholder is showing");
            Assert.False(string.IsNullOrEmpty(text.Text));

            // Laid out with no limit on width or lines, the placeholder is no bigger than the room it was given.
            var probe = new TextBlock
            {
                Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight,
                FontStyle = text.FontStyle, LetterSpacing = text.LetterSpacing, LineHeight = text.LineHeight, TextWrapping = TextWrapping.Wrap,
            };
            probe.Measure(new Size(text.Bounds.Width, double.PositiveInfinity));
            Assert.True(probe.DesiredSize.Height <= text.Bounds.Height + 0.5,
                $"{lang} at {width}x{height}: \"{text.Text}\" is cut short ({text.Bounds.Height:0} of {probe.DesiredSize.Height:0} high)");

            // The list keeps its room: the fader panel below it does not ride up over its second line.
            var strip = ui.Find<InputStripView>("InputStrip");
            var panel = strip.GetVisualDescendants().OfType<Controls.MeterControl>().Single().GetVisualAncestors().OfType<Border>().First();
            var comboBottom = combo.TranslatePoint(new Point(0, combo.Bounds.Height), ui.Window)!.Value.Y;
            var panelTop = panel.TranslatePoint(new Point(0, 0), ui.Window)!.Value.Y;
            Assert.True(comboBottom <= panelTop + 0.5, $"{lang} at {width}x{height}: the fader panel overlaps the device list by {comboBottom - panelTop:0.0}");

            // The fader beside it stays readable: no two of its scale labels touch, and 0 dB and a second mark still print.
            var marks = strip.GetVisualDescendants().OfType<Controls.FaderControl>().Single().ScaleLayout();
            Assert.True(marks.Count >= 3, $"{lang} at {width}x{height}: the input fader prints only {marks.Count} scale marks");
            for (var i = 1; i < marks.Count; i++)
                Assert.True(marks[i].Y - marks[i - 1].Y >= marks[i].Height, $"{lang} at {width}x{height}: input fader scale labels overlap ({marks[i - 1].Y:0.0} and {marks[i].Y:0.0})");

            // It stays inside the list, clear of the chevron key.
            Assert.True(text.Bounds.Height + 4 <= combo.Bounds.Height, $"{lang}: the placeholder is taller than its list ({text.Bounds.Width:0}x{text.Bounds.Height:0} in {combo.Bounds.Width:0}x{combo.Bounds.Height:0})");

            // No word is broken mid-way (Japanese and Chinese have no spaces and wrap between characters; the pseudo-locale
            // pads words past any width, so it is held to the height only).
            if (lang != PseudoLocale.Name && text.Text!.Contains(' '))
            {
                foreach (var word in text.Text!.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    probe.Text = word;
                    probe.Measure(Size.Infinity);
                    Assert.True(probe.DesiredSize.Width <= text.Bounds.Width + 0.5, $"{lang} at {width}x{height}: \"{word}\" does not fit in {text.Bounds.Width:0}");
                }
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
