using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Orbit.Desktop.Services.Platform;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Properties;

namespace Orbit.Desktop.Views;

/// <summary>
/// What the system adds to the window: Open with, Show in Explorer / Finder, Open in Terminal, Properties, the
/// Windows shell menu ("Show more options"), and the background settings (start at sign-in, open folders in Orbit).
/// </summary>
public partial class MainWindow
{
    private static string RevealName => OperatingSystem.IsMacOS() ? "Show in Finder" : "Show in Explorer";

    /// <summary>The platform items at the end of the item menu.</summary>
    private List<Control> PlatformItems(IReadOnlyList<ItemRow> rows)
    {
        var items = new List<Control>();
        if (rows.Count == 0 || rows[0].InArchive != null || rows.Any(r => r.Trashed != null)) return items;
        var one = rows.Count == 1 ? rows[0] : null;
        var paths = rows.Select(r => r.Path).ToList();
        if (one is { IsDirectory: false } && OperatingSystem.IsWindows()) items.Add(Item("Open with…", () => SystemShell.OpenWith(one.Path, this)));
        if (one != null) items.Add(Item(RevealName, () => SystemShell.Reveal(one.Path)));
        var folder = one is { IsDirectory: true } ? one.Path : Path.GetDirectoryName(paths[0]);
        if (folder != null) items.Add(Item("Open in Terminal", () => SystemShell.OpenTerminal(folder)));
        items.Add(Item("Properties", () => ShowProperties(paths), OperatingSystem.IsMacOS() ? "Mod+I" : "Alt+Enter"));
        if (OperatingSystem.IsWindows())
            items.Add(Item("Show more options", () => ShowShellMenu(paths), "Shift+F10"));
        return items;
    }

    /// <summary>The platform items in the empty-space menu of a folder.</summary>
    private List<Control> FolderPlatformItems(string folder)
    {
        var items = new List<Control>
        {
            Item("Open in Terminal", () => SystemShell.OpenTerminal(folder)),
            Item("Properties", () => ShowProperties([folder])),
        };
        if (OperatingSystem.IsWindows())
            items.Add(Item("Show more options", () => ShellContextMenu.ShowForFolderBackground(this, folder, PointerScreen())));
        return items;
    }

    public void ShowProperties(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        new PropertiesWindow(paths, Services).Show(this);
    }

    private PixelPoint _lastPointer;

    private PixelPoint PointerScreen() => _lastPointer;

    private void ShowShellMenu(IReadOnlyList<string> paths)
    {
        if (!ShellContextMenu.ShowForItems(this, paths, PointerScreen(), extended: true))
            SystemShell.ShowSystemProperties(paths, this);
        _ = _tab?.LoadAsync(); // the system's menu may have renamed, deleted or made files
    }

    private void SetUpPlatform()
    {
        AddHandler(PointerMovedEvent, (_, e) => _lastPointer = this.PointToScreen(e.GetPosition(this)), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) => _lastPointer = this.PointToScreen(e.GetPosition(this)), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Keys for the platform commands. True when handled.</summary>
    private bool HandlePlatformKey(KeyEventArgs e)
    {
        var rows = SelectedRows.Where(r => r.InArchive == null && r.Trashed == null).Select(r => r.Path).ToList();
        var properties = OperatingSystem.IsMacOS() ? e.Key == Key.I && e.KeyModifiers == KeyModifiers.Meta
                                                   : e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Alt;
        if (properties)
        {
            ShowProperties(rows.Count > 0 ? rows : CurrentFolder is { } f ? [f] : []);
            return true;
        }
        if (OperatingSystem.IsWindows() && (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) && rows.Count > 0)
        {
            ShowShellMenu(rows);
            return true;
        }
        return false;
    }

    /// <summary>The background settings, for the command palette.</summary>
    private IEnumerable<(string Title, Action Run)> PlatformSettings()
    {
        var atLogin = StartAtLogin.Get();
        yield return (atLogin ? "Don't start Orbit when I sign in" : "Start Orbit when I sign in", () =>
        {
            try { StartAtLogin.Set(!atLogin); }
            catch (Exception ex) { _ = Dialogs.ShowErrorAsync(this, ex.Message); }
        });
        if (DefaultExplorer.IsSupported)
        {
            var isDefault = DefaultExplorer.IsDefault;
            yield return (isDefault ? "Open folders in Windows Explorer again" : "Open folders in Orbit by default", () =>
            {
                try { if (isDefault) DefaultExplorer.Restore(); else DefaultExplorer.Set(); }
                catch (Exception ex) { _ = Dialogs.ShowErrorAsync(this, ex.Message); }
            });
        }
    }
}
