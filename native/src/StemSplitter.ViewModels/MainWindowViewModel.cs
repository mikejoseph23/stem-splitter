using CommunityToolkit.Mvvm.ComponentModel;

namespace StemSplitter.ViewModels;

/// <summary>The main window's view model. Empty in the scaffold; M10 and M13 fill it in.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _title = "Stem Splitter";
}
