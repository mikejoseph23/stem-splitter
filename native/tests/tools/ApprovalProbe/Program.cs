using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.App;
using StemSplitter.App.Views;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;
using StemSplitter.Platform.Mac.Api;

// Stem Splitter's window app as people run it, with two differences: the program it lets ask is the one the test names,
// and somebody presses the buttons of the approval question. It needs its own folders and says so if they are missing.
//   PROBE_APP    the identifier of the program that may ask
//   PROBE_PLAN   for each question, in order: <main window>:<button>, with commas. The main window is made "minimized" just
//                before the question or left "as-is"; the button is ApprovalAllow, ApprovalDontAllow or "none"
//   PROBE_LOG    a file that says what was seen; the app quits when <PROBE_LOG>.quit exists
if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("The probe is for the Mac.");
string Need(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is not set.");
Need("STEM_DATA_DIR");
string library = Need("STEM_LIBRARY_DIR"), log = Need("PROBE_LOG");
var asking = MacCallerRule.Released(Need("PROBE_APP"), ApiCaller.PlayMusicOnline);

var app = AppHost.Create(HostOptions.App with
{
    FakeAudioDevice = true,
    LocalApiTransport = new LoopbackTransport(Path.Combine(library, ".api"), new MacCallerCheck(() => true, asking, MacCallerRule.Development).Check, Capability.Yes),
    ApprovalPrompt = services => new Person(WindowApprovalPrompt.Create(services), Need("PROBE_PLAN").Split(','), line => File.AppendAllText(log, line + "\n")),
});
try
{
    var language = CultureInfo.GetCultureInfo(Need("STEM_LANGUAGE"));
    CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = language;
    CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = language;
    return AppBuilder.Configure(() => new App(app)).UsePlatformDetect().WithInterFont().AfterSetup(_ => WatchForQuit()).StartWithClassicDesktopLifetime([]);
}
finally { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); } // not awaited: the window's event loop is over

void WatchForQuit()
{
    File.AppendAllText(log, $"started {Environment.ProcessId}\n");
    DispatcherTimer.Run(() =>
    {
        if (!File.Exists(log + ".quit")) return true;
        ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Shutdown();
        return false;
    }, TimeSpan.FromMilliseconds(200));
}

/// <summary>The person at the question: waits a moment, looks, and presses a button the way a screen reader does.</summary>
internal sealed class Person(IApprovalPrompt question, string[] plan, Action<string> say) : IApprovalPrompt
{
    private int _asked;

    public async Task<ApprovalAnswer> AskAsync(ApiCaller caller, string? movesTo, CancellationToken close)
    {
        string[] step = plan[Math.Min(_asked++, plan.Length - 1)].Split(':');
        var main = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var window = Desktop.MainWindow!;
            if (step[0] == "minimized") window.WindowState = WindowState.Minimized;
            return window;
        });
        if (step[0] == "minimized") await Task.Delay(1500, CancellationToken.None); // it takes a moment to reach the Dock
        var answer = question.AskAsync(caller, movesTo, close);
        await Task.Delay(1500, CancellationToken.None);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var window = Desktop.Windows.OfType<ApprovalWindow>().Single();
            say($"question visible={window.IsVisible} active={window.IsActive} main={main.WindowState}");
            if (step[1] == "none") return;
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == step[1]);
            ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IInvokeProvider>()!.Invoke();
        });
        var given = await answer;
        await Task.Delay(500, CancellationToken.None);
        await Dispatcher.UIThread.InvokeAsync(() => say($"answer {given} open={Desktop.Windows.OfType<ApprovalWindow>().Count()} main={main.WindowState}"));
        return given;
    }

    private static IClassicDesktopStyleApplicationLifetime Desktop => (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
}
