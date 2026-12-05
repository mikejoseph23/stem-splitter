using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>What the Debug menu needs from the host it runs on.</summary>
/// <param name="Developer">The developer switch is on (<c>STEM_DEVELOPER=1</c> or <c>"developer": true</c> in settings).</param>
/// <param name="IsMacOS">The app runs on macOS: the only OS that shows the menu.</param>
/// <param name="DemoOn">This launch runs in the demo mode.</param>
/// <param name="Relauncher">Starts the app again, in or out of the demo mode.</param>
/// <param name="Song">The demo's song, or null outside the demo mode.</param>
public sealed record DebugOptions(bool Developer, bool IsMacOS, bool DemoOn, IAppRelauncher Relauncher, DemoSong? Song);

/// <summary>
/// The Debug menu (developers, macOS only): restart in or out of the demo mode, and stage one of its two demos for a
/// screenshot: listening live to <see cref="DemoMode.FeaturedApp"/>, or playing the demo song as a file. The demo mode
/// changes the host's seams, so switching it restarts the app; the demos are ordinary commands.
/// </summary>
public sealed partial class DebugViewModel
{
    private readonly BusClient _bus;
    private readonly IPlayerStateFeed _feed;
    private readonly DebugOptions _options;
    private readonly Action<string> _onError;

    public DebugViewModel(ICommandBus bus, IPlayerStateFeed feed, DebugOptions options, Action<string> onError)
    {
        _bus = new BusClient(bus);
        _feed = feed;
        _options = options;
        _onError = onError;
    }

    /// <summary>Whether the window shows the menu at all.</summary>
    public bool IsVisible => _options.Developer && _options.IsMacOS;

    /// <summary>This launch runs in the demo mode.</summary>
    public bool DemoOn => _options.DemoOn;

    /// <summary>The menu's title.</summary>
    public static string MenuTitle => UiText.Get("Debug.MenuTitle");

    /// <summary>The switch's title: what choosing it does.</summary>
    public string ToggleDemoTitle => UiText.Get(DemoOn ? "Debug.DemoStop" : "Debug.DemoStart");

    /// <summary>The live demo's title.</summary>
    public static string LiveDemoTitle => UiText.Format("Debug.DemoLive", DemoMode.FeaturedApp.DisplayName);

    /// <summary>The file demo's title.</summary>
    public static string FileDemoTitle => UiText.Get("Debug.DemoFile");

    /// <summary>Raised after the restart has been arranged: the window quits the app.</summary>
    public event Action? QuitRequested;

    /// <summary>Restarts the app in the demo mode, or out of it.</summary>
    [RelayCommand]
    public void ToggleDemo()
    {
        var supported = _options.Relauncher.Supported;
        if (!supported.Supported) { _onError(UiText.Core(supported.Reason ?? "")); return; }
        try
        {
            _options.Relauncher.RelaunchAfterExit(new Dictionary<string, string?> { [DemoMode.EnvironmentVariable] = DemoOn ? null : "1" });
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            _onError(UiText.Core(ex.Message));
            return;
        }
        QuitRequested?.Invoke();
    }

    /// <summary>Listens live to the featured app (its capture plays the demo song).</summary>
    [RelayCommand(CanExecute = nameof(DemoOn))]
    public async Task RunLiveDemo()
    {
        if (!await StopLive()) return;
        var app = DemoMode.FeaturedApp;
        if (await _bus.RunAsync(UiCommandNames.CaptureStart, new { kind = "app", id = app.Id }) is { } error) _onError(error);
    }

    /// <summary>Opens the demo song (its library track when it has one) and plays it.</summary>
    [RelayCommand(CanExecute = nameof(DemoOn))]
    public async Task RunFileDemo()
    {
        if (_options.Song is null) return;
        DemoSongRef song;
        try { song = _options.Song.Require(); }
        catch (InvalidOperationException ex) { _onError(UiText.Core(ex.Message)); return; }
        if (!await StopLive()) return;
        object args = song.TrackId is { } id ? new { id } : new { path = song.Path };
        if (await _bus.RunAsync(UiCommandNames.Load, args) is { } error) { _onError(error); return; }
        if (await _bus.RunAsync(UiCommandNames.Play) is { } playError) _onError(playError);
    }

    /// <summary>Ends a live session first, so a demo starts from a quiet player. False when that failed (already shown).</summary>
    private async Task<bool> StopLive()
    {
        if (_feed.Current.Live is null) return true;
        if (await _bus.RunAsync(UiCommandNames.CaptureStop) is { } error) { _onError(error); return false; }
        return true;
    }
}
