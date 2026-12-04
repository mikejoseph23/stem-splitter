using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.Core.Localization;

namespace StemSplitter.App.Tests;

/// <summary>
/// The mixer row in every shipped language and the pseudo-locale, at the default window size and the smallest: no strip
/// name or strip button is cut short. Strip names shrink to fit instead of being cut ("Eingang", "Entrée" and "Entrada"
/// were "Eing…" and "Entr…" in 1.2.0's first build) and keep their full size when they fit, as English does.
/// </summary>
public class StripLabelFitTests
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
    public async Task No_strip_label_is_cut_short(string lang, double width, double height)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(width, height);
            await ui.Vm.OpenPath("/m/a.mp3");
            ui.Advance(1);

            var strips = new Control[] { ui.Find<InputStripView>("InputStrip"), ui.Find<MasterStripView>("MasterStrip") }
                .Concat(ui.Window.GetVisualDescendants().OfType<StripView>())
                .ToList();
            Assert.Equal(6, strips.Count);

            // Buttons and other words on the strips. The device list's placeholder is left out: it shows only before a
            // device is chosen, and it is cut in English too ("Choose a dev…"). The pseudo-locale pads every string by
            // half, so its buttons are not held to this.
            if (lang != PseudoLocale.Name)
            {
                var cut = strips.SelectMany(s => s.GetVisualDescendants().OfType<TextBlock>())
                    .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.TextTrimming != TextTrimming.None)
                    .Where(t => !t.GetVisualAncestors().OfType<ComboBox>().Any())
                    .Where(t => t.Bounds.Width + 0.5 < NaturalWidth(t))
                    .Select(t => $"{t.Text} ({t.Bounds.Width:0} of {NaturalWidth(t):0})")
                    .ToList();
                Assert.True(cut.Count == 0, $"{lang} at {width}x{height}: cut short: {string.Join(", ", cut)}");
            }

            // Every strip's name is whole: it shrinks inside its header instead of being cut.
            foreach (var strip in strips)
            {
                var box = strip.GetVisualDescendants().OfType<Viewbox>().Single(v => v.Name == "NameBox");
                var text = (TextBlock)box.Child!;
                Assert.Equal(TextTrimming.None, text.TextTrimming);
                Assert.True(box.Bounds.Width > 0 && box.Bounds.Right <= ((Control)box.Parent!).Bounds.Width + 0.5,
                    $"{lang}: {text.Text} runs past its header");
                double scale = box.Bounds.Width / text.Bounds.Width;
                if (lang == "en" && width == 1440) Assert.Equal(1.0, scale, 3);   // English at the usual size looks as it did
                Assert.True(scale > (lang == PseudoLocale.Name ? 0.5 : 0.6), $"{lang} at {width}x{height}: {text.Text} shrank to {scale:0.00}");
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static double NaturalWidth(TextBlock t)
    {
        var probe = new TextBlock
        {
            Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight,
            FontStyle = t.FontStyle, LetterSpacing = t.LetterSpacing,
        };
        probe.Measure(Size.Infinity);
        return probe.DesiredSize.Width + t.Padding.Left + t.Padding.Right;
    }
}
