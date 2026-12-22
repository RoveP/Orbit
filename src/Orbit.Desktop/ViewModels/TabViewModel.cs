using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>A tab: one location with its own back/forward history, list of items, view, sort and grouping.</summary>
public sealed partial class TabViewModel : ObservableObject, IDisposable
{
    private readonly Stack<Location> _back = new();
    private readonly Stack<Location> _forward = new();
    private readonly DispatcherTimer _fsDebounce;
    private FileSystemWatcher? _watcher;
    private int _loadGeneration;
    private List<ItemViewModel> _all = [];
    private bool _restoringView;

    /// <summary>The items shown, sorted (and grouped). Replaced as a whole on each load.</summary>
    [ObservableProperty] private ObservableCollection<ItemViewModel> _items = [];
    [ObservableProperty] private Location _current;
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _title = "";
    /// <summary>The selected tab of its pane (set by the pane).</summary>
    [ObservableProperty] private bool _isSelected;

    // ---------- view: icons or details, sort, grouping (remembered per folder) ----------

    /// <summary>0 = details; otherwise the icon view with tiles this size.</summary>
    [ObservableProperty] private int _iconSize;
    [ObservableProperty] private SortColumn _sortColumn = SortColumn.Name;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private SortColumn? _thenBy;
    [ObservableProperty] private bool _thenDescending;
    [ObservableProperty] private GroupBy _groupBy;
    /// <summary>The attribute grouped by when <see cref="GroupBy"/> is Attribute.</summary>
    [ObservableProperty] private long? _groupAttribute;
    /// <summary>The attribute sorted by when <see cref="SortColumn"/> is Attribute.</summary>
    [ObservableProperty] private long? _sortAttribute;

    public bool IsIconView => IconSize > 0;
    public bool IsTagView => Current.IsTagView;
    public bool IsTrash => Current.IsTrash;
    /// <summary>Tag views and the Trash mix folders: they show where each item is (or came from).</summary>
    public bool ShowLocation => Current.Folder == null;
    public bool CanGoUp => Current.Folder is { } f && f != "/" && Path.GetDirectoryName(f.TrimEnd(Path.DirectorySeparatorChar)) != null;

    /// <summary>Set by the view: the items currently selected.</summary>
    public IReadOnlyList<ItemViewModel> Selection { get; set; } = [];
    /// <summary>Set by the view, to reselect items after a reload.</summary>
    public Action<IReadOnlyList<ItemViewModel>>? RestoreSelection { get; set; }

    public TabViewModel(Location location)
    {
        _current = location;
        _pathText = Describe(location);
        _title = TitleOf(location);
        _fsDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            _fsDebounce!.Stop();
            _ = LoadAsync();
        });
        RestoreView();
        TagCatalog.Changed += OnTagsChanged;
        Watch(location.IsTrash ? TrashItems.Folder : location.Folder);
        _ = LoadAsync(clear: true);
    }

    /// <summary>A copy of this tab: same place, same history.</summary>
    public TabViewModel Duplicate()
    {
        var t = new TabViewModel(Current);
        foreach (var l in _back.Reverse()) t._back.Push(l);
        foreach (var l in _forward.Reverse()) t._forward.Push(l);
        t.NotifyHistory();
        return t;
    }

    private void OnTagsChanged()
    {
        // A deleted value or attribute drops out of a tag view.
        if (Current is { IsTagView: true } loc && (loc.TagIds.Concat(loc.Exclude).Any(id => !TagCatalog.Exists(id)) || loc.AttributeIds.Any(a => !TagCatalog.AttributeExists(a))))
        {
            var next = loc.WithFilter(loc.TagIds.Where(TagCatalog.Exists).ToArray(), loc.AttributeIds.Where(TagCatalog.AttributeExists).ToArray(),
                loc.Exclude.Where(TagCatalog.Exists).ToArray());
            Current = next.IsEmptyTagView ? Location.Home : next;
            return;
        }
        if (GroupBy == GroupBy.Attribute && GroupAttribute is { } ga && !TagCatalog.AttributeExists(ga)) { GroupBy = GroupBy.None; GroupAttribute = null; }
        if (SortColumn == SortColumn.Attribute && SortAttribute is { } sa && !TagCatalog.AttributeExists(sa)) { SortColumn = SortColumn.Name; SortAttribute = null; }
        Title = TitleOf(Current);
        if (Current.IsTagView) PathText = Describe(Current);
        _ = LoadAsync();
    }

    public FolderView CurrentView => new(IconSize, SortColumn, SortDescending, ThenBy, ThenDescending, GroupBy, GroupAttribute, SortAttribute);

    private void RestoreView()
    {
        var v = App.Settings.ViewFor(Current);
        _restoringView = true;
        try
        {
            IconSize = v.IconSize;
            SortColumn = v.Sort; SortDescending = v.Descending;
            ThenBy = v.ThenBy; ThenDescending = v.ThenDescending;
            GroupBy = v.Group;
            GroupAttribute = v.GroupAttribute;
            SortAttribute = v.SortAttribute;
            // An attribute that was deleted since: back to no grouping / sort by name.
            if (GroupBy == GroupBy.Attribute && (GroupAttribute is not { } ga || App.Tags.GetAttribute(ga) == null)) { GroupBy = GroupBy.None; GroupAttribute = null; }
            if (SortColumn == SortColumn.Attribute && (SortAttribute is not { } sa || App.Tags.GetAttribute(sa) == null)) { SortColumn = SortColumn.Name; SortAttribute = null; SortDescending = false; }
            if (ThenBy == SortColumn.Attribute) ThenBy = null;
        }
        finally { _restoringView = false; }
    }

    private void RememberView()
    {
        if (_restoringView) return;
        App.Settings.Remember(Current, CurrentView);
    }

    partial void OnIconSizeChanged(int value) { OnPropertyChanged(nameof(IsIconView)); RememberView(); }

    /// <summary>Makes this tab's view the one for every folder, and forgets the per-folder ones.</summary>
    public void UseViewEverywhere() => App.Settings.UseEverywhere(CurrentView);

    /// <summary>Click on a column header: sort by it, or flip the direction if it already is the sort.</summary>
    public void SortBy(SortColumn col)
    {
        if (col == SortColumn.Attribute) { if (SortAttribute is { } a) SortByAttribute(a); return; }
        if (SortColumn == col) SortDescending = !SortDescending;
        else
        {
            SortColumn = col;
            SortDescending = col is SortColumn.Modified or SortColumn.Size;
            if (ThenBy == col) ThenBy = null;
        }
        RememberView();
        Resort();
    }

    /// <summary>Click on an attribute's column header: sort by its values, or flip the direction.</summary>
    public void SortByAttribute(long attributeId)
    {
        if (SortColumn == SortColumn.Attribute && SortAttribute == attributeId) SortDescending = !SortDescending;
        else { SortColumn = SortColumn.Attribute; SortAttribute = attributeId; SortDescending = false; }
        RememberView();
        Resort();
    }

    /// <summary>Second sort key (Shift+click a header). Null clears it; the same key again flips its direction.</summary>
    public void SetThenBy(SortColumn? col)
    {
        if (col == SortColumn || col == SortColumn.Attribute) col = null;
        if (col != null && col == ThenBy) ThenDescending = !ThenDescending;
        else { ThenBy = col; ThenDescending = col is SortColumn.Modified or SortColumn.Size; }
        RememberView();
        Resort();
    }

    public void SetGroupBy(GroupBy g, long? attribute = null)
    {
        if (g != GroupBy.Attribute) attribute = null;
        if (GroupBy == g && GroupAttribute == attribute) return;
        GroupAttribute = attribute;
        GroupBy = g;
        RememberView();
        Resort();
    }

    public void SetIconSize(int size) => IconSize = size;

    // ---------- navigation ----------

    public void NavigateFolder(string path) => Navigate(Location.ForFolder(path));

    public void Navigate(Location loc)
    {
        if (loc == Current) { _ = LoadAsync(); return; }
        _back.Push(Current);
        _forward.Clear();
        Current = loc;
    }

    partial void OnCurrentChanged(Location value)
    {
        Error = null;
        OnPropertyChanged(nameof(IsTagView));
        OnPropertyChanged(nameof(IsTrash));
        OnPropertyChanged(nameof(ShowLocation));
        OnPropertyChanged(nameof(CanGoUp));
        NotifyHistory();
        RestoreView();
        Watch(value.IsTrash ? TrashItems.Folder : value.Folder);
        PathText = Describe(value);
        Title = TitleOf(value);
        _ = LoadAsync(clear: true);
    }

    private void NotifyHistory()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
    }

    public static string Describe(Location loc) => loc.IsTrash ? App.Shell.TrashName : loc.IsTagView ? "Attributes: " + TagTitle(loc) : loc.Folder!;

    /// <summary>
    /// "Feature + Squad: Red + Black + Tags: Urgent − Done": attributes (any of their values) by name, then the values of each
    /// attribute together; joined by + (Match All) or | (Any). As the WPF app's tab titles.
    /// </summary>
    public static string TagTitle(Location t)
    {
        var join = t.Match == TagMatch.All ? " + " : " | ";
        var parts = TagCatalog.Attributes.Where(a => t.AttributeIds.Contains(a.Id)).Select(a => a.Name).ToList();
        foreach (var g in TagCatalog.OrderedTags(t.TagIds).GroupBy(x => x.AttributeId))
            parts.Add($"{g.First().AttributeName}: {string.Join(join, g.Select(x => x.Name))}");
        var title = parts.Count == 0 ? "Attributes" : string.Join(join, parts);
        if (t.Exclude.Length > 0) title += " − " + string.Join(", ", t.Exclude.Select(id => App.Tags.GetTag(id)?.FullName ?? "?"));
        return title;
    }

    public static string TitleOf(Location loc)
    {
        if (loc.IsTrash) return App.Shell.TrashName;
        if (loc.IsTagView) return TagTitle(loc);
        var f = loc.Folder!;
        if (f == "/") return OperatingSystem.IsMacOS() ? "Macintosh HD" : "/";
        return Path.GetFileName(f.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : f;
    }

    private bool CanGoBack() => _back.Count > 0;
    private bool CanGoForward() => _forward.Count > 0;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    public void GoBack()
    {
        if (_back.Count == 0) return;
        _forward.Push(Current);
        Current = _back.Pop();
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    public void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Push(Current);
        Current = _forward.Pop();
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    public void GoUp()
    {
        if (Current.Folder is not { } f) return;
        var parent = Path.GetDirectoryName(f.TrimEnd(Path.DirectorySeparatorChar));
        if (parent == null && f != "/") parent = "/";
        if (parent != null) NavigateFolder(parent);
    }

    [RelayCommand]
    public void Refresh() => _ = LoadAsync();

    /// <summary>Enter in the path bar. Accepts ~, relative paths (from the current folder) and file paths (opens the folder it's in).</summary>
    [RelayCommand]
    public void GoToPathText()
    {
        var text = PathText.Trim().Trim('"');
        if (text.Length == 0) { PathText = Describe(Current); return; }
        if (text == "~" || text.StartsWith("~/")) text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text[1..];
        string full;
        try { full = Path.GetFullPath(text, Current.Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)); }
        catch { Error = $"Not a valid path: {text}"; return; }
        if (Directory.Exists(full)) { Error = null; NavigateFolder(TagStore.Normalize(full)); }
        else if (File.Exists(full)) { Error = null; NavigateFolder(Path.GetDirectoryName(TagStore.Normalize(full))!); }
        else Error = $"Not found: {full}";
    }

    public void ResetPathText() { PathText = Describe(Current); Error = null; }

    // ---------- loading ----------

    public async Task LoadAsync(bool clear = false)
    {
        var loc = Current;
        var gen = ++_loadGeneration;
        if (clear) { _all = []; Items = []; }
        List<FileEntry> entries;
        List<TrashedItem>? trashed = null;
        var missing = 0;
        try
        {
            if (loc.Folder is { } folder)
                entries = await Task.Run(() => FileIdentity.ListDirectory(folder));
            else if (loc.IsTrash)
            {
                trashed = await Task.Run(TrashItems.List);
                entries = trashed.Select(t => t.Entry).ToList();
            }
            else
            {
                var hits = await Task.Run(() => App.Tags.QueryGroups(loc.Groups(), loc.Match, loc.Exclude));
                missing = hits.Count(h => h.Entry == null);
                entries = hits.Where(h => h.Entry != null).Select(h => h.Entry!).ToList();
            }
        }
        catch (Exception ex)
        {
            if (gen != _loadGeneration) return;
            _all = [];
            Items = [];
            Error = ex is UnauthorizedAccessException
                ? loc.IsTrash && OperatingSystem.IsMacOS()
                    ? "macOS doesn't let Orbit read the Trash. To see it here, add Orbit (or the Terminal you start it from) under System Settings → Privacy & Security → Full Disk Access."
                    : $"Orbit isn't allowed to read {loc.Folder}. On macOS, allow it under System Settings → Privacy & Security → Files and Folders."
                : ex.Message;
            Status = "";
            return;
        }
        if (gen != _loadGeneration) return; // a newer load started meanwhile

        var showFolder = loc.Folder == null;
        if (trashed != null)
            _all = trashed.Select(t => new ItemViewModel(t.Entry, Chips(t.Entry), showFolder) { Trashed = t }).ToList();
        else
            _all = entries
                .Where(e => !IsHidden(e))
                .Select(e => new ItemViewModel(e, Chips(e), showFolder))
                .ToList();
        Resort();

        var folders = _all.Count(r => r.IsDirectory);
        Status = $"{_all.Count} items ({folders} folders, {_all.Count - folders} files)" + (missing > 0 ? $" · {missing} tagged items not found" : "");
        if (trashed != null && trashed.Count(t => t.OriginalPath == null) is > 0 and var unknown)
            Status += $" · {unknown} can't be put back (moved to the {App.Shell.TrashName} by another app)";
    }

    /// <summary>Sorts and groups the loaded items again, keeping the selection.</summary>
    public void Resort()
    {
        var selected = Selection.Select(s => s.FullPath).ToHashSet(FileIdentity.PathComparer);
        var sorted = Sort(_all).ToList();
        Items = new ObservableCollection<ItemViewModel>(sorted);
        RestoreSelection?.Invoke(sorted.Where(r => selected.Contains(r.FullPath)).ToList());
    }

    private static List<TagChip> Chips(FileEntry e) => TagCatalog.OrderedTags(App.Tags.GetTagIds(e)).Select(TagLook.Chip).ToList();

    private IEnumerable<ItemViewModel> Sort(IEnumerable<ItemViewModel> items)
    {
        IOrderedEnumerable<ItemViewModel> o;
        if (GroupBy != GroupBy.None)
        {
            var keys = new Dictionary<ItemViewModel, (int Order, string Name)>();
            foreach (var i in items) { var k = Grouping.KeyOf(i, GroupBy, GroupAttribute); keys[i] = k; i.GroupName = k.Name; }
            o = keys.Keys.OrderBy(i => keys[i].Order).ThenBy(i => keys[i].Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.IsDirectory ? 0 : 1);
        }
        else
        {
            foreach (var i in items) i.GroupName = "";
            o = items.OrderBy(i => i.IsDirectory ? 0 : 1);
        }
        o = ThenByColumn(o, SortColumn, SortDescending, SortAttribute);
        if (ThenBy is { } then) o = ThenByColumn(o, then, ThenDescending, null);
        return o.ThenBy(i => i.Name, NaturalComparer.Instance);
    }

    private static IOrderedEnumerable<ItemViewModel> ThenByColumn(IOrderedEnumerable<ItemViewModel> o, SortColumn col, bool desc, long? attribute)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        if (col == SortColumn.Attribute)
        {
            // Empty cells go last either way.
            o = o.ThenBy(i => i.SortKeyOf(attribute).Length == 0);
            return desc ? o.ThenByDescending(i => i.SortKeyOf(attribute), cmp) : o.ThenBy(i => i.SortKeyOf(attribute), cmp);
        }
        return (col, desc) switch
        {
            (SortColumn.Modified, false) => o.ThenBy(i => i.Modified),
            (SortColumn.Modified, true) => o.ThenByDescending(i => i.Modified),
            (SortColumn.Size, false) => o.ThenBy(i => i.Size),
            (SortColumn.Size, true) => o.ThenByDescending(i => i.Size),
            (SortColumn.Type, false) => o.ThenBy(i => i.Kind, cmp),
            (SortColumn.Type, true) => o.ThenByDescending(i => i.Kind, cmp),
            (SortColumn.Tags, false) => o.ThenBy(i => i.Tags.Count == 0).ThenBy(i => i.TagsSort, cmp),
            (SortColumn.Tags, true) => o.ThenBy(i => i.Tags.Count == 0).ThenByDescending(i => i.TagsSort, cmp),
            (SortColumn.Location, false) => o.ThenBy(i => i.Location, cmp),
            (SortColumn.Location, true) => o.ThenByDescending(i => i.Location, cmp),
            (_, true) => o.ThenByDescending(i => i.Name, NaturalComparer.Instance),
            _ => o.ThenBy(i => i.Name, NaturalComparer.Instance),
        };
    }

    private static bool IsHidden(FileEntry e) =>
        e.Name.StartsWith('.') || (e.Attributes & FileAttributes.Hidden) != 0 ||
        (OperatingSystem.IsMacOS() && e.Name is "Icon\r");

    private void Watch(string? folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (folder == null) return;
        try
        {
            _watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler h = (_, _) => Dispatcher.UIThread.Post(() => { _fsDebounce.Stop(); _fsDebounce.Start(); });
            _watcher.Created += h; _watcher.Deleted += h; _watcher.Changed += h;
            _watcher.Renamed += (s, e) => h(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch { _watcher = null; }
    }

    // ---------- actions on items (the view asks for names and confirmations) ----------

    public void Open(ItemViewModel item)
    {
        if (item.IsDirectory) NavigateFolder(item.FullPath);
        else App.Shell.Open(item.FullPath);
    }

    /// <summary>Gives the value to every item, or takes it away if all of them already have it.</summary>
    public void ToggleTag(IReadOnlyList<ItemViewModel> items, long tagId)
    {
        var all = items.All(i => App.Tags.GetTagIds(i.Entry).Contains(tagId));
        Run(() =>
        {
            if (all) App.Tags.RemoveTag(items.Select(i => i.FullPath), tagId);
            else App.Tags.AddTag(items.Select(i => i.FullPath), tagId);
        });
        TagCatalog.AfterOwnWrite();
    }

    /// <summary>Gives a (just created) value to the items.</summary>
    public void AddTag(IReadOnlyList<ItemViewModel> items, long tagId)
    {
        if (items.Count > 0) Run(() => App.Tags.AddTag(items.Select(i => i.FullPath), tagId));
        TagCatalog.AfterOwnWrite();
    }

    /// <summary>Takes every value off the items.</summary>
    public void RemoveAllTags(IReadOnlyList<ItemViewModel> items)
    {
        var ids = items.SelectMany(i => App.Tags.GetTagIds(i.Entry)).Distinct().ToList();
        Run(() => { foreach (var id in ids) App.Tags.RemoveTag(items.Select(i => i.FullPath), id); });
        TagCatalog.AfterOwnWrite();
    }

    public void Rename(ItemViewModel item, string newName)
    {
        if (newName == item.Name || newName.Length == 0) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName is "." or "..") { Error = $"\"{newName}\" isn't a valid name."; return; }
        var target = Path.Combine(Path.GetDirectoryName(item.FullPath)!, newName);
        // Case-only renames are allowed (the file system is case-insensitive, so Exists says yes).
        if ((File.Exists(target) || Directory.Exists(target)) && !target.Equals(item.FullPath, FileIdentity.PathComparison))
        { Error = $"\"{newName}\" already exists here."; return; }
        Run(() =>
        {
            if (item.IsDirectory) Directory.Move(item.FullPath, target);
            else File.Move(item.FullPath, target);
        });
        _ = LoadAsync();
    }

    /// <summary>
    /// Moves items to the Trash. Their values stay (stored per file id): tag views leave out what's in the Trash, and an item
    /// put back has them again. Orbit notes where each came from, so the Trash view can put it back.
    /// </summary>
    public void MoveToTrash(IReadOnlyList<ItemViewModel> items)
    {
        var errors = new List<string>();
        foreach (var i in items)
        {
            if (App.Shell.MoveToTrash(i.FullPath, out var to) is { } e) errors.Add($"{i.Name}: {e}");
            else if (to != null) TrashItems.Remember(i.FullPath, to);
        }
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        if (IsTagView) TagCatalog.AfterOwnWrite(); // counts in the sidebar change; tag views drop trashed items
        _ = LoadAsync();
    }

    // ---------- Trash ----------

    /// <summary>Puts items back where they came from (keeping their values). Returns the restored paths.</summary>
    public List<string> RestoreFromTrash(IReadOnlyList<ItemViewModel> items)
    {
        var done = new List<string>();
        var errors = new List<string>();
        foreach (var i in items)
        {
            if (i.Trashed is not { } t) continue;
            try { done.Add(TrashItems.Restore(t)); }
            catch (Exception ex) { errors.Add($"{i.Name}: {ex.Message}"); }
        }
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        if (done.Count > 0) TagCatalog.AfterOwnWrite();
        _ = LoadAsync();
        return done;
    }

    /// <summary>Deletes items in the Trash for good (the view asks first).</summary>
    public void DeleteForever(IReadOnlyList<ItemViewModel> items)
    {
        var errors = new List<string>();
        foreach (var i in items)
        {
            if (i.Trashed is not { } t) continue;
            try { TrashItems.DeleteForever(t); }
            catch (Exception ex) { errors.Add($"{i.Name}: {ex.Message}"); }
        }
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        _ = LoadAsync();
    }

    // ---------- Duplicate ----------

    /// <summary>
    /// Finder's Duplicate: "name copy.ext" next to each item ("name copy 2.ext" if taken). The copies get the same values,
    /// including tagged items inside copied folders (see <see cref="TagCarry"/>). Returns the new paths.
    /// </summary>
    public async Task<List<string>> DuplicateAsync(IReadOnlyList<ItemViewModel> items)
    {
        var sources = items.Where(i => i.Trashed == null).Select(i => i.FullPath).ToList();
        var snapshot = TagCarry.Capture(sources);
        var pairs = new List<(string Source, string Copy)>();
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var src in sources)
            {
                try
                {
                    var copy = CopyName(src);
                    if (Directory.Exists(src)) CopyDirectory(src, copy);
                    else File.Copy(src, copy);
                    pairs.Add((src, copy));
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(src)}: {ex.Message}"); }
            }
        });
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        if (TagCarry.Apply(snapshot, pairs)) TagCatalog.AfterOwnWrite();
        await LoadAsync();
        return pairs.Select(p => p.Copy).ToList();
    }

    /// <summary>"report copy.pdf", "report copy 2.pdf", …; folders "Photos copy".</summary>
    public static string CopyName(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var isDir = Directory.Exists(path);
        var name = Path.GetFileName(path);
        var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        var ext = isDir ? "" : Path.GetExtension(name);
        if (stem.Length == 0) { stem = name; ext = ""; } // ".gitignore"
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(folder, i == 1 ? $"{stem} copy{ext}" : $"{stem} copy {i}{ext}");
            if (!Path.Exists(p)) return p;
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var e in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, e.Name);
            if (e.LinkTarget is { } link) { if (e is DirectoryInfo) Directory.CreateSymbolicLink(target, link); else File.CreateSymbolicLink(target, link); }
            else if (e is DirectoryInfo d) CopyDirectory(d.FullName, target);
            else File.Copy(e.FullName, target);
        }
    }

    public string? NewFolder(string name) => CreateItem(name, dir: true);
    public string? NewFile(string name) => CreateItem(name, dir: false);

    private string? CreateItem(string name, bool dir)
    {
        if (Current.Folder is not { } folder) return null;
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") { Error = $"\"{name}\" isn't a valid name."; return null; }
        var path = Path.Combine(folder, name);
        if (File.Exists(path) || Directory.Exists(path)) { Error = $"\"{name}\" already exists here."; return null; }
        if (!Run(() => { if (dir) Directory.CreateDirectory(path); else File.Create(path).Dispose(); })) return null;
        _ = LoadAsync();
        return path;
    }

    /// <summary>A name that doesn't exist yet in the current folder: "untitled folder", "untitled folder 2", …</summary>
    public string FreeName(string stem, string ext = "")
    {
        if (Current.Folder is not { } folder) return stem + ext;
        for (var i = 1; ; i++)
        {
            var name = i == 1 ? stem + ext : $"{stem} {i}{ext}";
            var p = Path.Combine(folder, name);
            if (!File.Exists(p) && !Directory.Exists(p)) return name;
        }
    }

    private bool Run(Action a)
    {
        try { a(); Error = null; return true; }
        catch (Exception ex) { Error = ex.Message; return false; }
    }

    public void Dispose()
    {
        TagCatalog.Changed -= OnTagsChanged;
        _fsDebounce.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _loadGeneration++;
    }
}
