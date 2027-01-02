using System.Reflection;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace StemSplitter.App.Controls;

/// <summary>
/// Text only for a screen reader: set <c>AutomationProperties.LiveSetting</c> and every change of the text is read out.
/// It takes no room and can't be seen, but it must stay visible to Avalonia (not <c>IsVisible="False"</c>, not zero high),
/// or it drops out of the accessibility tree.
/// </summary>
public sealed class SpokenRegion : TextBlock
{
    public SpokenRegion()
    {
        Height = 1;
        Opacity = 0;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Left;
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (OperatingSystem.IsWindows()) ConnectToUiAutomation(ControlAutomationPeer.CreatePeerForElement(this));
    }

    /// <summary>
    /// Makes the element UI Automation sees. Avalonia (12.1) makes it only when a screen reader happens to walk past the
    /// control, and raises no live region event before that; nobody walks to text that can't be seen. There is no public
    /// way to ask for it. False when this Avalonia has no such method or it fails: then it works as Avalonia does by itself.
    /// Never throws, because it runs while the window loads and the app must open without it.
    /// </summary>
    public static bool ConnectToUiAutomation(AutomationPeer peer)
    {
        try
        {
            var make = Type.GetType("Avalonia.Win32.Automation.AutomationNode, Avalonia.Win32.Automation")
                ?.GetMethod("GetOrCreate", BindingFlags.Public | BindingFlags.Static, [typeof(AutomationPeer)]);
            return make?.Invoke(null, [peer]) is not null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("The spoken region has no UI Automation element: " + ex);
            return false;
        }
    }
}
