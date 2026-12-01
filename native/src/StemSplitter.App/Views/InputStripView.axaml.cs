using Avalonia.Controls;
using StemSplitter.App.Theme;

namespace StemSplitter.App.Views;

/// <summary>The input strip, in its own cyan so it never reads as a stem.</summary>
public sealed partial class InputStripView : UserControl
{
    public InputStripView()
    {
        InitializeComponent();
        StripColors.Apply(this, StemPalette.Input, Fader, Meter);
    }
}
