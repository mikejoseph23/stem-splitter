using Avalonia.Controls;
using StemSplitter.ViewModels;

namespace StemSplitter.App;

/// <summary>
/// The Debug menu in the menu bar, after Help: developers only, macOS only (<see cref="DebugViewModel.IsVisible"/>).
/// Views only: the titles, commands and what they do come from <see cref="DebugViewModel"/>.
/// </summary>
internal static class DebugMenu
{
    public static void Attach(Window window, DebugViewModel debug)
    {
        if (!debug.IsVisible || NativeMenu.GetMenu(window) is not { } bar) return;
        bar.Items.Add(new NativeMenuItem(DebugViewModel.MenuTitle)
        {
            Menu = new NativeMenu
            {
                new NativeMenuItem(debug.ToggleDemoTitle) { Command = debug.ToggleDemoCommand },
                new NativeMenuItemSeparator(),
                new NativeMenuItem(DebugViewModel.LiveDemoTitle) { Command = debug.RunLiveDemoCommand },
                new NativeMenuItem(DebugViewModel.FileDemoTitle) { Command = debug.RunFileDemoCommand },
            },
        });
    }
}
