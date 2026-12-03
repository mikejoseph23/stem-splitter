using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>
/// The application menu (on macOS, the menu named after the app, above Services, Hide and Quit): "Check for Updates…".
/// Views only: the item's command, enabled state and tooltip (the reason, when this build cannot update) come from
/// <see cref="UpdatesViewModel"/>.
/// </summary>
internal static class ApplicationMenu
{
    public static void Attach(Application app, UpdatesViewModel updates)
    {
        // The menu and its item are declared in App.axaml (see there for why); only their bindings are set here.
        if (NativeMenu.GetMenu(app) is not { } menu || menu.Items.OfType<NativeMenuItem>().FirstOrDefault() is not { } check) return;
        check.Header = UpdatesViewModel.MenuTitle;
        check.Command = updates.CheckCommand;
        check.Bind(NativeMenuItem.IsEnabledProperty, new Binding(nameof(UpdatesViewModel.MenuEnabled)) { Source = updates });
        check.Bind(NativeMenuItem.ToolTipProperty, new Binding(nameof(UpdatesViewModel.MenuToolTip)) { Source = updates });
        menu.Opening += (_, _) => updates.Refresh(); // the updater may have finished a check since the last event
    }
}
