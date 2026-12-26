using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StemSplitter.App.Views;

/// <summary>The library drawer. Views only: it puts the focus where the keyboard needs it and opens a row's menu by key.</summary>
public sealed partial class LibraryDrawer : UserControl
{
    public LibraryDrawer()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnMenuKey, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Opens the focused row's menu: Control-Return (the Mac's own key for it) and Shift-F10. Windows and Linux open it
    /// themselves, for Shift-F10 and the menu key.
    /// </summary>
    private void OnMenuKey(object? sender, KeyEventArgs e)
    {
        if (!OperatingSystem.IsMacOS()) return;
        bool asks = e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift || e.Key == Key.Apps;
        if (!asks || (e.Source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is not { } inside) return;
        for (Visual? v = inside; v is not null; v = v.GetVisualParent())
        {
            if (v is not Border { ContextMenu: not null } row) continue;
            row.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = ContextRequestedEvent, Source = e.Source });
            e.Handled = true;
            return;
        }
    }

    /// <summary>
    /// The review begins or ends at the top of the list. The focus stays on the link; when the link is gone afterwards
    /// (the kept songs use less by now), the first song has it.
    /// </summary>
    private void OnReviewLinkClick(object? sender, RoutedEventArgs e)
    {
        var how = MethodOf(ReviewLink);
        Dispatcher.UIThread.Post(() =>
        {
            LibraryScroll.Offset = default;
            if (!ReviewLink.IsEffectivelyVisible) FocusSong(0, how);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>A deleted song takes the focus with it, so the song in its place gets it.</summary>
    private void OnDeleteConfirmed(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: { } song } button || LibraryList.ContainerFromItem(song) is not { } container) return;
        int at = LibraryList.IndexFromContainer(container);
        var how = MethodOf(button);
        Dispatcher.UIThread.Post(() => FocusSong(at, how), DispatcherPriority.Loaded);
    }

    /// <summary>Focuses the song at a place in the list, else the last one, else the link above.</summary>
    private void FocusSong(int at, NavigationMethod how)
    {
        var row = LibraryList.ContainerFromIndex(Math.Min(at, LibraryList.ItemCount - 1));
        var target = row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row")) ?? ReviewLink;
        target.Focus(how);
    }

    /// <summary>The ring shows on the next control only when it showed on this one: for the keyboard, not after a click.</summary>
    private static NavigationMethod MethodOf(Control from) => from.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;

    // The question that is open. A row that is only being built also reports its question as hidden, and must not take the focus.
    private Border? _asking;

    /// <summary>The delete question has the focus on Cancel, so Return deletes nothing; afterwards the row has it again.</summary>
    private void OnDeleteQuestionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || sender is not Border question) return;
        bool asks = question.IsVisible;
        if (asks) _asking = question;
        else if (_asking != question) return;
        else _asking = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (question.IsVisible != asks || !question.IsAttachedToVisualTree()) return;
            // Asking about another song closes this question; the focus is on that one's Cancel then and stays there.
            if (!asks && TopLevel.GetTopLevel(question)?.FocusManager?.GetFocusedElement() is Button { Name: "DeleteCancel" }) return;
            var row = question.GetVisualParent();
            var target = asks
                ? question.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "DeleteCancel")
                : row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row"));
            target?.Focus(asks ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }, DispatcherPriority.Loaded);
    }
}
