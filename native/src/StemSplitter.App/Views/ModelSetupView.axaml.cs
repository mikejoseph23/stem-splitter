using Avalonia.Controls;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

/// <summary>The model setup. Views only: it hands the view model the one thing only the UI framework can do, open a link.</summary>
public sealed partial class ModelSetupView : UserControl
{
    public ModelSetupView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ModelSetupViewModel vm) return;
        vm.OpenLink = async url =>
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher || !await launcher.LaunchUriAsync(new Uri(url)))
                throw new InvalidOperationException(Localization.ViewText.Get("Main.LinkNotOpened"));
        };
    }
}
