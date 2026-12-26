#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.App.Views;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Platform;
using StemSplitter.TestSupport;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

/// <summary>The approval question on screen, asked by the real <see cref="ApprovalDesk"/>. Images go to <c>STEM_GALLERY_DIR</c> when it is set.</summary>
public sealed class ApprovalWindowTests : IDisposable
{
    private static readonly ApiCaller Pmo = new(ApiCaller.MacId, "TEAM", ApiCaller.PlayMusicOnline);
    private static readonly ApiCaller Other = new(ApiCaller.MacDevelopmentId, "TEAM", ApiCaller.PlayMusicOnlineDevelopment);

    private readonly string _temp = Directory.CreateTempSubdirectory("stem-approval").FullName;
    private readonly SettingsStore _settings;
    private readonly ApprovedApps _apps;
    private readonly ManualTime _time = new();
    private readonly Signal _signal = new();
    private readonly ApprovalDesk _desk;
    private readonly List<ApprovalWindow> _opened = [];
    private readonly IDisposable _watch;

    public ApprovalWindowTests()
    {
        var env = AppPathsEnvironment.FromCurrentProcess() with { GetEnvironmentVariable = n => n == "STEM_DATA_DIR" ? _temp : null };
        _settings = new SettingsStore(new AppPaths(env));
        _apps = new ApprovedApps(_settings, new ManualClock());
        _desk = new ApprovalDesk(_apps, new WindowApprovalPrompt(_signal, _time), _time);
        _watch = Window.WindowOpenedEvent.AddClassHandler<ApprovalWindow>((w, _) => _opened.Add(w));
    }

    public void Dispose()
    {
        _watch.Dispose();
        _settings.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    private sealed class Signal : IAttention
    {
        public int On, WentBack;
        public Capability Availability => Capability.Yes;
        public IDisposable Ask(IntPtr window) { On++; return new Stop(this); }
        public IDisposable RememberFront() => new Back(this);
        private sealed class Back(Signal owner) : IDisposable { public void Dispose() => owner.WentBack++; }
        private sealed class Stop(Signal owner) : IDisposable { public void Dispose() => owner.On--; }
    }

    private static async Task Until(Func<bool> met, string what)
    {
        for (int i = 0; i < 2000 && !met(); i++) { await Task.Delay(5); Dispatcher.UIThread.RunJobs(); }
        Assert.True(met(), "never happened: " + what);
    }

    private async Task<(Task<ApprovalState> Answer, ApprovalWindow Window)> Asked(ApiCaller? app = null, CancellationToken gone = default, bool listening = true)
    {
        int before = _opened.Count;
        var answer = _desk.AskAsync(app ?? Pmo, gone);
        await Until(() => _opened.Count > before, "the window");
        var window = _opened[^1];
        window.UpdateLayout();
        if (listening) _time.Advance(ApprovalViewModel.Deaf);
        return (answer, window);
    }

    private static Button Find(ApprovalWindow window, string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static void Click(ApprovalWindow window, string name)
    {
        var button = Find(window, name);
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
    }

    private static void Press(ApprovalWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        if (window.IsVisible) window.KeyReleaseQwerty(key, RawInputModifiers.None); // an answer closes the window at once
    }

    [AvaloniaTheory]
    [InlineData("ApprovalAllow", ApprovalState.Allowed)]
    [InlineData("ApprovalDontAllow", ApprovalState.Denied)]
    public async Task A_button_answers_is_stored_and_closes_the_window(string button, ApprovalState state)
    {
        var (answer, window) = await Asked();
        Click(window, button);
        Assert.Equal(state, await answer);
        await Until(() => !window.IsVisible, "the window closes");
        Assert.Equal(state, _apps.StateOf(Pmo));
        Assert.Equal((0, 1), (_signal.On, _signal.WentBack));
    }

    [AvaloniaFact]
    public async Task Return_does_nothing_until_a_button_has_the_focus()
    {
        var (answer, window) = await Asked();
        Press(window, PhysicalKey.Enter);
        Press(window, PhysicalKey.Space);
        Assert.False(answer.IsCompleted);
        Assert.True(window.IsVisible);
        Press(window, PhysicalKey.Tab);
        Assert.Same(Find(window, "ApprovalDontAllow"), window.FocusManager!.GetFocusedElement());
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Enter);
        Assert.Equal(ApprovalState.Allowed, await answer);
    }

    [AvaloniaFact]
    public async Task The_first_half_second_hears_neither_keys_nor_clicks()
    {
        var (answer, window) = await Asked(listening: false);
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Enter);
        Press(window, PhysicalKey.Escape);
        Click(window, "ApprovalAllow");
        Dispatcher.UIThread.RunJobs();
        Assert.False(answer.IsCompleted);
        Assert.True(window.IsVisible);
        _time.Advance(ApprovalViewModel.Deaf);
        Click(window, "ApprovalAllow");
        Assert.Equal(ApprovalState.Allowed, await answer);
    }

    [AvaloniaFact]
    public async Task Esc_and_closing_are_no_answer_and_nothing_is_stored()
    {
        var (answer, window) = await Asked();
        Press(window, PhysicalKey.Escape);
        Assert.Equal(ApprovalState.Needed, await answer);
        (answer, window) = await Asked();
        window.Close();
        Assert.Equal(ApprovalState.Needed, await answer);
        Assert.Empty(_apps.All());
    }

    [AvaloniaFact]
    public async Task After_a_minute_the_window_closes_without_an_answer()
    {
        var (answer, window) = await Asked();
        _time.Advance(ApprovalDesk.Limit - ApprovalViewModel.Deaf - TimeSpan.FromMilliseconds(1));
        Assert.True(window.IsVisible);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(ApprovalState.Needed, await answer);
        await Until(() => !window.IsVisible, "the window closes");
        Assert.Empty(_apps.All());
    }

    [AvaloniaFact]
    public async Task The_window_closes_when_the_app_that_asked_is_gone()
    {
        using var gone = new CancellationTokenSource();
        var (answer, window) = await Asked(gone: gone.Token);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        await Until(() => !window.IsVisible, "the window closes");
    }

    [AvaloniaFact]
    public async Task A_second_app_is_asked_about_when_the_first_is_answered()
    {
        var (first, window) = await Asked();
        var again = _desk.AskAsync(Pmo, default); // the same app joins the open question
        var second = _desk.AskAsync(Other, default);
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(_opened);
        Click(window, "ApprovalAllow");
        Assert.Equal(ApprovalState.Allowed, await first);
        Assert.Equal(ApprovalState.Allowed, await again);
        await Until(() => _opened.Count == 2, "the second question");
        Assert.False(window.IsVisible);
        _time.Advance(ApprovalViewModel.Deaf);
        Click(_opened[1], "ApprovalDontAllow");
        Assert.Equal(ApprovalState.Denied, await second);
    }

    [AvaloniaTheory]
    [MemberData(nameof(PracticeFitTests.Languages), MemberType = typeof(PracticeFitTests))]
    public Task While_the_songs_are_not_shared_it_also_says_that_they_move(string lang) => Fits(lang,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "Shared Song Library"));

    [AvaloniaTheory]
    [MemberData(nameof(PracticeFitTests.Languages), MemberType = typeof(PracticeFitTests))]
    public Task Its_words_fit_and_a_screen_reader_hears_the_question(string lang) => Fits(lang, null);

    private async Task Fits(string lang, string? movesTo)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(lang);
            var window = new ApprovalWindow { DataContext = new ApprovalViewModel(ApiCaller.PlayMusicOnline, movesTo, _time) };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var allow = Find(window, "ApprovalAllow");
            var refuse = Find(window, "ApprovalDontAllow");
            foreach (var button in new[] { allow, refuse })
            {
                var left = button.TranslatePoint(default, window)!.Value;
                Assert.True(left.X >= 27 && left.X + button.Bounds.Width <= window.Bounds.Width - 27, $"{lang}: {button.Content} runs out of the window");
                Assert.True(left.Y + button.Bounds.Height <= window.Bounds.Height - 20, $"{lang}: {button.Content} is cut");
                var text = button.GetVisualDescendants().OfType<TextBlock>().First();
                Assert.True(text.Bounds.Width + 0.5 >= text.DesiredSize.Width, $"{lang}: {button.Content} is cut");
            }
            Assert.Equal(allow.FontWeight, refuse.FontWeight); // neither button is the default
            Assert.False(allow.IsDefault || refuse.IsDefault);
            var question = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ApprovalQuestion");
            Assert.True(question.IsFocused);
            TextBlock Text(string name) => window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == name);
            Assert.Equal((movesTo is not null, movesTo is not null, movesTo is null), (Text("ApprovalMoves").IsVisible, Text("ApprovalMovesOnce").IsVisible, Text("ApprovalLater").IsVisible));
            string help = Avalonia.Automation.AutomationProperties.GetHelpText(question)!;
            foreach (var said in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name?.StartsWith("Approval", StringComparison.Ordinal) == true && t.IsVisible && t != question))
                Assert.Contains(said.Text!, help);
            Assert.Contains("Play Music Online", ControlAutomationPeer.CreatePeerForElement(question).GetName());
            Assert.NotNull(ControlAutomationPeer.CreatePeerForElement(allow).GetProvider<IInvokeProvider>());
            if (Environment.GetEnvironmentVariable("STEM_GALLERY_DIR") is { Length: > 0 } dir)
            {
                using var frame = window.CaptureRenderedFrame()!;
                Directory.CreateDirectory(dir);
                frame.Save(Path.Combine(dir, $"approval{(movesTo is null ? "" : "-moves")}-{lang}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            window.Close();
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
