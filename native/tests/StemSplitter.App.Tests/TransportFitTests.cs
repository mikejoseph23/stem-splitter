using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using StemSplitter.Core.Localization;

namespace StemSplitter.App.Tests;

/// <summary>
/// The file transport with the speed and transpose controls in use, in every shipped language and the pseudo-locale, at
/// the default window size and the smallest: both controls show their readouts and captions whole, sit side by side with
/// the same look, and leave the waveform room to seek in.
/// </summary>
public class TransportFitTests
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
    public async Task The_speed_and_transpose_controls_fit_beside_the_waveform(string lang, double width, double height)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(width, height);
            await ui.Vm.OpenPath("/m/a.mp3");
            ui.Advance(1);
            await ui.Vm.Slower();
            await ui.Vm.Slower();
            await ui.Vm.Slower();
            await ui.Vm.Slower();
            await ui.Vm.Slower();
            await ui.Vm.TransposeDown();
            ui.Advance(0.5);

            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir)
                ui.Save(Path.Combine(dir, $"transport-transpose-{lang}-{width:0}.png"));

            Assert.Equal("−1", ui.Find<TextBlock>("TransposeText").Text);
            Assert.Contains("slowed", ui.Find<TextBlock>("TransposeText").Classes);
            var speed = ui.Find<Border>("SpeedGroup");
            var transpose = ui.Find<Border>("TransposeGroup");
            var wave = ui.Find<Border>("WaveWell");

            // The two controls match: the same buttons, the same readout type.
            Assert.Equal(ui.Find<Button>("SlowerButton").Bounds.Size, ui.Find<Button>("TransposeDownButton").Bounds.Size);
            Assert.Equal(ui.Find<TextBlock>("SpeedText").FontSize, ui.Find<TextBlock>("TransposeText").FontSize);
            Assert.Equal(ui.Find<TextBlock>("SpeedCaption").FontSize, ui.Find<TextBlock>("TransposeCaption").FontSize);

            bool narrow = width < 1240;
            if (narrow)
            {
                // Narrow: speed over transpose, aligned on the left, inside the transport.
                Assert.Equal(Left(ui, speed), Left(ui, transpose), 1);
                Assert.True(Top(ui, transpose) >= Top(ui, speed) + speed.Bounds.Height - 0.5, $"{lang} at {width}: the transpose control overlaps the speed control");
                var panel = ui.Find<Border>("Transport");
                Assert.True(Top(ui, transpose) + transpose.Bounds.Height <= Top(ui, panel) + panel.Bounds.Height, $"{lang} at {width}: the transpose control runs out of the transport");
            }
            else
            {
                // Side by side, on the same top.
                Assert.Equal(Top(ui, speed), Top(ui, transpose), 1);
                Assert.True(Left(ui, transpose) >= Left(ui, speed) + speed.Bounds.Width - 0.5, $"{lang} at {width}: the transpose control overlaps the speed control");
            }

            // The waveform after them keeps room to seek in (at 980 px it keeps the width it had with the speed control alone).
            double right = Math.Max(Left(ui, speed) + speed.Bounds.Width, Left(ui, transpose) + transpose.Bounds.Width);
            Assert.True(Left(ui, wave) >= right, $"{lang} at {width}: the controls run into the waveform");
            Assert.True(wave.Bounds.Width >= (narrow ? 100 : 300), $"{lang} at {width}: the waveform is {wave.Bounds.Width:0} px wide");

            // The readout and caption are whole (an Auto column grows with a long caption rather than cutting it).
            foreach (var name in new[] { "SpeedText", "SpeedCaption", "TransposeText", "TransposeCaption" })
            {
                var t = ui.Find<TextBlock>(name);
                Assert.True(t.Bounds.Width + 0.5 >= Natural(t), $"{lang} at {width}: {t.Text} is cut ({t.Bounds.Width:0} of {Natural(t):0})");
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static double Left(UiHarness ui, Visual v) => v.TranslatePoint(default, ui.Window)!.Value.X;

    private static double Top(UiHarness ui, Visual v) => v.TranslatePoint(default, ui.Window)!.Value.Y;

    private static double Natural(TextBlock t)
    {
        var probe = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight };
        probe.Measure(Size.Infinity);
        return probe.DesiredSize.Width;
    }
}
