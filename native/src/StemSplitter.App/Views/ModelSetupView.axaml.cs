using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

/// <summary>The model setup. Views only: it hands the view model the one thing only the UI framework can do, open a link.</summary>
public sealed partial class ModelSetupView : UserControl
{
    public ModelSetupView() => InitializeComponent();

    private ModelSetupViewModel? _followed;

    /// <summary>Puts the focus on the first words of the state on show; false when there is none to focus (nothing read yet).</summary>
    public bool FocusHeading() => this.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(t => t.Classes.Contains("heading") && t.IsEffectivelyVisible)?.Focus() == true;

    /// <summary>
    /// A new state hides the button that was just pressed, and the focus with it: it goes to the new state's first words.
    /// Whoever is somewhere else in the window stays there.
    /// </summary>
    private void OnSetupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModelSetupViewModel.State)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible) return;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            // The pane's heading has it only when the sheet opened before the setup's state was known.
            if (focused is null or TopLevel or { IsEffectivelyVisible: false } or TextBlock { Name: "PaneHeading" }) FocusHeading();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_followed is not null) _followed.PropertyChanged -= OnSetupChanged;
        _followed = DataContext as ModelSetupViewModel;
        if (_followed is not { } vm) return;
        vm.PropertyChanged += OnSetupChanged;
        vm.OpenLink = async url =>
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher || !await launcher.LaunchUriAsync(new Uri(url)))
                throw new InvalidOperationException(Localization.ViewText.Get("Main.LinkNotOpened"));
        };
    }
}
