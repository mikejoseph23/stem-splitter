using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>What an item of the Practice menu does.</summary>
public enum PracticeAction
{
    /// <summary>A 1-bar loop from the playhead (Command/Ctrl + 1).</summary>
    Loop1Bar,

    /// <summary>A 2-bar loop (Command/Ctrl + 2).</summary>
    Loop2Bars,

    /// <summary>A 4-bar loop (Command/Ctrl + 4).</summary>
    Loop4Bars,

    /// <summary>An 8-bar loop (Command/Ctrl + 8).</summary>
    Loop8Bars,

    /// <summary>Half the loop's length (Shift + comma).</summary>
    HalveLoop,

    /// <summary>Twice the loop's length (Shift + period).</summary>
    DoubleLoop,

    /// <summary>The loop moves back by its length (comma).</summary>
    MoveLoopBack,

    /// <summary>The loop moves forward by its length (period).</summary>
    MoveLoopForward,

    /// <summary>Removes the loop (Shift + R).</summary>
    ClearLoop,

    /// <summary>Loop edges snap to beats.</summary>
    SnapToBeats,

    /// <summary>Loop edges snap to bar starts.</summary>
    SnapToBars,

    /// <summary>Loop edges stay where they are put.</summary>
    SnapOff,

    /// <summary>Opens the speed trainer.</summary>
    SpeedTrainer,
}

/// <summary>
/// One item of the Practice menu: the menu bar's Practice menu on the Mac and the waveform's right-click menu on every
/// system are both built from the same list (<see cref="MainWindowViewModel.PracticeItems"/>). The head adds the key
/// gesture for <see cref="Action"/>; everything else is here.
/// </summary>
public sealed partial class PracticeItem : ObservableObject
{
    internal PracticeItem(PracticeAction action, string header, Func<Task> run, bool isRadio = false, bool separatorBefore = false)
    {
        Action = action;
        Header = header;
        IsRadio = isRadio;
        SeparatorBefore = separatorBefore;
        Command = new AsyncRelayCommand(run, () => IsEnabled);
    }

    /// <summary>What the item does (the head maps it to its key gesture).</summary>
    public PracticeAction Action { get; }

    /// <summary>The item's words.</summary>
    public string Header { get; }

    /// <summary>A radio item (the snap choice): shown with a check when <see cref="IsChecked"/>.</summary>
    public bool IsRadio { get; }

    /// <summary>A separator goes before this item.</summary>
    public bool SeparatorBefore { get; }

    /// <summary>Runs the item.</summary>
    public IAsyncRelayCommand Command { get; }

    /// <summary>The item can be used now.</summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>The radio item that is chosen.</summary>
    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Why the item cannot be used now (its tooltip), or null.</summary>
    [ObservableProperty]
    private string? _tip;

    internal void Set(bool enabled, string? reason, bool isChecked = false)
    {
        IsChecked = isChecked;
        Tip = enabled ? null : reason;
        if (IsEnabled == enabled) return;
        IsEnabled = enabled;
        Command.NotifyCanExecuteChanged();
    }

    /// <summary>The bar count of a preset item, or 0.</summary>
    public int PresetBars => Action switch
    {
        PracticeAction.Loop1Bar => 1,
        PracticeAction.Loop2Bars => 2,
        PracticeAction.Loop4Bars => 4,
        PracticeAction.Loop8Bars => 8,
        _ => 0,
    };

    internal static string HeaderFor(PracticeAction action) => action switch
    {
        PracticeAction.Loop1Bar => UiText.Plural("Practice.LoopBars", 1),
        PracticeAction.Loop2Bars => UiText.Plural("Practice.LoopBars", 2),
        PracticeAction.Loop4Bars => UiText.Plural("Practice.LoopBars", 4),
        PracticeAction.Loop8Bars => UiText.Plural("Practice.LoopBars", 8),
        PracticeAction.HalveLoop => UiText.Get("Practice.Halve"),
        PracticeAction.DoubleLoop => UiText.Get("Practice.Double"),
        PracticeAction.MoveLoopBack => UiText.Get("Practice.MoveBack"),
        PracticeAction.MoveLoopForward => UiText.Get("Practice.MoveForward"),
        PracticeAction.ClearLoop => UiText.Get("Practice.ClearLoop"),
        PracticeAction.SnapToBeats => UiText.Get("Practice.SnapBeats"),
        PracticeAction.SnapToBars => UiText.Get("Practice.SnapBars"),
        PracticeAction.SnapOff => UiText.Get("Practice.SnapOff"),
        _ => UiText.Get("Practice.SpeedTrainer"),
    };
}
