using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>What the main pane shows: a folder, or the items with a set of tags.</summary>
public sealed record Location(string? Folder, long[] TagIds, TagMatch Match)
{
    public static Location ForFolder(string path) => new(path, [], TagMatch.All);
    public bool IsTagView => Folder == null;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly Stack<Location> _back = new();
    private readonly Stack<Location> _forward = new();
    private readonly DispatcherTimer _dbPoll;
    private readonly DispatcherTimer _fsDebounce;
    private FileSystemWatcher? _watcher;
    private Dictionary<long, int> _tagRank = new();
    private int _loadGeneration;

    public ObservableCollection<PlaceViewModel> Places { get; } = [];
    public ObservableCollection<PlaceViewModel> Volumes { get; } = [];
    public ObservableCollection<TagViewModel> Tags { get; } = [];
    public ObservableCollection<ItemViewModel> Items { get; } = [];

    [ObservableProperty] private Location _current;
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _matchAll = true;
    [ObservableProperty] private bool _placesExpanded = true;
    [ObservableProperty] private bool _tagsExpanded = true;

    public bool IsTagView => Current.IsTagView;
    public bool CanGoUp => Current.Folder != null && Path.GetDirectoryName(Current.Folder.TrimEnd(Path.DirectorySeparatorChar)) != null && Current.Folder != "/";
    /// <summary>Set by the view: the items currently selected in the list.</summary>
    public IReadOnlyList<ItemViewModel> Selection { get; set; } = [];

    public MainViewModel()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Places.Add(new PlaceViewModel("Home", home, "home"));
        Places.Add(new PlaceViewModel("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desktop"));
        Places.Add(new PlaceViewModel("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "documents"));
        Places.Add(new PlaceViewModel("Downloads", Path.Combine(home, "Downloads"), "downloads"));
        var start = Environment.GetEnvironmentVariable("ORBIT_START") is { Length: > 0 } s && Directory.Exists(s) ? s : home;
        _current = Location.ForFolder(start);
        _pathText = start;
        LoadVolumes();
        LoadTags();

        // Pick up changes made by tagx or another Orbit window, as the WPF app does.
        App.Tags.CheckExternalChange();
        _dbPoll = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => PollDatabase());
        _dbPoll.Start();
        _fsDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            _fsDebounce!.Stop();
            _ = LoadAsync();
        });
        Watch(start);
        _ = LoadAsync();
    }

    /// <summary>Reloads tags and the list when another process (tagx, another Orbit) changed the database.</summary>
    public void PollDatabase()
    {
        if (!App.Tags.CheckExternalChange()) return;
        LoadTags();
        _ = LoadAsync();
    }

    // ---------- sidebar ----------

    public void LoadVolumes()
    {
        Volumes.Clear();
        foreach (var v in App.Shell.GetVolumes()) Volumes.Add(new PlaceViewModel(v.Name, v.Path, v.Kind));
    }

    public void LoadTags()
    {
        var order = TagOrder.Load(App.Tags.DbPath);
        var fresh = App.Tags.GetTags()
            .OrderBy(t => { var i = order.IndexOf(t.Id); return i < 0 ? int.MaxValue : i; })
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _tagRank = fresh.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
        // Update in place so selection and scroll position survive.
        var byId = Tags.ToDictionary(t => t.Id);
        for (var i = Tags.Count - 1; i >= 0; i--)
            if (!_tagRank.ContainsKey(Tags[i].Id)) Tags.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            if (byId.TryGetValue(fresh[i].Id, out var vm))
            {
                vm.Update(fresh[i]);
                var cur = Tags.IndexOf(vm);
                if (cur != i) Tags.Move(cur, i);
            }
            else Tags.Insert(i, new TagViewModel(fresh[i]));
        }
        // A deleted tag drops out of the current tag view.
        if (Current is { IsTagView: true } loc && loc.TagIds.Any(id => !_tagRank.ContainsKey(id)))
        {
            var ids = loc.TagIds.Where(_tagRank.ContainsKey).ToArray();
            Current = ids.Length > 0 ? loc with { TagIds = ids } : Location.ForFolder(Places[0].Path);
        }
        SyncTagSelection();
    }

    /// <summary>A click on a sidebar tag. Plain click shows that tag; with Cmd (Ctrl on Windows) it adds or removes it.</summary>
    public void ClickTag(TagViewModel tag, bool combine)
    {
        long[] ids;
        if (combine && Current.IsTagView)
        {
            ids = Current.TagIds.Contains(tag.Id) ? Current.TagIds.Where(i => i != tag.Id).ToArray() : [.. Current.TagIds, tag.Id];
            if (ids.Length == 0) { GoBack(); return; }
        }
        else ids = [tag.Id];
        Navigate(new Location(null, ids, MatchAll ? TagMatch.All : TagMatch.Any));
    }

    partial void OnMatchAllChanged(bool value)
    {
        // Switching All/Any re-runs the current tag view in place; it isn't a new history step.
        if (Current.IsTagView) Current = Current with { Match = value ? TagMatch.All : TagMatch.Any };
    }

    private void SyncTagSelection()
    {
        foreach (var t in Tags) t.IsSelected = Current.IsTagView && Current.TagIds.Contains(t.Id);
    }

    public IEnumerable<Tag> OrderedTags(IEnumerable<long> ids) =>
        ids.Select(App.Tags.GetTag).OfType<Tag>().OrderBy(t => _tagRank.GetValueOrDefault(t.Id, int.MaxValue));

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
        OnPropertyChanged(nameof(CanGoUp));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
        if (value.IsTagView) MatchAll = value.Match == TagMatch.All;
        SyncTagSelection();
        Watch(value.Folder);
        PathText = Describe(value);
        _ = LoadAsync(clear: true);
    }

    private string Describe(Location loc) => loc.IsTagView
        ? "Tags: " + string.Join(loc.Match == TagMatch.All ? " + " : " | ", OrderedTags(loc.TagIds).Select(t => t.Name))
        : loc.Folder!;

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
    public void Refresh() { LoadVolumes(); LoadTags(); _ = LoadAsync(); }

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
        if (Directory.Exists(full)) { Error = null; NavigateFolder(full); }
        else if (File.Exists(full)) { Error = null; NavigateFolder(Path.GetDirectoryName(full)!); }
        else Error = $"Not found: {full}";
    }

    public void ResetPathText() { PathText = Describe(Current); Error = null; }

    // ---------- loading ----------

    public async Task LoadAsync(bool clear = false)
    {
        var loc = Current;
        var gen = ++_loadGeneration;
        if (clear) Items.Clear();
        List<FileEntry> entries;
        var missing = 0;
        try
        {
            if (loc.Folder is { } folder)
                entries = await Task.Run(() => FileIdentity.ListDirectory(folder));
            else
            {
                var hits = await Task.Run(() => App.Tags.Query(loc.TagIds, loc.Match));
                missing = hits.Count(h => h.Entry == null);
                entries = hits.Where(h => h.Entry != null).Select(h => h.Entry!).ToList();
            }
        }
        catch (Exception ex)
        {
            if (gen != _loadGeneration) return;
            Items.Clear();
            Error = ex is UnauthorizedAccessException
                ? $"Orbit isn't allowed to read {loc.Folder}. On macOS, allow it under System Settings → Privacy & Security → Files and Folders."
                : ex.Message;
            Status = "";
            return;
        }
        if (gen != _loadGeneration) return; // a newer load started meanwhile

        var showFolder = loc.IsTagView;
        var rows = entries
            .Where(e => !IsHidden(e))
            .OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => new ItemViewModel(e, OrderedTags(App.Tags.GetTagIds(e)).Select(TagLook.Chip).ToList(), showFolder))
            .ToList();

        // Replace the rows but keep the selection by path.
        var selected = Selection.Select(s => s.FullPath).ToHashSet(FileIdentity.PathComparer);
        Items.Clear();
        foreach (var r in rows) Items.Add(r);
        RestoreSelection?.Invoke(rows.Where(r => selected.Contains(r.FullPath)).ToList());

        var folders = rows.Count(r => r.IsDirectory);
        Status = $"{rows.Count} items ({folders} folders, {rows.Count - folders} files)" + (missing > 0 ? $" · {missing} tagged items not found" : "");
    }

    /// <summary>Set by the view, to reselect rows after a reload.</summary>
    public Action<IReadOnlyList<ItemViewModel>>? RestoreSelection { get; set; }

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

    /// <summary>Adds the tag to every item, or removes it if all of them already have it.</summary>
    public void ToggleTag(IReadOnlyList<ItemViewModel> items, long tagId)
    {
        var all = items.All(i => App.Tags.GetTagIds(i.Entry).Contains(tagId));
        Run(() =>
        {
            if (all) App.Tags.RemoveTag(items.Select(i => i.FullPath), tagId);
            else App.Tags.AddTag(items.Select(i => i.FullPath), tagId);
        });
        AfterTagWrite();
    }

    public void CreateTagAndApply(string name, string color, IReadOnlyList<ItemViewModel> items)
    {
        Run(() =>
        {
            var tag = App.Tags.CreateTag(name, color);
            if (items.Count > 0) App.Tags.AddTag(items.Select(i => i.FullPath), tag.Id);
        });
        AfterTagWrite();
    }

    private void AfterTagWrite()
    {
        App.Tags.CheckExternalChange(); // our own write: the poll shouldn't report it again
        LoadTags();
        _ = LoadAsync();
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

    public void MoveToTrash(IReadOnlyList<ItemViewModel> items)
    {
        var errors = items.Select(i => App.Shell.MoveToTrash(i.FullPath) is { } e ? $"{i.Name}: {e}" : null).OfType<string>().ToList();
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        _ = LoadAsync();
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
        _dbPoll.Stop();
        _watcher?.Dispose();
    }
}
