using Avalonia.Controls;
using Avalonia.Input;
using Orbit.Desktop.Services.Files;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Pages;

namespace Orbit.Desktop.Views;

/// <summary>
/// The menu bar on macOS (File, Edit, View, Go), where Mac apps keep their commands and shortcuts. Windows has no menu
/// bar; there the same commands are in the toolbar, the right-click menus and the command palette.
/// </summary>
public partial class MainWindow
{
    private void SetUpMacMenu()
    {
        if (!OperatingSystem.IsMacOS()) return;
        NativeMenu.SetMenu(this, new NativeMenu
        {
            Sub("File",
                Cmd("New Tab", "Cmd+T", () => _vm?.NewTab(new WelcomeNav())),
                Cmd("New Folder", "Cmd+Shift+N", () => _ = NewFolderAsync()),
                new NativeMenuItemSeparator(),
                Cmd("Close Tab", "Cmd+W", () => { if (_vm != null) _vm.CloseTab(_vm.Tab); }),
                new NativeMenuItemSeparator(),
                Cmd("New Attribute…", null, () => _ = RunCommandAsync(PageCommands.NewAttribute)),
                Cmd("New Orbit…", null, () => _ = NewOrbitAsync()),
                Cmd("Rules…", null, () => _ = ShowRulesAsync()),
                new NativeMenuItemSeparator(),
                Cmd("Move to Trash", "Cmd+Back", () => _ = DeleteAsync(permanently: false))),
            Sub("Edit",
                Cmd("Undo", "Cmd+Z", () => _ = UndoAsync(redo: false)),
                Cmd("Redo", "Cmd+Shift+Z", () => _ = UndoAsync(redo: true)),
                new NativeMenuItemSeparator(),
                Cmd("Cut", "Cmd+X", () => Copy(cut: true)),
                Cmd("Copy", "Cmd+C", () => Copy(cut: false)),
                Cmd("Paste", "Cmd+V", () => _ = PasteAsync()),
                Cmd("Select All", "Cmd+A", () => ActiveList.SelectAll()),
                new NativeMenuItemSeparator(),
                Cmd("Rename…", null, () => _ = RenameAsync()),
                Cmd("Attributes…", "Cmd+G", () => OpenAttributesMenu()),
                new NativeMenuItemSeparator(),
                Cmd("Find", "Cmd+F", () => { SearchBox.Focus(); SearchBox.SelectAll(); })),
            Sub("View",
                Cmd("As Details", "Cmd+Shift+1", () => _tab?.SetIconSize(0)),
                Cmd("As Icons", "Cmd+Shift+2", () => _tab?.SetIconSize(96)),
                new NativeMenuItemSeparator(),
                Cmd("Show Preview", "Alt+P", () => ShowPreview(!Services.Settings.ShowPreview)),
                Cmd("Show Hidden Files", "Cmd+Shift+OemPeriod", ToggleHidden),
                new NativeMenuItemSeparator(),
                Cmd("Command Palette…", "Cmd+K", () => _ = OpenPaletteAsync()),
                Cmd("Refresh", "Cmd+R", () => _tab?.RefreshCommand.Execute(null))),
            Sub("Go",
                Cmd("Back", "Cmd+OemOpenBrackets", () => _tab?.BackCommand.Execute(null)),
                Cmd("Forward", "Cmd+OemCloseBrackets", () => _tab?.ForwardCommand.Execute(null)),
                Cmd("Enclosing Folder", "Cmd+Up", () => _tab?.UpCommand.Execute(null)),
                new NativeMenuItemSeparator(),
                Cmd("Home", "Cmd+Shift+H", () => _tab?.Navigate(new HomeNav())),
                Cmd("Computer", "Cmd+Shift+C", () => _tab?.Navigate(new ComputerNav())),
                Cmd("Trash", null, () => _tab?.Navigate(new TrashNav())),
                new NativeMenuItemSeparator(),
                Cmd("Go to Folder…", "Cmd+Shift+G", EditAddress)),
        });
    }

    private static NativeMenuItem Sub(string header, params NativeMenuItemBase[] items)
    {
        var menu = new NativeMenu();
        foreach (var i in items) menu.Add(i);
        return new NativeMenuItem(header) { Menu = menu };
    }

    private static NativeMenuItem Cmd(string header, string? gesture, Action run)
    {
        var item = new NativeMenuItem(header);
        if (gesture != null) item.Gesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) => run();
        return item;
    }
}
