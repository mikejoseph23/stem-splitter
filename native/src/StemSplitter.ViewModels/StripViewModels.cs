using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels;

/// <summary>Something a meter reads every frame. Plain fields, no change notifications: meters poll.</summary>
public interface IMeterSource
{
    /// <summary>The latest peak, linear (1 = 0 dBFS).</summary>
    float Level { get; }
}

/// <summary>One stem's channel strip: name, fader, mute, solo, meter.</summary>
public sealed partial class StripViewModel : ObservableObject, IMeterSource
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly LatestValueSender<double> _gain;
    private bool _applying;

    /// <remarks><c>gainInterval</c> is the shortest gap between two gain commands while the fader moves (tests pass zero).</remarks>
    public StripViewModel(string name, int index, BusClient bus, Action<string> onError, TimeSpan? gainInterval = null)
    {
        Name = name;
        Index = index;
        _bus = bus;
        _onError = onError;
        _gain = new LatestValueSender<double>(db => Send(UiCommandNames.StemGain, new { stem = Name, db }), gainInterval);
        Label = Format.StemLabel(name);
        KeyHint = index < 9 ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    /// <summary>The stem name from <c>sources</c>, such as <c>bass</c>.</summary>
    public string Name { get; }

    /// <summary>Position in <c>sources</c>; also picks the strip's color when the name has none of its own.</summary>
    public int Index { get; }

    /// <summary>The name as shown: "Bass".</summary>
    public string Label { get; }

    /// <summary>The number key that mutes this strip (1 to 9), or null past the ninth.</summary>
    public string? KeyHint { get; }

    /// <summary>The solo shortcut as printed on the button.</summary>
    public string? SoloKeyHint => KeyHint is null ? null : "⇧" + KeyHint;

    /// <inheritdoc />
    public float Level { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainText))]
    private double _gainDb;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private bool _isMuted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private bool _isSoloed;

    /// <summary>Another strip is soloed and this one is not, so it is silent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private bool _isImplied;

    /// <summary>The fader value as printed under it.</summary>
    public string GainText => Format.Db(GainDb);

    /// <summary>A short note in the scribble strip saying why this stem is silent, or empty.</summary>
    public string Tag => IsMuted ? Localization.UiText.Get("Strip.Muted") : IsImplied ? Localization.UiText.Get("Strip.OffSolo") : string.Empty;

    /// <summary>True while a fader move is still on its way to the player (the player's gain is older than the fader's).</summary>
    public bool IsSendingGain => _gain.IsBusy;

    /// <summary>Completes when the latest fader value has been sent (tests).</summary>
    public Task GainSent => _gain.Idle;

    partial void OnGainDbChanged(double value)
    {
        // Coalesced: a drag sends at most one command per interval and always ends on the value let go at.
        if (!_applying) _gain.Post(FaderLaw.Snap(value));
    }

    /// <summary>Mute or unmute.</summary>
    [RelayCommand]
    public Task ToggleMute()
    {
        var on = !IsMuted;
        Set(() => IsMuted = on);
        return Send(UiCommandNames.StemMute, new { stem = Name, on });
    }

    /// <summary>Solo or unsolo.</summary>
    [RelayCommand]
    public Task ToggleSolo()
    {
        var on = !IsSoloed;
        Set(() => IsSoloed = on);
        return Send(UiCommandNames.StemSolo, new { stem = Name, on });
    }

    /// <summary>Back to 0 dB (double-click on the fader).</summary>
    [RelayCommand]
    public void ResetGain() => GainDb = 0;

    /// <summary>
    /// Takes the player's state for this stem without sending anything back. While a fader move is still being sent, the
    /// player's gain is older than the fader's and is left alone, so the cap never jumps back under the pointer.
    /// </summary>
    public void Apply(StemSnapshot s, bool anySolo)
    {
        Set(() =>
        {
            if (!_gain.IsBusy) GainDb = s.GainDb;
            IsMuted = s.Mute;
            IsSoloed = s.Solo;
            IsImplied = anySolo && !s.Solo && !s.Mute;
        });
    }

    private void Set(Action change)
    {
        _applying = true;
        try { change(); }
        finally { _applying = false; }
    }

    private async Task Send(string command, object args)
    {
        if (await _bus.RunAsync(command, args) is { } error) _onError(error);
    }
}

/// <summary>The master strip: fader, meter, and the button that clears every mute and solo.</summary>
public sealed partial class MasterStripViewModel : ObservableObject, IMeterSource
{
    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly Func<Task> _clear;
    private readonly LatestValueSender<double> _gain;
    private bool _applying;

    /// <remarks><c>gainInterval</c> is the shortest gap between two gain commands while the fader moves (tests pass zero).</remarks>
    public MasterStripViewModel(BusClient bus, Action<string> onError, Func<Task> clear, TimeSpan? gainInterval = null)
    {
        _bus = bus;
        _onError = onError;
        _clear = clear;
        _gain = new LatestValueSender<double>(Send, gainInterval);
    }

    /// <inheritdoc />
    public float Level { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainText))]
    private double _gainDb;

    /// <summary>True when any strip is muted or soloed, so Clear has something to do.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    private bool _canClear;

    /// <summary>The fader value as printed under it.</summary>
    public string GainText => Format.Db(GainDb);

    /// <summary>True while a fader move is still on its way to the player.</summary>
    public bool IsSendingGain => _gain.IsBusy;

    /// <summary>Completes when the latest fader value has been sent (tests).</summary>
    public Task GainSent => _gain.Idle;

    partial void OnGainDbChanged(double value)
    {
        if (!_applying) _gain.Post(FaderLaw.Snap(value));
    }

    /// <summary>Clears every mute and solo (also the <c>0</c> key).</summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private Task Clear() => _clear();

    /// <summary>Back to 0 dB.</summary>
    [RelayCommand]
    public void ResetGain() => GainDb = 0;

    /// <summary>Takes the player's master gain without sending it back (left alone while a fader move is being sent).</summary>
    public void Apply(double masterDb, bool canClear)
    {
        _applying = true;
        try
        {
            if (!_gain.IsBusy) GainDb = masterDb;
            CanClear = canClear;
        }
        finally { _applying = false; }
    }

    private async Task Send(double db)
    {
        if (await _bus.RunAsync(UiCommandNames.MasterGain, new { db }) is { } error) _onError(error);
    }
}
