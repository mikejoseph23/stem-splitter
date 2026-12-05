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

    /// <summary>Another strip is soloed and this one is not, so it is silent (or, with soft solo, quiet).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private bool _isImplied;

    /// <summary>Implied with soft solo on: still heard, as a quiet reference at <see cref="SoftDb"/> under its fader.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private bool _isSoft;

    /// <summary>The soft solo level while <see cref="IsSoft"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tag))]
    private double _softDb;

    /// <summary>The fader value as printed under it.</summary>
    public string GainText => Format.Db(GainDb);

    /// <summary>A short note in the scribble strip saying why this stem is silent, or empty.</summary>
    public string Tag => IsMuted ? Localization.UiText.Get("Strip.Muted")
        : IsSoft ? Localization.UiText.Format("Strip.SoftSolo", Format.SoloOthers(SoftDb))
        : IsImplied ? Localization.UiText.Get("Strip.OffSolo")
        : string.Empty;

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
    public void Apply(StemSnapshot s, bool anySolo, double soloOthersDb = StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff)
    {
        Set(() =>
        {
            if (!_gain.IsBusy) GainDb = s.GainDb;
            IsMuted = s.Mute;
            IsSoloed = s.Solo;
            IsImplied = anySolo && !s.Solo && !s.Mute;
            SoftDb = soloOthersDb;
            IsSoft = IsImplied && soloOthersDb > StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff;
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

/// <summary>One choice of the soft solo level: its dB and how the master strip shows it.</summary>
public sealed record SoloOthersChoice(double Db, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>The master strip: fader, meter, Clear (mutes and solos), Reset all, and the soft solo level.</summary>
public sealed partial class MasterStripViewModel : ObservableObject, IMeterSource
{
    /// <summary>The soft solo levels offered: off (a plain solo), then a quiet reference at three levels.</summary>
    public static readonly double[] SoloOthersLevels = [StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff, -24, -18, -12];

    private readonly BusClient _bus;
    private readonly Action<string> _onError;
    private readonly Func<Task> _clear;
    private readonly Func<Task> _reset;
    private readonly LatestValueSender<double> _gain;
    private bool _applying;

    /// <remarks><c>gainInterval</c> is the shortest gap between two gain commands while the fader moves (tests pass zero).</remarks>
    public MasterStripViewModel(BusClient bus, Action<string> onError, Func<Task> clear, Func<Task> reset, TimeSpan? gainInterval = null)
    {
        _bus = bus;
        _onError = onError;
        _clear = clear;
        _reset = reset;
        _gain = new LatestValueSender<double>(Send, gainInterval);
        SoloOthersChoices = SoloOthersLevels
            .Select(db => new SoloOthersChoice(db, db <= StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff
                ? Localization.UiText.Get("Master.SoloOthersOff")
                : Localization.UiText.Format("Master.SoloOthersLevel", Format.SoloOthers(db, unit: false))))
            .ToArray();
        _soloOthers = SoloOthersChoices[0];
    }

    /// <summary>The soft solo levels as the picker lists them.</summary>
    public IReadOnlyList<SoloOthersChoice> SoloOthersChoices { get; }

    /// <summary>The soft solo level picked; choosing one sends it to the player.</summary>
    [ObservableProperty]
    private SoloOthersChoice _soloOthers;

    /// <summary>True when a fader, the master, a mute or a solo is off its default, so Reset all has something to do.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetAllCommand))]
    private bool _canReset;

    // The level last sent or reported by the player: the picker can pass through null and back while its view loads,
    // which must not send anything.
    private double _playerSoloOthersDb = StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff;

    partial void OnSoloOthersChanged(SoloOthersChoice value)
    {
        if (!_applying && value is not null && value.Db != _playerSoloOthersDb) _ = SendSoloOthers(value.Db);
    }

    /// <summary>Every fader and the master back to 0 dB, no mutes or solos. The soft solo level stays.</summary>
    [RelayCommand(CanExecute = nameof(CanReset))]
    private Task ResetAll() => _reset();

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

    /// <summary>Takes the player's master gain and soft solo level without sending them back (the gain is left alone while a fader move is being sent).</summary>
    public void Apply(double masterDb, bool canClear, bool canReset = false, double soloOthersDb = StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff)
    {
        _applying = true;
        try
        {
            if (!_gain.IsBusy) GainDb = masterDb;
            CanClear = canClear;
            CanReset = canReset;
            _playerSoloOthersDb = soloOthersDb;
            var nearest = SoloOthersChoices.MinBy(c => Math.Abs(c.Db - soloOthersDb))!;
            if (!ReferenceEquals(nearest, SoloOthers)) SoloOthers = nearest;
        }
        finally { _applying = false; }
    }

    private async Task SendSoloOthers(double db)
    {
        _playerSoloOthersDb = db;
        if (await _bus.RunAsync(UiCommandNames.SoloOthers, new { db }) is { } error) _onError(error);
    }

    private async Task Send(double db)
    {
        if (await _bus.RunAsync(UiCommandNames.MasterGain, new { db }) is { } error) _onError(error);
    }
}
