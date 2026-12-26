using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using StemSplitter.App.Localization;
using StemSplitter.ViewModels;

namespace StemSplitter.App.Views;

/// <summary>
/// The approval question in a small window of its own. Views only: it keeps keys and clicks away in the first moment,
/// turns Esc and the close button into "no answer", and closes when there is an answer.
/// </summary>
public sealed partial class ApprovalWindow : Window
{
    public ApprovalWindow()
    {
        InitializeComponent();
        // Tunnel and handled events too: before any button, and also the release of a key pressed in the other app.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private ApprovalViewModel? Vm => DataContext as ApprovalViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        string says = Vm is { MovesText: { } moves } vm ? moves + " " + vm.MovesOnceText : ViewText.Get("Approval.ChangeLater");
        AutomationProperties.SetHelpText(ApprovalQuestion, says + " " + ViewText.Get("Approval.NoAnswer"));
        Vm?.Appeared();
        ApprovalQuestion.Focus();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The close button counts like Esc. A close by the program, or the app quitting, always goes through.
        if (!e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing && Vm?.Dismiss() == false) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Vm?.Withdraw(); // whatever closed it, nobody waits for an answer that can't come
        base.OnClosed(e);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        Swallow(sender, e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        Vm?.Dismiss();
    }

    private void Swallow(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Listens != true) e.Handled = true;
    }
}
