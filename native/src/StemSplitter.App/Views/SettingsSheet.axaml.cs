using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

public sealed partial class SettingsSheet : UserControl
{
    public SettingsSheet() => InitializeComponent();

    private IInputElement? _before;

    /// <summary>
    /// The sheet takes the focus when it opens, at the model's setup when that is what is missing, and gives it back when it
    /// closes. Without that a screen reader stays on the window behind the sheet.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus) return;
        bool opened = IsVisible;
        if (opened) _before = focus.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible != opened) return;
            if (opened)
            {
                if (DataContext is MainWindowViewModel { Settings: { IsModelPane: true, ModelSetup.IsInstalled: false } } && ModelSetup.FocusHeading()) return;
                PaneHeading.Focus();
            }
            else if (_before is Visual { IsEffectivelyVisible: true } and not TopLevel
                && focus.GetFocusedElement() is null or TopLevel or Visual { IsEffectivelyVisible: false }) _before.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The sharing question opens with the focus on Cancel, and gives it back to Turn on.</summary>
    private void OnSharingQuestionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || sender is not Border question) return;
        bool asks = question.IsVisible;
        Dispatcher.UIThread.Post(() =>
        {
            if (question.IsVisible != asks || !question.IsEffectivelyVisible && asks) return;
            if (asks) SharingCancel.Focus(NavigationMethod.Tab); // with its ring: Return cancels
            else if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or Button { Name: "SharingCancel" or "SharingConfirm" } && SharingTurnOn.IsEffectivelyVisible) SharingTurnOn.Focus(NavigationMethod.Unspecified);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The button goes away once the app is removed; the focus moves to the next control instead of getting lost.</summary>
    private void OnRemoveApp(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsKeyboardFocusWithin: true } button) return;
        var how = button.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        Dispatcher.UIThread.Post(() =>
        {
            if (button.IsEffectivelyVisible) return; // it could not be removed
            var next = GeneralPaneButtons().SkipWhile(b => b != button).FirstOrDefault(b => b.IsEffectivelyVisible);
            next?.Focus(how);
        }, DispatcherPriority.Loaded);
    }

    private IEnumerable<Button> GeneralPaneButtons() => AppsGroup.GetVisualDescendants().OfType<Button>().Append(SettingsGuideLink);
}
