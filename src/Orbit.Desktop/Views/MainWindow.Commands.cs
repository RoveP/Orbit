using Orbit.Desktop.Services.Platform;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Archives;
using Orbit.Desktop.Services.Files;
using Orbit.Desktop.Services.Shell;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Pages;
using Orbit.Desktop.Views.Palette;
using Orbit.Desktop.Views.Preview;

namespace Orbit.Desktop.Views;

/// <summary>
/// The window's commands: file operations (with undo), the item and background menus, the pages, the preview pane, the
/// command palette, and Orbit and rule menus. The list and its layout are in MainWindow.axaml.cs.
/// </summary>
public partial class MainWindow : IPageHost
{
    /// <summary>What Cut or Copy put on Orbit's clipboard (the system clipboard comes on top of this where it can).</summary>
    private static (IReadOnlyList<string> Paths, bool Cut, string? Archive)? s_clipboard;

    private PreviewPane? _preview;

    private AppServices Services => _vm!.App;

    // ---------- pages ----------

    AppServices IPageHost.App => Services;
    void IPageHost.Navigate(NavLocation location, bool newTab) => _vm?.Navigate(location, newTab);
    void IPageHost.Search(string query) { if (query.Trim().Length > 0) _vm?.Tab.Navigate(new SearchNav(query.Trim())); }
    void IPageHost.OpenFile(string path) => Places.Open(path);
    void IPageHost.RunCommand(string id) => _ = RunCommandAsync(id);
    IReadOnlyList<(string Name, string Path)> IPageHost.QuickAccess =>
        Services.Settings.Pinned.Select(p => (Path.GetFileName(p.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : p, p)).ToList();
    IReadOnlyList<(string Name, string Path)> IPageHost.CloudFolders => Cloud.Roots();
    IReadOnlyList<string> IPageHost.RecentFiles => RecentFiles.Get(12);
    IReadOnlyList<(string Name, string Path)> IPageHost.Drives => Places.Drives().Select(d => (d.Name, d.Path)).ToList();

    private Control? CreatePage(NavLocation location) => location switch
    {
        HomeNav => new HomePage(this),
        WelcomeNav => new WelcomePage(this),
        _ => null,
    };

    public async Task RunCommandAsync(string id)
    {
        if (_vm is not { } vm) return;
        switch (id)
        {
            case PageCommands.NewAttribute:
                if (await Dialogs.PromptAsync(this, "New attribute", "Name (like Team, Status or Client)", okText: "Create") is { } r)
                    await TryAsync(() => { vm.NewAttribute(r.Text); return Task.CompletedTask; });
                break;
            case PageCommands.NewOrbit: await NewOrbitAsync(); break;
            case PageCommands.NewRule: await NewRuleAsync(CurrentFolder); break;
            case PageCommands.Home: vm.Tab.Navigate(new HomeNav()); break;
            case PageCommands.Palette: await OpenPaletteAsync(); break;
        }
    }

    // ---------- preview ----------

    private void SetUpPreview()
    {
        _preview = new PreviewPane { ThumbnailProvider = ThumbnailAsync };
        PreviewHost.Child = _preview;
        ShowPreview(Services.Settings.ShowPreview);
        PreviewSplitter.DragCompleted += (_, _) =>
        {
            Services.Settings.PreviewWidth = Body.ColumnDefinitions[2].ActualWidth;
            Services.Settings.Save();
        };
    }

    private static async Task<Bitmap?> ThumbnailAsync(string path, int size, CancellationToken ct) =>
        await Thumbnails.GetThumbnailAsync(path, size, ct) ?? await Thumbnails.GetIconAsync(path, Directory.Exists(path), size, ct);

    /// <summary>Shows or hides the preview pane (Alt+P), remembered for next time.</summary>
    public void ShowPreview(bool show)
    {
        Services.Settings.ShowPreview = show;
        Services.Settings.Save();
        ApplyPreview();
    }

    /// <summary>The pane shows when it's on and the tab lists items (not on the pages).</summary>
    private void ApplyPreview()
    {
        if (_preview == null) return;
        var show = Services.Settings.ShowPreview;
        var pageOrNone = _tab?.IsPage ?? true;
        PreviewHost.IsVisible = PreviewSplitter.IsVisible = show && !pageOrNone;
        PreviewToggle.IsChecked = show;
        // The card around the files reaches the window's edge unless the preview sits beside it.
        Card.Margin = new Avalonia.Thickness(0, 6, PreviewHost.IsVisible ? 0 : 8, 8);
        Body.ColumnDefinitions[2].Width = PreviewHost.IsVisible ? new GridLength(Math.Clamp(Services.Settings.PreviewWidth, 240, 900)) : GridLength.Auto;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_preview == null || !PreviewHost.IsVisible) return;
        var rows = SelectedRows;
        var row = rows.Count == 1 && rows[0].InArchive == null ? rows[0] : null;
        _preview.Path = row?.Path;
        _preview.Chips = row?.Chips;
    }

    // ---------- the selection and where things go ----------

    /// <summary>The folder the tab shows (null in value views, searches and pages).</summary>
    private string? CurrentFolder => _tab?.Current is FolderNav f ? f.Path : null;

    /// <summary>Where pasting puts things: the one selected folder, else the folder shown.</summary>
    private string? PasteTarget(IReadOnlyList<ItemRow> rows) =>
        rows is [{ IsDirectory: true, InArchive: null, Trashed: null } folder] ? folder.Path : CurrentFolder;

    private static IReadOnlyList<string> Paths(IReadOnlyList<ItemRow> rows) => rows.Select(r => r.Path).ToList();

    /// <summary>Runs a change, showing what went wrong in a dialog.</summary>
    private async Task TryAsync(Func<Task> change)
    {
        try { await change(); }
        catch (Exception ex) when (ex is FileOperationException or ArchiveException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or ArgumentException)
        {
            await Dialogs.ShowErrorAsync(this, ex.Message);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Reloads the tab now and selects these paths (after a rename, paste or new folder).</summary>
    private async Task ShowAndSelectAsync(IEnumerable<string> paths)
    {
        if (_tab is not { } tab) return;
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        await tab.LoadAsync();
        Select(tab.Rows.Where(r => set.Contains(r.Path)));
        ActiveList.Focus();
    }

    // ---------- file commands ----------

    public void Copy(bool cut)
    {
        var rows = SelectedRows.Where(r => r.Trashed == null).ToList();
        if (rows.Count == 0) return;
        if (rows[0].InArchive is { } archive)
        {
            // Files in an archive aren't files yet: Orbit keeps them itself and extracts them on paste.
            s_clipboard = (Paths(rows), false, archive);
            _ = ClipboardText.SetAsync(this, string.Join(Environment.NewLine, Paths(rows)));
            return;
        }
        s_clipboard = null;
        _ = ClipboardFiles.SetAsync(this, Paths(rows), cut); // the system clipboard: other apps can paste them too
    }

    public async Task PasteAsync()
    {
        if (PasteTarget(SelectedRows) is not { } target) return;
        var clip = s_clipboard;
        if (clip == null && await ClipboardFiles.GetAsync(this) is { } files) clip = (files.Paths, files.Cut, null);
        if (clip is not { } c) return;
        clip = c;
        await TryAsync(async () =>
        {
            IReadOnlyList<string> made;
            if (clip.Value.Archive is { } archive)
                made = await Services.ArchiveOps.ExtractIntoAsync(archive, clip.Value.Paths.Select(p => ArchiveService.InnerOf(archive, p)).ToList(), target, CancellationToken.None);
            else if (clip.Value.Cut)
            {
                made = await Services.FileOps.MoveAsync(clip.Value.Paths, target);
                ClipboardFiles.ForgetCut(); // a cut pastes once
            }
            else made = await Services.FileOps.CopyAsync(clip.Value.Paths, target);
            Services.RaiseFoldersChanged([target]);
            if (string.Equals(target, CurrentFolder, StringComparison.OrdinalIgnoreCase)) await ShowAndSelectAsync(made);
        });
    }

    public async Task RenameAsync()
    {
        var rows = SelectedRows;
        if (rows is not [{ InArchive: null, Trashed: null } row]) return;
        var name = row.Name;
        var r = await Dialogs.PromptAsync(this, "Rename", "New name", name, "Rename");
        if (r == null || r.Text == name) return;
        await TryAsync(async () =>
        {
            var path = await Services.FileOps.RenameAsync(row.Path, r.Text);
            await ShowAndSelectAsync([path]);
        });
    }

    public async Task DeleteAsync(bool permanently)
    {
        var rows = SelectedRows.Where(r => r.InArchive == null).ToList();
        if (rows.Count == 0) return;
        if (rows.All(r => r.Trashed != null))
        {
            await DeleteFromTrashAsync(rows);
            return;
        }
        rows = rows.Where(r => r.Trashed == null).ToList();
        var what = rows.Count == 1 ? $"\"{rows[0].Name}\"" : $"{rows.Count} items";
        if (permanently && !await Dialogs.ConfirmAsync(this, "Delete permanently?", $"{what} will be deleted for good. This can't be undone.", "Delete", destructive: true))
            return;
        var next = NextAfter(rows);
        await TryAsync(async () =>
        {
            await Services.FileOps.DeleteAsync(Paths(rows), permanently);
            if (_tab != null) await _tab.LoadAsync();
            if (next != null && _tab?.Rows.Contains(next) == true) Select([next]);
        });
    }

    /// <summary>The row to select after these go: the one after the last of them, else the one before.</summary>
    private ItemRow? NextAfter(IReadOnlyList<ItemRow> rows)
    {
        if (_tab == null) return null;
        var gone = rows.ToHashSet();
        var all = _tab.Rows;
        var last = all.ToList().FindLastIndex(gone.Contains);
        return all.Skip(last + 1).FirstOrDefault(r => !gone.Contains(r)) ?? all.Take(last).LastOrDefault(r => !gone.Contains(r));
    }

    public async Task NewFolderAsync()
    {
        if (CurrentFolder is not { } folder) return;
        await TryAsync(async () =>
        {
            var path = await Services.FileOps.NewFolderAsync(folder);
            await ShowAndSelectAsync([path]);
            var r = await Dialogs.PromptAsync(this, "New folder", "Name", Path.GetFileName(path), "OK");
            if (r != null && r.Text != Path.GetFileName(path))
                await ShowAndSelectAsync([await Services.FileOps.RenameAsync(path, r.Text)]); // one undo step with the new folder
        });
    }

    private async Task UndoAsync(bool redo)
    {
        var undo = Services.Undo;
        if (redo ? !undo.CanRedo : !undo.CanUndo) return;
        await TryAsync(() => redo ? undo.RedoAsync() : undo.UndoAsync());
        if (_tab != null) await _tab.LoadAsync();
    }

    private async Task DeleteFromTrashAsync(IReadOnlyList<ItemRow> rows)
    {
        var items = rows.Select(r => r.Trashed).OfType<TrashItem>().ToList();
        var what = items.Count == 1 ? $"\"{items[0].Name}\"" : $"{items.Count} items";
        if (!await Dialogs.ConfirmAsync(this, "Delete permanently?", $"{what} will be deleted for good. This can't be undone.", "Delete", destructive: true)) return;
        await TryAsync(async () => { await Services.FileOps.DeleteFromTrashAsync(items); if (_tab != null) await _tab.LoadAsync(); });
    }

    private async Task RestoreAsync(IReadOnlyList<ItemRow> rows)
    {
        var items = rows.Select(r => r.Trashed).OfType<TrashItem>().Where(t => t.CanRestore).ToList();
        if (items.Count == 0) return;
        await TryAsync(async () => { await Services.FileOps.RestoreAsync(items); if (_tab != null) await _tab.LoadAsync(); });
    }

    private async Task EmptyTrashAsync()
    {
        if (!await Dialogs.ConfirmAsync(this, $"Empty the {Trash.Name}?", "Everything in it will be deleted for good. This can't be undone.", "Empty", destructive: true)) return;
        await TryAsync(async () => { await Services.FileOps.EmptyTrashAsync(); if (_tab != null) await _tab.LoadAsync(); });
    }

    private async Task CompressAsync(IReadOnlyList<ItemRow> rows, ArchiveFormat format)
    {
        await TryAsync(async () =>
        {
            var made = await Services.ArchiveOps.CompressAsync(Paths(rows), format, CancellationToken.None);
            PushDeleteUndo("compress", made);
            Services.RaiseFoldersChanged([Path.GetDirectoryName(made)]);
            await ShowAndSelectAsync([made]);
        });
    }

    private async Task ExtractAsync(ItemRow row, bool toOwnFolder)
    {
        await TryAsync(async () =>
        {
            var folder = Path.GetDirectoryName(row.Path)!;
            var made = toOwnFolder
                ? await Services.ArchiveOps.ExtractToFolderAsync(row.Path, folder, CancellationToken.None)
                : await Services.ArchiveOps.ExtractHereAsync(row.Path, CancellationToken.None);
            PushDeleteUndo("extract", made);
            Services.RaiseFoldersChanged([folder]);
            await ShowAndSelectAsync([made]);
        });
    }

    /// <summary>An undo step for something made from scratch (an archive, an extracted folder): undo sends it to the trash.</summary>
    private void PushDeleteUndo(string what, string made)
    {
        TrashResult? trashed = null;
        Services.Undo.Push(new UndoEntry($"{what} of \"{Path.GetFileName(made)}\"",
            async () =>
            {
                trashed = await Task.Run(() => Trash.MoveToTrash([made])[0]);
                Services.RaiseFoldersChanged([Path.GetDirectoryName(made)]);
            },
            async () =>
            {
                if (trashed?.TrashPath is { } t && Trash.List().FirstOrDefault(i => i.Path == t) is { } item) await Trash.RestoreAsync([item]);
                Services.RaiseFoldersChanged([Path.GetDirectoryName(made)]);
            }));
    }

    /// <summary>Asks what to do when a pasted item's name is taken.</summary>
    private async Task<ConflictChoice> ResolveConflictAsync(string name) =>
        await Dialogs.ConfirmAsync(this, "Replace it?", $"There's already an item called \"{name}\" here. Replace it, or keep both?", "Replace", destructive: true)
            ? ConflictChoice.Replace : ConflictChoice.KeepBoth;

    /// <summary>Tagging from this window becomes undoable.</summary>
    private void OnValuesChanged(MainViewModel.TagChange c)
    {
        var store = Services.Store;
        var name = store.GetTag(c.ValueId)?.FullName ?? "value";
        var what = $"{(c.Added ? "add" : "remove")} \"{name}\" on {(c.Paths.Count == 1 ? Path.GetFileName(c.Paths[0]) : $"{c.Paths.Count} items")}";
        void Apply(bool add)
        {
            if (store.GetTag(c.ValueId) == null) throw new InvalidOperationException($"\"{name}\" was deleted.");
            if (add) store.AddTag(c.Paths, c.ValueId); else store.RemoveTag(c.Paths, c.ValueId);
            Services.RaiseTagsChanged();
        }
        Services.Undo.Push(new UndoEntry(what, () => { Apply(!c.Added); return Task.CompletedTask; }, () => { Apply(c.Added); return Task.CompletedTask; }));
    }

    // ---------- menus ----------

    private static MenuItem Item(string header, Action click, string? gesture = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) mi.InputGesture = KeyGesture.Parse(gesture.Replace("Mod", OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl"));
        mi.Click += (_, _) => click();
        return mi;
    }

    private static MenuItem Sub(string header, List<Control> items) => new() { Header = header, ItemsSource = items };

    /// <summary>The right-click menu for the selected rows (or the empty space of the list when there are none).</summary>
    private List<Control> ItemMenu(MainViewModel vm, IReadOnlyList<ItemRow> rows)
    {
        var tab = vm.Tab;
        var items = new List<Control>();
        if (rows.Count == 0)
        {
            if (tab.Current is TrashNav) return [Item("Empty " + Trash.Name + "…", () => _ = EmptyTrashAsync())];
            if (CurrentFolder is { } here)
            {
                items.Add(Item("New folder", () => _ = NewFolderAsync(), "Mod+Shift+N"));
                items.Add(Item("Paste", () => _ = PasteAsync(), "Mod+V"));
                items.Add(new Separator());
                items.Add(Item("New rule for this folder…", () => _ = NewRuleAsync(here)));
                items.Add(Item(vm.IsPinned(here) ? "Unpin from Quick access" : "Pin to Quick access", () => { if (vm.IsPinned(here)) vm.Unpin(here); else vm.Pin(here); }));
                items.Add(new Separator());
                items.AddRange(FolderPlatformItems(here));
                items.Add(new Separator());
            }
            if (tab.Current is TagNav t) items.Add(Item(t.OrbitId == null ? "Save as Orbit…" : "Edit Orbit…", () => _ = SaveTabAsOrbitAsync(t)));
            items.Add(Sub("Sort by", ViewMenus.Sort(tab, vm)));
            items.Add(Sub("Group by", ViewMenus.Group(tab, vm)));
            items.Add(Sub("View", ViewMenus.Layout(tab)));
            items.Add(Item("Refresh", () => tab.RefreshCommand.Execute(null), "F5"));
            return items;
        }

        if (rows.All(r => r.Trashed != null))
        {
            items.Add(Item("Restore", () => _ = RestoreAsync(rows), enabled: rows.Any(r => r.Trashed!.CanRestore)));
            items.Add(Item("Delete permanently…", () => _ = DeleteFromTrashAsync(rows), "Delete"));
            return items;
        }

        var one = rows.Count == 1 ? rows[0] : null;
        var inArchive = rows[0].InArchive != null;
        items.Add(Item("Open", () => { foreach (var r in rows.Take(16)) tab.Open(r); }, "Enter"));
        if (rows.All(r => r.IsDirectory) && !inArchive)
            items.Add(Item("Open in new tab", () => { foreach (var r in rows) vm.NewTab(new FolderNav(r.Path), select: r == rows[^1]); }));
        if (one != null && !inArchive && ArchiveService.IsArchive(one.Path))
        {
            items.Add(Item("Open as folder", () => tab.Navigate(new ArchiveNav(one.Path, ""))));
            items.Add(Item("Extract here", () => _ = ExtractAsync(one, toOwnFolder: false), "Mod+Shift+E"));
            items.Add(Item($"Extract to \"{ArchiveService.StemOf(one.Path)}{Path.DirectorySeparatorChar}\"", () => _ = ExtractAsync(one, toOwnFolder: true)));
        }
        if (one != null && tab.Current is not FolderNav && !inArchive)
            items.Add(Item("Show in folder", () => { if (Path.GetDirectoryName(one.Path) is { } d) { vm.Tab.Navigate(new FolderNav(d)); _ = ShowAndSelectAsync([one.Path]); } }));
        items.Add(new Separator());

        if (!inArchive) items.Add(Sub("Attributes", TagMenus.ForItems(this, vm, rows)));
        items.Add(new Separator());
        if (!inArchive) items.Add(Item("Cut", () => Copy(cut: true), "Mod+X"));
        items.Add(Item("Copy", () => Copy(cut: false), "Mod+C"));
        if (one is { IsDirectory: true } && !inArchive) items.Add(Item("Paste into folder", () => _ = PasteAsync(), "Mod+V"));
        items.Add(Item("Copy path", () => _ = ClipboardText.SetAsync(this, string.Join(Environment.NewLine, Paths(rows)))));
        if (!inArchive)
        {
            items.Add(new Separator());
            items.Add(Item("Rename…", () => _ = RenameAsync(), "F2", one != null));
            items.Add(Item($"Move to {Trash.Name}", () => _ = DeleteAsync(false), "Delete"));
            items.Add(Sub("Compress to", [Item("ZIP file", () => _ = CompressAsync(rows, ArchiveFormat.Zip)), Item("7z file", () => _ = CompressAsync(rows, ArchiveFormat.SevenZip))]));
            if (one is { IsDirectory: true })
            {
                items.Add(new Separator());
                items.Add(Item(vm.IsPinned(one.Path) ? "Unpin from Quick access" : "Pin to Quick access",
                    () => { if (vm.IsPinned(one.Path)) vm.Unpin(one.Path); else vm.Pin(one.Path); }));
                items.Add(Item("New rule for this folder…", () => _ = NewRuleAsync(one.Path)));
            }
        }
        if (PlatformItems(rows) is { Count: > 0 } platform)
        {
            items.Add(new Separator());
            items.AddRange(platform);
        }
        if (ItemMenuExtras?.Invoke(this, rows) is { Count: > 0 } extra)
        {
            items.Add(new Separator());
            items.AddRange(extra);
        }
        return items;
    }

    /// <summary>More items for the item menu from the platform (Open with, Properties, Open in Terminal…).</summary>
    public static Func<MainWindow, IReadOnlyList<ItemRow>, List<Control>>? ItemMenuExtras { get; set; }

    /// <summary>What the sidebar's menus get on top of the value and attribute ones.</summary>
    private List<Control> SidebarExtras(MainViewModel vm, SidebarEntry entry)
    {
        var items = new List<Control>();
        if (entry.OrbitId is { } orbitId && Services.Store.GetOrbits().FirstOrDefault(o => o.Id == orbitId) is { } orbit)
        {
            items.Add(Item("Open in new tab", () => vm.NewTab(entry.Target)));
            items.Add(Item("Edit Orbit…", () => _ = EditOrbitAsync(orbit)));
            items.Add(Item("Delete Orbit…", () => _ = DeleteOrbitAsync(orbit)));
            return items;
        }
        if (entry.ValueId is { } v) items.Add(Item("Save as Orbit…", () => _ = OrbitDialogAsync(null, [v], null)));
        else if (entry is AttributeEntry { AttributeId: { } a }) items.Add(Item("Save as Orbit…", () => _ = OrbitDialogAsync(null, null, [a])));
        if (entry.Target is FolderNav f)
        {
            items.Add(Item("Open in new tab", () => vm.NewTab(f)));
            if (entry.PinnedPath is { } pin) items.Add(Item("Unpin from Quick access", () => vm.Unpin(pin)));
            items.Add(Item("New rule for this folder…", () => _ = NewRuleAsync(f.Path)));
        }
        return items;
    }

    // ---------- Orbits and rules ----------

    private Task NewOrbitAsync() => _tab?.Current is TagNav { OrbitId: null } t
        ? OrbitDialogAsync(null, t.Values, t.Attributes)
        : OrbitDialogAsync(null, null, null);

    private Task SaveTabAsOrbitAsync(TagNav t) =>
        t.OrbitId is { } id && Services.Store.GetOrbits().FirstOrDefault(o => o.Id == id) is { } orbit
            ? EditOrbitAsync(orbit)
            : OrbitDialogAsync(null, t.Values, t.Attributes);

    private Task EditOrbitAsync(OrbitDef orbit) => OrbitDialogAsync(orbit, null, null);

    private async Task OrbitDialogAsync(OrbitDef? existing, long[]? values, long[]? attributes)
    {
        var saved = await OrbitDialog.ShowAsync(this, Services.Store, existing, values, attributes);
        if (saved == null || _vm == null) return;
        Services.RaiseOrbitsChanged();
        if (existing == null && NavLocation.ParseTags(saved.View) is { } t) _vm.Tab.Navigate(t with { OrbitId = saved.Id });
    }

    private async Task DeleteOrbitAsync(OrbitDef orbit)
    {
        if (!await Dialogs.ConfirmAsync(this, "Delete Orbit?", $"\"{orbit.Name}\" goes from the sidebar. The items and their values stay.", "Delete", destructive: true)) return;
        Services.Store.DeleteOrbit(orbit.Id);
        Services.RaiseOrbitsChanged();
    }

    private async Task NewRuleAsync(string? folder)
    {
        if (Services.Rules is not { } engine) return;
        await RuleDialog.ShowAsync(this, Services, engine, null, folder);
    }

    private async Task ShowRulesAsync()
    {
        if (Services.Rules is { } engine) await RulesDialog.ShowAsync(this, Services, engine);
    }

    // ---------- command palette ----------

    public async Task OpenPaletteAsync()
    {
        if (_vm is not { } vm) return;
        var rows = SelectedRows.Where(r => r.InArchive == null && r.Trashed == null).ToList();
        string Keys(string k) => KeyNames.Of(k);
        PaletteItem Cmd(string title, string? keys, TagIcon? icon, Action run, params string[] words) =>
            new(title, keys == null ? null : Keys(keys), PaletteGroups.Commands, icon, null, () => { run(); return Task.CompletedTask; }, words);
        var commands = new List<PaletteItem>
        {
            Cmd("New tab", "Mod+T", UiIcons.Plus, () => vm.NewTab(new WelcomeNav()), "open"),
            Cmd("Close tab", "Mod+W", UiIcons.Close, () => vm.CloseTab(vm.Tab)),
            Cmd("Home", null, UiIcons.For("home"), () => vm.Tab.Navigate(new HomeNav()), "start"),
            Cmd("Welcome to Orbit", null, TagIcons.Find("orbit"), () => vm.Tab.Navigate(new WelcomeNav()), "help", "getting started"),
            Cmd("This computer", null, UiIcons.Computer, () => vm.Tab.Navigate(new ComputerNav()), "drives", "volumes"),
            Cmd(Trash.Name, null, UiIcons.Trash, () => vm.Tab.Navigate(new TrashNav()), "deleted", "bin", "trash", "recycle"),
            Cmd("New attribute…", null, TagIcons.Find("tag"), () => _ = RunCommandAsync(PageCommands.NewAttribute)),
            Cmd("New Orbit…", null, TagIcons.Find("orbit"), () => _ = NewOrbitAsync(), "saved view"),
            Cmd("Rules…", null, TagIcons.Find("bolt"), () => _ = ShowRulesAsync(), "automatic", "folder rules"),
            Cmd("Toggle preview pane", "Alt+P", UiIcons.PreviewPane, () => ShowPreview(!Services.Settings.ShowPreview)),
            Cmd(Services.Settings.ShowHidden ? "Hide hidden items" : "Show hidden items", null, null, ToggleHidden),
            Cmd("Details view", "Mod+Shift+1", UiIcons.Details, () => vm.Tab.SetIconSize(0)),
            Cmd("Icons view", "Mod+Shift+2", UiIcons.Grid, () => vm.Tab.SetIconSize(96)),
        };
        foreach (var (title, run) in PlatformSettings()) commands.Add(Cmd(title, null, null, run, "settings", "login", "startup", "default"));
        if (Services.Undo.UndoLabel is { } u) commands.Add(Cmd(u, "Mod+Z", null, () => _ = UndoAsync(false), "undo"));
        if (Services.Undo.RedoLabel is { } r) commands.Add(Cmd(r, "Mod+Y", null, () => _ = UndoAsync(true), "redo"));
        if (CurrentFolder is { } here)
        {
            commands.Add(Cmd("New folder", "Mod+Shift+N", TagIcons.Find("folder"), () => _ = NewFolderAsync()));
            commands.Add(Cmd("New rule for this folder…", null, TagIcons.Find("bolt"), () => _ = NewRuleAsync(here)));
        }
        if (_tab?.Current is TagNav t) commands.Add(Cmd(t.OrbitId == null ? "Save as Orbit…" : "Edit Orbit…", null, TagIcons.Find("orbit"), () => _ = SaveTabAsOrbitAsync(t)));
        var folders = ((IPageHost)this).QuickAccess.Concat(Cloud.Roots()).Concat(((IPageHost)this).Drives);
        var items = commands.Concat(PaletteItems.Build(Services, loc => vm.Tab.Navigate(loc),
            rows.Count > 0 ? tag => { vm.SetValue(rows, tag.Id, true); return Task.CompletedTask; } : null, folders)).ToList();
        await CommandPalette.ShowAsync(this, items);
    }

    private void ToggleHidden()
    {
        Services.Settings.ShowHidden = !Services.Settings.ShowHidden;
        Services.Settings.Save();
        if (_vm != null) foreach (var t in _vm.Tabs) _ = t.LoadAsync();
    }

    // ---------- keys ----------

    /// <summary>File and app keys. False when the key isn't one of them (or a text box has the focus, which keeps its own keys).</summary>
    private bool HandleCommandKey(KeyEventArgs e)
    {
        if (e.Source is TextBox) return false;
        if (HandlePlatformKey(e)) return true;
        var cmd = e.KeyModifiers.HasFlag(PlatformKeys.Command);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.C when cmd: Copy(cut: false); return true;
            case Key.X when cmd: Copy(cut: true); return true;
            case Key.V when cmd: _ = PasteAsync(); return true;
            case Key.Z when cmd && shift: _ = UndoAsync(redo: true); return true;
            case Key.Z when cmd: _ = UndoAsync(redo: false); return true;
            case Key.Y when cmd: _ = UndoAsync(redo: true); return true;
            case Key.F2: _ = RenameAsync(); return true;
            case Key.Delete: _ = DeleteAsync(permanently: shift); return true;
            case Key.Back when cmd && OperatingSystem.IsMacOS(): _ = DeleteAsync(permanently: alt); return true;
            case Key.N when cmd && shift: _ = NewFolderAsync(); return true;
            case Key.E when cmd && shift && SelectedRows is [var a] && ArchiveService.IsArchive(a.Path): _ = ExtractAsync(a, toOwnFolder: false); return true;
            case Key.P when cmd && shift: _ = OpenPaletteAsync(); return true;
            case Key.K when cmd: _ = OpenPaletteAsync(); return true;
            case Key.P when alt: ShowPreview(!Services.Settings.ShowPreview); return true;
            default: return false;
        }
    }
}

/// <summary>Puts text on the system clipboard.</summary>
public static class ClipboardText
{
    public static async Task SetAsync(TopLevel top, string text)
    {
        if (top.Clipboard is { } clipboard) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
    }
}
