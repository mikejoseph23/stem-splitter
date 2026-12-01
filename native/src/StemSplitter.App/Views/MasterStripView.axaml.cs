using Avalonia.Controls;
using StemSplitter.App.Theme;

namespace StemSplitter.App.Views;

/// <summary>The master strip, in the desk's warm white.</summary>
public sealed partial class MasterStripView : UserControl
{
    public MasterStripView()
    {
        InitializeComponent();
        StripColors.Apply(this, StemPalette.Ink, Fader, Meter);
    }
}
