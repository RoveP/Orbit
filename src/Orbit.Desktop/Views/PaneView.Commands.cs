using Avalonia.Controls;
using Avalonia.Input.Platform;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>What can be done with the selection and the view, used by the menus, the shortcuts and the command palette.</summary>
public partial class PaneView
{
    private static bool Mac => OperatingSystem.IsMacOS();
    private static string ShiftCmd => Mac ? "⇧⌘" : "Ctrl+Shift+";

    // ---------- going places ----------

    private void OpenInNewTabs(IEnumerable<ItemViewModel> items)
    {
        if (Window?.Vm is not { } w || _tab is not { } tab) return;
        foreach (var l in items.Select(i => TabLocation(tab, i)).OfType<Location>().ToList()) w.NewTab(l, _pane);
    }

    private void OpenInOtherPane(IEnumerable<ItemViewModel> items)
    {
        if (Window?.Vm is not { } w || _tab is not { } tab) return;
        var locations = items.Select(i => TabLocation(tab, i)).OfType<Location>().ToList();
        if (!w.IsSplit) w.ToggleSplit(); // opens the second pane at the current folder
        var other = w.OtherPane(_pane!)!;
        foreach (var l in locations) other.AddTab(l);
        w.ActivePane = other;
    }

    /// <summary>Where a folder or archive in the list opens as a tab; null for other files.</summary>
    private static Location? TabLocation(TabViewModel tab, ItemViewModel i) =>
        i.IsInArchive ? i.IsDirectory ? Location.ForArchive(tab.Current.Archive, tab.Current.InnerOf(i.FullPath)) : null
        : i.IsDirectory ? Location.ForFolder(i.FullPath)
        : Archives.HasArchiveName(i.Name) ? Location.ForArchive(i.FullPath) : null;

    /// <summary>Goes to the folder a file is in and selects it there.</summary>
    public async void ShowInFolder(string path)
    {
        if (_tab is not { } tab || Path.GetDirectoryName(path) is not { } folder) return;
        tab.NavigateFolder(folder);
        await tab.LoadAsync();
        if (_tab != tab) return;
        SelectPath(path);
        FocusList();
    }

    private async Task CopyText(string text)
    {
        if (Window?.Clipboard is { } cb) await cb.SetTextAsync(text);
    }

    // ---------- creating, renaming ----------

    public async void AskNewFolder()
    {
        if (_tab is not { Current.Folder: not null } tab || Window is not { } owner) return;
        if (await PromptWindow.Ask(owner, "New folder", "Folder name", tab.FreeName("untitled folder"), "Create") is { } name)
            SelectAfterLoad(tab.NewFolder(name));
    }

    /// <summary>Any name and extension: "notes.md", "script.py", "Makefile".</summary>
    public async void AskNewFile()
    {
        if (_tab is not { Current.Folder: not null } tab || Window is not { } owner) return;
        if (await PromptWindow.Ask(owner, "New file", "File name, with any extension", tab.FreeName("untitled", ".txt"), "Create", selectStem: true) is { } name)
            SelectAfterLoad(tab.NewFile(name));
    }

    private async void AskRename(ItemViewModel item)
    {
        if (_tab is not { } tab || Window is not { } owner) return;
        if (await PromptWindow.Ask(owner, "Rename", $"New name for \"{item.Name}\"", item.Name, "Rename", selectStem: item.IsFile) is { } name)
            tab.Rename(item, name);
    }

    // ---------- archives ----------

    private static bool IsArchiveFile(ItemViewModel i) => i.IsFile && !i.IsInArchive && Archives.HasArchiveName(i.Name);

    /// <summary>Cmd/Ctrl+Shift+E: extracts the selected archives, or everything in the archive being browsed.</summary>
    public async void ExtractHere(bool newFolder = false)
    {
        if (_tab is not { } tab) return;
        if (tab.IsArchive)
        {
            var archive = tab.Current.Archive;
            var created = await tab.ExtractArchive(archive, newFolder);
            if (created.Count > 0 && _tab == tab) ShowInFolder(created[0]);
            return;
        }
        if (tab.IsTrash) return;
        var all = new List<string>();
        foreach (var a in SelectedItems().Where(IsArchiveFile).ToList()) all.AddRange(await tab.ExtractArchive(a.FullPath, newFolder));
        if (_tab == tab) SelectPaths(all);
    }

    /// <summary>Items picked inside an archive: extracted next to it (in a folder of the archive's name), or to a folder.</summary>
    private async Task ExtractItems(TabViewModel tab, IReadOnlyList<ItemViewModel> items, string destination, TabViewModel? show = null)
    {
        var created = await tab.ExtractFromArchive(items, destination);
        if (created.Count == 0) return;
        if (show != null) await show.LoadAsync();
        else tab.Status = $"Extracted {created.Count} item{(created.Count == 1 ? "" : "s")} to {destination}";
    }

    private async void CompressSelection(string format)
    {
        if (_tab is not { } tab) return;
        if (await tab.Compress(SelectedItems(), format) is { } made && _tab == tab) SelectPath(made);
    }

    private static string FolderName(string folder) => Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } n ? n : folder;

    private ContextMenu BuildArchiveItemMenu(List<ItemViewModel> items)
    {
        var tab = _tab!;
        var archive = tab.Current.Archive;
        var beside = Path.GetDirectoryName(archive)!;
        var menu = new ContextMenu();
        var list = menu.Items;
        list.Add(Item("Open", () => OpenItems(items)));
        if (items.Any(i => i.IsDirectory)) list.Add(Item("Open in new tab", () => OpenInNewTabs(items)));
        list.Add(new Separator());
        list.Add(Item($"Extract to \"{FolderName(beside)}\"", () => ExtractItems(tab, items, beside)));
        if (Window?.Vm.OtherPane(_pane!)?.SelectedTab is { Current.Folder: { } other } otherTab)
            list.Add(Item("Extract to the other pane", () => ExtractItems(tab, items, other, otherTab)));
        if (App.Shell.SupportsQuickLook) list.Add(Item("Quick Look", () => QuickLookSelection()));
        return menu;
    }

    private ContextMenu BuildArchiveBackgroundMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Extract all here", () => ExtractHere(), gesture: ShiftCmd + "E"));
        menu.Items.Add(Item($"Extract all to \"{Archives.StemOf(_tab!.Current.Archive)}/\"", () => ExtractHere(newFolder: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(SortMenu(_tab));
        menu.Items.Add(GroupMenu(_tab));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Refresh", _tab.Refresh));
        return menu;
    }

    // ---------- the command palette ----------

    /// <summary>What this pane offers in the command palette, for the current selection and place.</summary>
    public IEnumerable<PaletteCommand> PaletteCommands()
    {
        if (_tab is not { } tab) yield break;
        var sel = SelectedItems();
        var any = sel.Count > 0;
        var real = any && tab.AllowsFileActions;
        var folder = tab.Current.Folder;
        var trash = App.Shell.TrashName;
        const string F = "File", V = "View", N = "Go";

        yield return new("Open", "FolderIcon", () => OpenItems(sel), Mac ? "⌘↓" : "Enter", F, any && !tab.IsTrash);
        yield return new($"{PutBackLabel} from {trash}", "TrashIcon", PutBackSelection, Mac ? "⌘⌫" : "Ctrl+R", F, any && tab.IsTrash);
        yield return new("Delete immediately", "TrashIcon", DeleteSelectionForever, Mac ? "⌥⌘⌫" : "Del", F, any && tab.IsTrash);
        yield return new($"Empty {trash}", "TrashIcon", EmptyTrash, null, F, tab.IsTrash && tab.Items.Count > 0);
        yield return new("Open in new tab", "WindowIcon", () => OpenInNewTabs(sel), null, F, !tab.IsTrash && sel.Any(i => TabLocation(tab, i) != null));
        yield return new("Open in the other pane", "SplitIcon", () => OpenInOtherPane(sel), null, F, !tab.IsTrash && sel.Any(i => TabLocation(tab, i) != null));
        yield return new("New folder", "FolderIcon", AskNewFolder, ShiftCmd + "N", F, folder != null);
        yield return new("New file (any type)", "FileIcon", AskNewFile, null, F, folder != null);
        yield return new("Rename", "EditIcon", () => AskRename(sel[0]), "F2", F, real && sel.Count == 1);
        yield return new("Duplicate", "CopyIcon", DuplicateSelection, CmdLabel + "D", F, real);
        yield return new("Copy path", "CopyIcon", () => _ = CopyText(string.Join(Environment.NewLine, sel.Select(i => i.FullPath))), Mac ? "⌥⌘C" : "Ctrl+Shift+C", F, any);
        yield return new($"Move to {trash}", "TrashIcon", () => tab.MoveToTrash(sel), Mac ? "⌘⌫" : "Del", F, real);
        yield return new("Quick Look", "PreviewIcon", QuickLookSelection, "Space", F, any && App.Shell.SupportsQuickLook);
        yield return new($"Show in {App.Shell.FileManagerName}", "FolderIcon", () => App.Shell.Reveal(sel[0].FullPath), null, F, any && !tab.IsArchive);
        yield return new("Open file location", "FolderIcon", () => ShowInFolder(sel[0].FullPath), null, F, sel.Count == 1 && tab.ShowLocation && !tab.IsTrash);
        yield return new("Compress to ZIP", "ArchiveIcon", () => CompressSelection("zip"), null, F, real);
        yield return new("Compress to 7z", "ArchiveIcon", () => CompressSelection("7z"), null, F, real);
        yield return new("Extract here", "ExtractIcon", () => ExtractHere(), ShiftCmd + "E", F, !tab.IsTrash && sel.Any(IsArchiveFile));
        yield return new("Extract to a new folder", "ExtractIcon", () => ExtractHere(newFolder: true), null, F, !tab.IsTrash && sel.Any(IsArchiveFile));
        yield return new("Extract all", "ExtractIcon", () => ExtractHere(), ShiftCmd + "E", F, tab.IsArchive);
        yield return new("Calculate folder sizes", "SizeIcon", () => _ = tab.CalculateFolderSizes(), null, F, CanCalculateSizes);

        if (!tab.IsPage)
        {
            yield return new("View: Details", "DetailsIcon", () => tab.SetIconSize(0), CmdLabel + "2", V);
            foreach (var (size, name, icon) in Views.Skip(1)) yield return new("View: " + name, icon, () => tab.SetIconSize(size), size == App.Settings.LastIconSize ? CmdLabel + "1" : null, V);
            foreach (var g in Enum.GetValues<GroupBy>().Where(g => g != GroupBy.Attribute && (g != GroupBy.Location || tab.ShowLocation)))
                yield return new("Group by: " + Grouping.Label(g), "GroupIcon", () => tab.SetGroupBy(g), null, V);
            foreach (var a in TagCatalog.Attributes)
                yield return new("Group by: " + a.Name, "GroupIcon", () => tab.SetGroupBy(GroupBy.Attribute, a.Id), null, V);
            if (tab.GroupBy == GroupBy.Attribute)
                foreach (var a in TagCatalog.Attributes)
                    yield return new((tab.GroupAttributes.Contains(a.Id) ? "Stop grouping by: " : "Also group by: ") + a.Name, "GroupIcon", () => tab.ToggleGroupLevel(a.Id), null, V);
            foreach (var c in Columns(tab)) yield return new("Sort by: " + Grouping.Label(c), "SortIcon", () => tab.SortBy(c), null, V);
            if (!App.Settings.TagsInOneColumn)
                foreach (var a in TagCatalog.Attributes) yield return new("Sort by: " + a.Name, "SortIcon", () => tab.SortByAttribute(a.Id), null, V);
            yield return new(App.Settings.TagsInOneColumn ? "Give each attribute its own column" : "Show all attributes in one column", "DetailsIcon", ToggleTagColumns, null, V);
            yield return new("Use this view for all folders", "DetailsIcon", tab.UseViewEverywhere, null, V);
        }

        yield return new("Back", "BackIcon", tab.GoBack, CmdLabel + "[", N, tab.GoBackCommand.CanExecute(null));
        yield return new("Forward", "ForwardIcon", tab.GoForward, CmdLabel + "]", N, tab.GoForwardCommand.CanExecute(null));
        yield return new("Up", "UpIcon", tab.GoUp, Mac ? "⌘↑" : "Ctrl+Up", N, tab.CanGoUp);
        yield return new("Refresh", "RefreshIcon", tab.Refresh, CmdLabel + "R", N);
        yield return new("Type a path", "EditIcon", FocusPathBar, CmdLabel + "L", N);
        yield return new(tab.Current.IsStart ? tab.SearchPlaceholder : "Search here", "SearchIcon", FocusSearch, CmdLabel + "F", N);
        if (folder != null)
        {
            yield return new($"Show this folder in {App.Shell.FileManagerName}", "FolderIcon", () => App.Shell.Reveal(folder), null, N);
            yield return new("Open terminal here", "TerminalIcon", () => App.Shell.OpenTerminal(folder), null, N);
        }
    }
}
