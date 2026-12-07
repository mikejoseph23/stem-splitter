using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using StemSplitter.App.Controls;
using StemSplitter.Core.Localization;
using StemSplitter.ViewModels.Mock;

namespace StemSplitter.App.Tests;

/// <summary>
/// 2.1.0's words in their places, in English, the pseudo-locale (longer, accented text) and the five drafted languages: the count-in popover with
/// its correction rows, the loop button reading "4 bars", and the waveform's right-click menu. Nothing is cut and the
/// popover keeps its width.
/// </summary>
public class PracticeFitTests
{
    public static TheoryData<string> Languages() => new() { "en", PseudoLocale.Name, "fr", "de", "es", "ja", "zh-Hans" };

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task The_popover_the_loop_button_and_the_waveform_menu_fit_their_words(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
            await ui.Vm.OpenPath("/m/Practice Track.mp3");
            ui.Advance(10);
            await ui.Vm.GridFetch;
            await ui.Vm.SeekTo(40);
            await ui.Vm.LoopBars(4);
            await ui.Vm.HalfTempo(); // corrected: the source line and Use detected show
            ui.Pump();

            // The loop button holds "4 bars" whole.
            var loopText = ui.Find<TextBlock>("LoopText");
            Assert.True(loopText.Bounds.Width + 0.5 >= Natural(loopText), $"{lang}: '{loopText.Text}' is cut");

            // The popover: every label, chip and button whole, inside the panel.
            var button = ui.Find<Button>("CountInButton");
            var flyout = (Flyout)button.Flyout!;
            flyout.ShowAt(button);
            ui.Pump();
            var panel = (StackPanel)flyout.Content!;
            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, $"practice-popover-{lang}.png"));
            foreach (var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                if (text.TextWrapping == Avalonia.Media.TextWrapping.Wrap) continue; // sentences wrap on purpose
                Assert.True(text.Bounds.Width + 0.5 >= Natural(text), $"{lang}: '{text.Text}' is cut ({text.Bounds.Width:0} of {Natural(text):0})");
                var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), panel)!.Value.X;
                Assert.True(right <= panel.Bounds.Width + 0.5, $"{lang}: '{text.Text}' runs out of the popover");
            }
            flyout.Hide();

            // The waveform's menu: its items' words whole.
            var wave = ui.Find<WaveformControl>("Waveform");
            wave.ContextMenu!.Open(wave);
            ui.Settle(0.3);
            foreach (var item in wave.ContextMenu.Items.OfType<MenuItem>().Where(m => m.IsVisible))
            {
                var words = item.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == item.Header as string).ToList();
                foreach (var t in words) Assert.True(t.Bounds.Width + 0.5 >= Natural(t), $"{lang}: menu item '{t.Text}' is cut");
            }
            wave.ContextMenu.Close();
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task The_speed_trainer_sheet_fits_its_words_with_no_loop_and_while_running(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(scenario: new MockScenario { SeparationSpeed = 200 });
            await ui.Vm.OpenPath("/m/Practice Track.mp3");
            ui.Advance(10);
            await ui.Vm.GridFetch;
            await ui.Vm.SeekTo(40);
            await ui.Vm.OpenSpeedTrainer();
            ui.Pump();
            AssertSheetFits(ui, lang, "no loop");

            await ui.Vm.Trainer.LoopFromHereCommand.ExecuteAsync(null);
            await ui.Vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
            await ui.Vm.OpenSpeedTrainer();
            ui.Pump();
            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, $"trainer-sheet-{lang}.png"));
            AssertSheetFits(ui, lang, "running");
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    /// <summary>
    /// The smallest window (980 px, under the 1240 px narrow line) with everything 2.1.0 adds showing at once: the grid
    /// marks, a "4 bars" loop, the count-in button and the trainer's mark on the speed readout. Nothing is cut, nothing
    /// overlaps, and the waveform keeps room to seek in.
    /// </summary>
    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task In_the_narrowest_window_the_loop_the_count_in_and_the_trainer_mark_fit_beside_the_waveform(string lang)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var ui = new UiHarness(980, 660, scenario: new MockScenario { SeparationSpeed = 200 });
            await ui.Vm.OpenPath("/m/Practice Track.mp3");
            ui.Advance(10);
            await ui.Vm.GridFetch;
            await ui.Vm.SeekTo(40);
            await ui.Vm.LoopBars(4);
            await ui.Vm.OpenSpeedTrainer();
            await ui.Vm.Trainer.StartTrainingCommand.ExecuteAsync(null);
            ui.Advance(0.5);
            ui.Settle(0.7); // past the step highlight
            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir) ui.Save(Path.Combine(dir, $"practice-narrow-{lang}.png"));

            Assert.True(ui.Vm.IsTraining);
            var wave = ui.Find<WaveformControl>("Waveform");
            Assert.NotEmpty(wave.DrawnMarks);
            var well = ui.Find<Border>("WaveWell");
            Assert.True(well.Bounds.Width >= 100, $"{lang}: the waveform is {well.Bounds.Width:0} px wide");

            var loopText = ui.Find<TextBlock>("LoopText");
            Assert.True(loopText.Bounds.Width + 0.5 >= Natural(loopText), $"{lang}: '{loopText.Text}' is cut");
            var speedText = ui.Find<TextBlock>("SpeedText");
            Assert.True(speedText.Bounds.Width + 0.5 >= Natural(speedText), $"{lang}: '{speedText.Text}' is cut");

            // The trainer's mark sits inside the speed control, after the number; the loop and count-in buttons stop short of the waveform.
            var mark = ui.Find<Control>("TrainerMark");
            var group = ui.Find<Border>("SpeedGroup");
            Assert.True(mark.IsEffectivelyVisible);
            Assert.True(Right(ui, mark) <= Right(ui, group) + 0.5, $"{lang}: the trainer mark runs out of the speed control");
            Assert.True(Left(ui, mark) >= Right(ui, speedText) - 0.5, $"{lang}: the trainer mark covers the number");
            foreach (var name in new[] { "LoopButton", "CountInButton" })
            {
                var b = ui.Find<Button>(name);
                Assert.True(Right(ui, b) <= Left(ui, well) + 0.5, $"{lang}: {name} runs into the waveform");
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static double Left(UiHarness ui, Visual v) => v.TranslatePoint(default, ui.Window)!.Value.X;

    private static double Right(UiHarness ui, Visual v) => Left(ui, v) + v.Bounds.Width;

    private static void AssertSheetFits(UiHarness ui, string lang, string state)
    {
        var sheet = ui.Find<StemSplitter.App.Views.SpeedTrainerSheet>("SpeedTrainerSheet").GetVisualDescendants().OfType<Border>().First(b => b.Name == "Sheet");
        foreach (var text in sheet.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            if (text.TextWrapping == Avalonia.Media.TextWrapping.Wrap) continue; // sentences wrap on purpose
            Assert.True(text.Bounds.Width + 0.5 >= Natural(text), $"{lang}, {state}: '{text.Text}' is cut ({text.Bounds.Width:0} of {Natural(text):0})");
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), sheet)!.Value.X;
            Assert.True(right <= sheet.Bounds.Width - 20, $"{lang}, {state}: '{text.Text}' runs out of the sheet");
        }
    }

    /// <summary>The width the text needs on one line, in the font it is drawn in.</summary>
    private static double Natural(TextBlock t) => t.TextLayout.WidthIncludingTrailingWhitespace;
}
