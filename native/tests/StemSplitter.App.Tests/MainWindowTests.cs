using Avalonia.Headless.XUnit;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void The_empty_window_opens_with_its_view_model()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel() };
        window.Show();

        Assert.True(window.IsVisible);
        Assert.Equal("Stem Splitter", window.Title);
    }
}
