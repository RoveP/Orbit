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
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _loadCts;
    private List<ItemViewModel> _all = [];
    private bool _restoringView;

    /// <summary>The items shown, sorted (and grouped). Replaced as a whole on each load.</summary>
    [ObservableProperty] private ObservableCollection<ItemViewModel> _items = [];
    [ObservableProperty] private Location _current;
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _title = "";
    /// <summary>What's typed in the search box: searches below a folder (or, on the Home page, the whole computer); filters any other view.</summary>
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isLoading;
    /// <summary>What's being done with files right now ("Extracting photos.zip…"), or null.</summary>
    [ObservableProperty] private string? _busy;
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
    /// <summary>The attributes grouped by when <see cref="GroupBy"/> is Attribute: groups inside groups, outermost first.</summary>
    [ObservableProperty] private IReadOnlyList<long> _groupAttributes = [];
    /// <summary>The attribute sorted by when <see cref="SortColumn"/> is Attribute.</summary>
    [ObservableProperty] private long? _sortAttribute;

    public bool IsIconView => IconSize > 0;
    public bool IsTagView => Current.IsTagView;
    public bool IsTrash => Current.IsTrash;
    public bool IsArchive => Current.IsArchive;
    /// <summary>The list holds search results from below a folder, or from the whole computer.</summary>
    public bool IsSearching => Current.IsSearch || (Current.Kind is LocationKind.Folder or LocationKind.Start or LocationKind.Welcome && SearchText.Trim().Length > 0);
    /// <summary>The Home page is showing (not results of a search typed on it).</summary>
    public bool IsStartPage => Current.IsStart && SearchText.Trim().Length == 0;
    /// <summary>The Welcome page is showing.</summary>
    public bool IsWelcomePage => Current.IsWelcome && SearchText.Trim().Length == 0;
    /// <summary>A page rather than a list of items.</summary>
    public bool IsPage => IsStartPage || IsWelcomePage;
    /// <summary>The Orbit shown, or null; and its color, for the tab's icon.</summary>
    public OrbitDef? ShownOrbit => Orbits.Get(Current.OrbitId);
    public Avalonia.Media.IBrush? OrbitBrush => ShownOrbit is { } o ? Orbits.BrushOf(o) : null;
    /// <summary>The attributes an Orbit is about: the ones it shows any value of, then those of its single values.</summary>
    public IReadOnlyList<long> OrbitAttributes => Current.OrbitId == null ? []
        : Current.AttributeIds.Concat(Current.TagIds.Select(id => App.Tags.GetTag(id)?.AttributeId ?? 0)).Where(a => a != 0 && App.Tags.GetAttribute(a) != null).Distinct().ToList();
    /// <summary>Every item once, however many groups <see cref="Items"/> shows it in.</summary>
    public IReadOnlyList<ItemViewModel> AllItems => _all;
    /// <summary>Tag views, search results and the Trash mix folders: they show where each item is (or came from).</summary>
    public bool ShowLocation => Current.IsTagView || Current.IsTrash || IsSearching;
    /// <summary>Files can be created, renamed, moved and tagged here (not on the Home page, in an archive or in the Trash).</summary>
    public bool AllowsFileActions => !Current.IsArchive && !Current.IsTrash && !IsPage;
    private static string ThisComputer => OperatingSystem.IsWindows() ? "this PC" : "this Mac";
    public string SearchPlaceholder => Current.Kind switch
    {
        LocationKind.Folder => $"Search {TitleOf(Current)}  ·  tag:Work ext:pdf",
        LocationKind.Start or LocationKind.Welcome => $"Search {ThisComputer}  ·  tag:Work ext:pdf",
        LocationKind.Archive => $"Filter {Path.GetFileName(Current.Archive)}  ·  ext:pdf",
        LocationKind.Trash => $"Filter the {App.Shell.TrashName}  ·  ext:pdf  tag:…",
        LocationKind.Tags when Current.OrbitId != null => $"Filter {TitleOf(Current)}  ·  team:red  ext:pdf  dm:thisweek",
        LocationKind.Tags => "Filter  ·  ext:pdf  dm:thisweek  tag:…",
        _ => "Filter",
    };

    // ---------- the address bar and the tab's icon ----------

    /// <summary>One step of the address bar: its name and where it goes.</summary>
    public sealed record Crumb(string Name, Location Target);
    /// <summary>An icon in a tab: an attribute's (no color of its own) or a value's.</summary>
    public sealed record TabIcon(string Icon, Avalonia.Media.IBrush Brush);

    public IReadOnlyList<Crumb> Crumbs => CrumbsOf(Current);
    /// <summary>The address bar's icon, and the tab's when it has no other.</summary>
    public string LocationGlyph => Current.Kind switch
    {
        LocationKind.Folder => "FolderIcon", LocationKind.Search => "SearchIcon", LocationKind.Trash => "TrashIcon",
        LocationKind.Archive => "ArchiveIcon", LocationKind.Start => "HomeIcon", _ => "TagIcon",
    };
    /// <summary>In an attribute view: an icon per attribute, then one per value in its color; an Orbit has its own.</summary>
    public IReadOnlyList<TabIcon> TabIcons => ShownOrbit is { } o ? [new(Orbits.Icon, Orbits.BrushOf(o))]
        : !Current.IsTagView ? []
        : [.. Current.AttributeIds.Select(id => App.Tags.GetAttribute(id)).OfType<TagAttribute>().Select(a => new TabIcon(a.Icon, NeutralIcon)),
           .. TagCatalog.OrderedTags(Current.TagIds).Select(t => new TabIcon(t.Icon, TagLook.Brush(t.Color)))];
    private static readonly Avalonia.Media.IBrush NeutralIcon = TagLook.Brush("#9A9A9A");
    /// <summary>A folder's own icon, for its tab.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowTabGlyph))] private Avalonia.Media.Imaging.Bitmap? _tabImage;
    public bool TabIsPlainFolder => Current.Folder is { } f && FileIdentity.GetEntry(f) is { } e && Thumbnails.IsPlainFolder(e);
    public bool ShowTabGlyph => TabImage == null && !TabIsPlainFolder && TabIcons.Count == 0;

    private static List<Crumb> CrumbsOf(Location loc)
    {
        switch (loc.Kind)
        {
            case LocationKind.Tags when loc.OrbitId != null: return [new("Orbits", loc), new(TitleOf(loc), loc)];
            case LocationKind.Tags: return [new("Attributes", loc), new(TagTitle(loc), loc)];
            case LocationKind.Start: return [new("Home", loc)];
            case LocationKind.Welcome: return [new("Welcome to Orbit", loc)];
            case LocationKind.Trash: return [new(App.Shell.TrashName, loc)];
            case LocationKind.Search: return [new("Home", Location.Start), new("Search results", loc)];
        }
        var list = new List<Crumb>();
        var folder = loc.IsArchive ? Path.GetDirectoryName(loc.Archive) ?? "" : loc.Folder!;
        var root = Path.GetPathRoot(folder) is { Length: > 0 } r ? r : "/";
        list.Add(new(TitleOf(Location.ForFolder(root)).TrimEnd('\\'), Location.ForFolder(root)));
        var acc = root;
        foreach (var part in folder[Math.Min(root.Length, folder.Length)..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            acc = Path.Combine(acc, part);
            list.Add(new(part, Location.ForFolder(acc)));
        }
        if (!loc.IsArchive) return list;
        list.Add(new(Path.GetFileName(loc.Archive), Location.ForArchive(loc.Archive)));
        var inner = "";
        foreach (var part in loc.Inner.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            inner = inner.Length == 0 ? part : inner + "/" + part;
            list.Add(new(part, Location.ForArchive(loc.Archive, inner)));
        }
        return list;
    }

    private async void ShowLocationLook()
    {
        foreach (var n in new[] { nameof(Crumbs), nameof(LocationGlyph), nameof(TabIcons), nameof(TabIsPlainFolder), nameof(ShowTabGlyph) }) OnPropertyChanged(n);
        var loc = Current;
        TabImage = null;
        if (loc.Folder is not { } f || TabIsPlainFolder || FileIdentity.GetEntry(f) is not { } e) return;
        var image = await Thumbnails.IconAsync(e, 32);
        if (Current == loc) TabImage = image;
    }
    /// <summary>A folder at the top, and every view that isn't a folder, goes up to the Home page.</summary>
    public bool CanGoUp => Current.IsTagView || Current.IsSearch || Current.IsArchive || Current.Folder is { } f && f != "/" && Path.GetDirectoryName(f.TrimEnd(Path.DirectorySeparatorChar)) != null;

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
            if (!IsSearching) _ = LoadAsync(); // a search is run again with Refresh, not on every change in the folder
        });
        _fsDebounce.Stop();
        _searchDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
        {
            _searchDebounce!.Stop();
            _ = LoadAsync(clear: true);
        });
        _searchDebounce.Stop();
        RestoreView();
        ShowLocationLook();
        FileClipboard.CutChanged += OnCutChanged;
        TagCatalog.Changed += OnTagsChanged;
        Orbits.Changed += OnOrbitsChanged;
        Rules.Changed += OnRulesChanged;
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

    private bool _keepView;

    /// <summary>A tab showing an Orbit follows it: new name, new contents. A deleted Orbit leaves its view behind, unnamed.</summary>
    private void OnOrbitsChanged()
    {
        if (Current.OrbitId == null || FollowOrbit()) return;
        Title = TitleOf(Current);
        PathText = Describe(Current);
        ShowLocationLook();
        foreach (var n in new[] { nameof(ShownOrbit), nameof(OrbitBrush), nameof(SearchPlaceholder) }) OnPropertyChanged(n);
    }

    /// <summary>Shows what the tab's Orbit is now, in place. False when nothing about it changed.</summary>
    private bool FollowOrbit()
    {
        var now = Fresh(Current);
        if (now == Current) return false;
        _keepView = true;
        Current = now;
        _keepView = false;
        RememberView();
        return true;
    }

    /// <summary>An Orbit as it is now (it may have been edited or deleted since the tab was there); other places as they are.</summary>
    private static Location Fresh(Location loc)
    {
        if (loc.OrbitId == null) return loc;
        if (Orbits.Resolve(loc.OrbitId) is { } now) return now;
        var left = loc.AsOrbit(null);
        return left.IsEmptyTagView ? Location.Start : left;
    }

    private void OnCutChanged()
    {
        foreach (var i in _all.Concat(Items)) i.RefreshOpacity();
    }

    private void OnRulesChanged()
    {
        foreach (var i in _all.Concat(Items).Where(i => i.IsDirectory)) i.RefreshRules();
    }

    private void OnTagsChanged()
    {
        if (GroupBy == GroupBy.Attribute && !GroupAttributes.All(TagCatalog.AttributeExists))
        {
            GroupAttributes = GroupAttributes.Where(TagCatalog.AttributeExists).ToList();
            if (GroupAttributes.Count == 0) GroupBy = GroupBy.None;
        }
        if (FollowOrbit()) return;
        // A deleted value or attribute drops out of a tag view.
        if (Current is { IsTagView: true, OrbitId: null } loc && (loc.TagIds.Concat(loc.Exclude).Any(id => !TagCatalog.Exists(id)) || loc.AttributeIds.Any(a => !TagCatalog.AttributeExists(a))))
        {
            var next = loc.WithFilter(loc.TagIds.Where(TagCatalog.Exists).ToArray(), loc.AttributeIds.Where(TagCatalog.AttributeExists).ToArray(),
                loc.Exclude.Where(TagCatalog.Exists).ToArray());
            Current = next.IsEmptyTagView ? Location.Start : next;
            return;
        }
        if (SortColumn == SortColumn.Attribute && SortAttribute is { } sa && !TagCatalog.AttributeExists(sa)) { SortColumn = SortColumn.Name; SortAttribute = null; }
        Title = TitleOf(Current);
        if (Current.IsTagView) { PathText = Describe(Current); ShowLocationLook(); }
        _ = LoadAsync();
    }

    public FolderView CurrentView => new(IconSize, SortColumn, SortDescending, ThenBy, ThenDescending, GroupBy, GroupAttributes.Count > 0 ? GroupAttributes[0] : null, SortAttribute, GroupAttributes.ToArray());

    private void RestoreView()
    {
        var v = App.Settings.ViewFor(Current);
        // An Orbit seen for the first time is grouped by the attribute it's about (Red team: by Team).
        if (Current.OrbitId != null && !App.Settings.FolderViews.ContainsKey(Current.ViewKey) && OrbitAttributes is [var first, ..])
            v = v with { Group = GroupBy.Attribute, GroupAttributes = [first] };
        _restoringView = true;
        try
        {
            IconSize = v.IconSize;
            SortColumn = v.Sort; SortDescending = v.Descending;
            ThenBy = v.ThenBy; ThenDescending = v.ThenDescending;
            // Attributes deleted since drop out; without any left there's no grouping.
            var groups = v.Group != GroupBy.Attribute ? [] : (v.GroupAttributes ?? (v.GroupAttribute is { } g ? [g] : [])).Where(a => App.Tags.GetAttribute(a) != null).Distinct().ToList();
            GroupAttributes = groups;
            GroupBy = v.Group == GroupBy.Attribute && groups.Count == 0 ? GroupBy.None : v.Group;
            SortAttribute = v.SortAttribute;
            // An attribute that was deleted since: back to sort by name.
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
        if (g == GroupBy.Attribute && attribute == null) g = GroupBy.None;
        long[] attributes = g == GroupBy.Attribute ? [attribute!.Value] : [];
        if (GroupBy == g && GroupAttributes.SequenceEqual(attributes)) return;
        GroupAttributes = attributes;
        GroupBy = g;
        RememberView();
        Resort();
    }

    /// <summary>
    /// Groups by an attribute inside the levels there are ("Team, then Feature within each team"), or stops grouping by it.
    /// </summary>
    public void ToggleGroupLevel(long attribute)
    {
        if (GroupBy != GroupBy.Attribute || GroupAttributes.Count == 0) { SetGroupBy(GroupBy.Attribute, attribute); return; }
        var on = GroupAttributes.Contains(attribute);
        if (on && GroupAttributes.Count == 1) { SetGroupBy(GroupBy.None); return; }
        GroupAttributes = on ? GroupAttributes.Where(a => a != attribute).ToList() : [.. GroupAttributes, attribute];
        RememberView();
        Resort();
    }

    public void SetIconSize(int size) => IconSize = size;

    // ---------- navigation ----------

    public void NavigateFolder(string path) => Navigate(Location.ForFolder(path));

    public void Navigate(Location loc)
    {
        if (loc == Current)
        {
            if (SearchText.Length > 0) SearchText = "";
            else _ = LoadAsync();
            return;
        }
        _back.Push(Current);
        _forward.Clear();
        Current = loc;
    }

    partial void OnSearchTextChanged(string value)
    {
        NotifyMode();
        if (_navigating) return;
        _searchDebounce.Stop();
        // An emptied box shows the folder again at once; typing waits for a short pause.
        if (value.Trim().Length == 0) _ = LoadAsync(clear: true);
        else _searchDebounce.Start();
    }

    /// <summary>Enter in the search box: search now rather than after the pause.</summary>
    public async Task SearchNow()
    {
        if (!_searchDebounce.IsEnabled) return;
        _searchDebounce.Stop();
        await LoadAsync(clear: true);
    }

    private void NotifyMode()
    {
        foreach (var n in new[] { nameof(IsTagView), nameof(IsTrash), nameof(IsArchive), nameof(IsSearching), nameof(IsStartPage), nameof(IsWelcomePage), nameof(IsPage), nameof(AllowsFileActions), nameof(ShowLocation), nameof(ShownOrbit), nameof(OrbitBrush) })
            OnPropertyChanged(n);
    }

    private bool _navigating;

    partial void OnCurrentChanged(Location value)
    {
        Error = null;
        _searchDebounce.Stop();
        _sizesCts?.Cancel();
        _navigating = true;
        SearchText = "";
        _navigating = false;
        NotifyMode();
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(CanGoUp));
        NotifyHistory();
        if (!_keepView) RestoreView();
        Watch(value.IsTrash ? TrashItems.Folder : value.Folder);
        PathText = Describe(value);
        Title = TitleOf(value);
        ShowLocationLook();
        _ = LoadAsync(clear: true);
    }

    private void NotifyHistory()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
    }

    public static string Describe(Location loc) => loc.Kind switch
    {
        LocationKind.Trash => App.Shell.TrashName,
        LocationKind.Tags when loc.OrbitId != null => "Orbits › " + TitleOf(loc),
        LocationKind.Tags => "Attributes: " + TagTitle(loc),
        LocationKind.Welcome => "Welcome to Orbit",
        LocationKind.Start => "Home",
        LocationKind.Search => loc.Query,
        LocationKind.Archive => loc.Inner.Length == 0 ? loc.Archive : Path.Combine(loc.Archive, loc.Inner.Replace('/', Path.DirectorySeparatorChar)),
        _ => loc.Folder!,
    };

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
        if (loc.IsTagView) return Orbits.Get(loc.OrbitId)?.Name ?? TagTitle(loc);
        if (loc.IsStart) return "Home";
        if (loc.IsWelcome) return "Welcome";
        if (loc.IsSearch) return "Search: " + loc.Query;
        if (loc.IsArchive) return Path.GetFileName(loc.Inner.Length == 0 ? loc.Archive : loc.Inner);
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
        Current = Fresh(_back.Pop());
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    public void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Push(Current);
        Current = Fresh(_forward.Pop());
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    public void GoUp()
    {
        if (Current.IsArchive)
        {
            if (Current.Inner.Length > 0) Navigate(Location.ForArchive(Current.Archive, Archives.ParentOf(Current.Inner)));
            else NavigateFolder(Path.GetDirectoryName(Current.Archive)!);
            return;
        }
        if (Current.IsTagView || Current.IsSearch) { Navigate(Location.Start); return; }
        if (Current.Folder is not { } f) return;
        var parent = Path.GetDirectoryName(f.TrimEnd(Path.DirectorySeparatorChar));
        if (parent == null && f != "/") parent = "/";
        if (parent != null) NavigateFolder(parent);
    }

    [RelayCommand]
    public void Refresh() => _ = LoadAsync();

    /// <summary>
    /// Enter in the path bar. Accepts ~, relative paths (from the current folder), archives (and folders inside them) and file
    /// paths (opens the folder it's in). Anything that isn't a path searches the whole computer.
    /// </summary>
    [RelayCommand]
    public void GoToPathText()
    {
        var typed = PathText.Trim();
        if (typed.Length == 0 || typed == Describe(Current)) { ResetPathText(); if (typed.Length > 0) Navigate(Current); return; }
        Error = null;
        var text = typed.Length > 1 && typed[0] == '"' && typed.IndexOf('"', 1) == typed.Length - 1 ? typed[1..^1] : typed;
        if (text == "~" || text.StartsWith("~/")) text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text[1..];
        if (text.Equals("home", StringComparison.OrdinalIgnoreCase)) { Navigate(Location.Start); return; }
        if (text.Equals("welcome", StringComparison.OrdinalIgnoreCase)) { Navigate(Location.Welcome); return; }
        if (text.Equals(App.Shell.TrashName, StringComparison.OrdinalIgnoreCase)) { Navigate(Location.Trash); return; }
        // A path has a separator in it (or is ~, . or ..); a bare word is a search, also when a folder here has that name.
        if (text.Contains('/') || text.Contains(Path.DirectorySeparatorChar) || text is "." or ".." || OperatingSystem.IsWindows() && text.Contains(':') && Path.IsPathRooted(text)) try
        {
            var full = Path.GetFullPath(text, Current.Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (Directory.Exists(full)) { NavigateFolder(TagStore.Normalize(full)); return; }
            if (Archives.LocationOf(full) is { } inside) { Navigate(inside); return; }
            if (File.Exists(full)) { NavigateFolder(Path.GetDirectoryName(TagStore.Normalize(full))!); return; }
        }
        catch (ArgumentException) { /* not a path */ }
        if (text.StartsWith('/') || text.StartsWith("./") || text.StartsWith("../") || OperatingSystem.IsWindows() && Path.IsPathFullyQualified(text))
        { Error = $"Not found: {text}"; return; }
        Navigate(Location.ForSearch(typed));
    }

    public void ResetPathText() { PathText = Describe(Current); Error = null; }

    // ---------- loading ----------

    /// <summary>The most a search lists.</summary>
    private const int MaxResults = 2000;

    public async Task LoadAsync(bool clear = false)
    {
        var loc = Current;
        var search = SearchText.Trim();
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        if (clear) { _all = []; Items = []; Status = IsSearching ? "Searching…" : ""; }
        IsLoading = true;
        List<ItemViewModel> items;
        string? note;
        try { (items, note) = await Task.Run(() => Fetch(loc, search, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; } // a newer load started, or the tab closed
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            IsLoading = false;
            _all = [];
            Items = [];
            Error = ex is UnauthorizedAccessException
                ? loc.IsTrash && OperatingSystem.IsMacOS()
                    ? "macOS doesn't let Orbit read the Trash. To see it here, add Orbit (or the Terminal you start it from) under System Settings → Privacy & Security → Full Disk Access."
                    : $"Orbit isn't allowed to read {Describe(loc)}. On macOS, allow it under System Settings → Privacy & Security → Files and Folders."
                : ex.Message;
            Status = "";
            return;
        }
        if (cts.IsCancellationRequested) return;
        IsLoading = false;
        _all = items;
        Resort();
        WatchItemFolders(loc.IsTagView ? items : []);
        if (IsPage) { Status = ""; return; }
        Status = $"{_all.Count:N0} item{(_all.Count == 1 ? "" : "s")}" + (note != null ? $"  ·  {note}" : "");
    }

    /// <summary>Reads a location's items (off the UI thread), with a note for the status bar.</summary>
    private static async Task<(List<ItemViewModel> Items, string? Note)> Fetch(Location loc, string search, CancellationToken ct)
    {
        static ItemViewModel Item(FileEntry e, bool showFolder) => new(e, Chips(e), showFolder) { FolderSize = e.IsDirectory ? FolderSizes.Cached(e.FullPath) : null };

        if ((loc.IsStart || loc.IsWelcome) && search.Length == 0) return ([], null);
        if (loc.IsSearch || search.Length > 0 && loc.Kind is LocationKind.Folder or LocationKind.Start or LocationKind.Welcome)
        {
            var found = await FileSearch.SearchAsync(SearchQuery.Parse(loc.IsSearch ? loc.Query : search, App.Tags), loc.Folder, App.Tags, MaxResults, ct);
            var list = found.Items.Select(e => Item(e, true)).ToList();
            return loc.IsSearch && search.Length > 0 ? await Filter(list, search, found.Note, ct) : (list, found.Note);
        }

        List<ItemViewModel> items;
        string? note = null;
        switch (loc.Kind)
        {
            case LocationKind.Folder:
                items = FileIdentity.ListDirectory(loc.Folder!).Where(e => !IsHidden(e)).Select(e => Item(e, false)).ToList();
                break;
            case LocationKind.Archive:
                items = Archives.Children(loc.Archive, loc.Inner).Select(e => new ItemViewModel(e.ToFileEntry(loc.Archive), [], false) { IsInArchive = true }).ToList();
                break;
            case LocationKind.Trash:
                var trashed = TrashItems.List();
                items = trashed.Select(t => new ItemViewModel(t.Entry, Chips(t.Entry), true) { Trashed = t }).ToList();
                if (trashed.Count(t => t.OriginalPath == null) is > 0 and var unknown)
                    note = $"{unknown} can't be put back (moved to the {App.Shell.TrashName} by another app)";
                break;
            default:
                var groups = loc.Groups();
                // An attribute without values, or an Orbit whose values were all deleted, has no items (an empty filter would list everything).
                if (groups.Count == 0 && loc.OrbitId != null || groups.Any(g => g.Count == 0) && (loc.Match == TagMatch.All || groups.All(g => g.Count == 0))) { items = []; break; }
                var hits = App.Tags.QueryGroups(groups, loc.Match, loc.Exclude);
                items = hits.Where(h => h.Entry != null && !IsHidden(h.Entry)).Select(h => Item(h.Entry!, true)).ToList();
                if (hits.Count(h => h.Entry == null) is > 0 and var missing) note = $"{missing} tagged items not found";
                break;
        }
        ct.ThrowIfCancellationRequested();
        return search.Length > 0 ? await Filter(items, search, note, ct) : (items, note);
    }

    /// <summary>The search box in a view that isn't searched but filtered: same language, applied to the items at hand.</summary>
    private static async Task<(List<ItemViewModel>, string?)> Filter(List<ItemViewModel> items, string search, string? note, CancellationToken ct)
    {
        var q = SearchQuery.Parse(search, App.Tags);
        if (q.UnknownTags.Count > 0) return ([], "no value called " + string.Join(", ", q.UnknownTags.Select(t => $"\"{t}\"")));
        if (q.HasContent && items.Any(i => i.IsInArchive)) return ([], "content: can't look inside archives");
        var indexed = await FileSearch.IndexedContentAsync(q, ct);
        return (items.Where(i => !ct.IsCancellationRequested && q.Matches(i.Entry, i.Tags.Select(t => t.Id).ToList()) && q.MatchesContent(i.Entry, indexed)).ToList(), note);
    }

    /// <summary>Sorts and groups the loaded items again, keeping the selection.</summary>
    public void Resort()
    {
        var selected = Selection.ToList();
        Items = new ObservableCollection<ItemViewModel>(Sort(_all));
        RestoreSelection?.Invoke(selected);
    }

    private static List<TagChip> Chips(FileEntry e) => TagCatalog.OrderedTags(App.Tags.GetTagIds(e)).Select(TagLook.Chip).ToList();

    private IEnumerable<ItemViewModel> Sort(IEnumerable<ItemViewModel> items)
    {
        IOrderedEnumerable<ItemViewModel> o;
        if (GroupBy != GroupBy.None)
        {
            long?[] levels = GroupBy == GroupBy.Attribute ? GroupAttributes.Select(a => (long?)a).ToArray() : [null];
            o = items.SelectMany(i => InGroups(i, levels)).OrderBy(i => 0);
            for (var n = 0; n < levels.Length; n++)
            {
                var level = n;
                o = o.ThenBy(i => i.Groups[level].Order).ThenBy(i => i.Groups[level].Name, StringComparer.CurrentCultureIgnoreCase);
            }
            o = o.ThenBy(i => i.IsDirectory ? 0 : 1);
        }
        else o = items.Select(i => i.InGroups([], copy: false)).OrderBy(i => i.IsDirectory ? 0 : 1);
        o = ThenByColumn(o, SortColumn, SortDescending, SortAttribute);
        if (ThenBy is { } then) o = ThenByColumn(o, then, ThenDescending, null);
        return o.ThenBy(i => i.Name, NaturalComparer.Instance);
    }

    /// <summary>An item's rows: one for every combination of the groups it is in on each level.</summary>
    private List<ItemViewModel> InGroups(ItemViewModel item, long?[] levels)
    {
        List<GroupKey[]> paths = [[]];
        for (var n = 0; n < levels.Length; n++)
        {
            var bottom = n == levels.Length - 1;
            var keys = Grouping.KeysOf(item, GroupBy, levels[n]).Select(k => k with { IsBottom = bottom }).ToList();
            paths = paths.SelectMany(p => keys.Select(k => (GroupKey[])[.. p, k])).ToList();
        }
        return paths.Select((p, i) => item.InGroups(p, copy: i > 0)).ToList();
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

    private static bool IsHidden(FileEntry e) => !App.Settings.ShowHidden &&
        (        e.Name.StartsWith('.') || (e.Attributes & FileAttributes.Hidden) != 0 ||
        (OperatingSystem.IsMacOS() && e.Name is "Icon\r"));

    private void Watch(string? folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (folder == null) return;
        try
        {
            _watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler h = (_, e) => { FolderSizes.Forget(e.FullPath); Dispatcher.UIThread.Post(() => { _fsDebounce.Stop(); _fsDebounce.Start(); }); };
            _watcher.Created += h; _watcher.Deleted += h; _watcher.Changed += h;
            _watcher.Renamed += (s, e) => h(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch { _watcher = null; }
    }

    private readonly List<FileSystemWatcher> _itemWatchers = [];
    private HashSet<string> _itemFolders = [];

    /// <summary>
    /// An attribute view has no folder of its own to watch: it watches the ones its items are in (the first 100), so items
    /// renamed or deleted elsewhere show it here too.
    /// </summary>
    private void WatchItemFolders(IReadOnlyList<ItemViewModel> items)
    {
        var folders = items.Select(i => i.Location).Distinct(FileIdentity.PathComparer).Take(100).ToHashSet(FileIdentity.PathComparer);
        if (folders.SetEquals(_itemFolders)) return;
        _itemFolders = folders;
        foreach (var w in _itemWatchers) w.Dispose();
        _itemWatchers.Clear();
        foreach (var f in folders)
            try
            {
                var w = new FileSystemWatcher(f) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                w.Renamed += (_, _) => QueueReload();
                w.Deleted += (_, _) => QueueReload();
                w.EnableRaisingEvents = true;
                _itemWatchers.Add(w);
            }
            catch { /* gone, or a network drive without notifications */ }
    }

    private void QueueReload() => Dispatcher.UIThread.Post(() => { _fsDebounce.Stop(); _fsDebounce.Start(); });

    // ---------- actions on items (the view asks for names and confirmations) ----------

    public void Open(ItemViewModel item)
    {
        if (item.IsInArchive)
        {
            var inner = Current.InnerOf(item.FullPath);
            if (item.IsDirectory) Navigate(Location.ForArchive(Current.Archive, inner));
            else _ = OpenFromArchive([item]);
        }
        else if (item.IsDirectory) NavigateFolder(item.FullPath);
        else if (Path.GetExtension(item.Name).Equals(".zip", StringComparison.OrdinalIgnoreCase)) Navigate(Location.ForArchive(item.FullPath)); // as Explorer does
        else { App.Shell.Open(item.FullPath); RecentFiles.Note(item.FullPath); }
    }

    // ---------- longer work: archives, folder sizes ----------

    /// <summary>Runs work in the background with <paramref name="text"/> in the status bar. An error lands in the error bar; the result is then default.</summary>
    private async Task<T?> RunBusy<T>(string text, Func<T> work)
    {
        Busy = text;
        Error = null;
        try { return await Task.Run(work); }
        catch (OperationCanceledException) { return default; }
        catch (Exception ex) { Error = ex.Message; return default; }
        finally { if (Busy == text) Busy = null; }
    }

    /// <summary>Opens files inside an archive: throwaway copies, so changes to them aren't saved back.</summary>
    private async Task OpenFromArchive(IReadOnlyList<ItemViewModel> items)
    {
        foreach (var p in await ExtractToTemp(items, "Opening…")) App.Shell.Open(p);
    }

    /// <summary>Temporary copies of items inside the archive shown, for opening, previewing or dragging out.</summary>
    public async Task<IReadOnlyList<string>> ExtractToTemp(IReadOnlyList<ItemViewModel> items, string text = "Extracting…")
    {
        var loc = Current;
        if (!loc.IsArchive) return [];
        var inner = items.Select(i => loc.InnerOf(i.FullPath)).ToList();
        return await RunBusy(text, () => Archives.ExtractToTemp(loc.Archive, inner, loc.Inner)) ?? [];
    }

    /// <summary>Extracts some of the items shown in an archive to <paramref name="destDir"/>.</summary>
    public async Task<IReadOnlyList<string>> ExtractFromArchive(IReadOnlyList<ItemViewModel> items, string destDir)
    {
        var loc = Current;
        var inner = items.Select(i => loc.InnerOf(i.FullPath)).ToList();
        return await Extracted(RunBusy($"Extracting from {Path.GetFileName(loc.Archive)}…", () => Archives.Extract(loc.Archive, inner, destDir, loc.Inner)));
    }

    /// <summary>"Extract here" (<see cref="Archives.ExtractSmart"/>), or into a new folder named after the archive. Returns what was created.</summary>
    public async Task<IReadOnlyList<string>> ExtractArchive(string archive, bool newFolder) =>
        await Extracted(RunBusy($"Extracting {Path.GetFileName(archive)}…", () => newFolder ? Archives.ExtractToNewFolder(archive) : Archives.ExtractSmart(archive)));

    private async Task<IReadOnlyList<string>> Extracted(Task<List<string>?> work)
    {
        var created = await work ?? [];
        TagCatalog.AfterOwnWrite(); // values saved in the archive come back with the files
        if (Current.Folder != null) await LoadAsync();
        return created;
    }

    /// <summary>Compresses items to a new .zip or .7z next to the first. Returns its path.</summary>
    public async Task<string?> Compress(IReadOnlyList<ItemViewModel> items, string format)
    {
        var paths = items.Select(i => i.FullPath).ToList();
        if (paths.Count == 0 || !AllowsFileActions) return null;
        var dest = await RunBusy($"Compressing {paths.Count} item{(paths.Count == 1 ? "" : "s")}…", () => Archives.Compress(paths, format));
        if (dest != null && Current.Folder != null) await LoadAsync();
        return dest;
    }

    private CancellationTokenSource? _sizesCts;

    /// <summary>Adds up the size of every folder in the list; each shows as soon as it's known.</summary>
    public async Task CalculateFolderSizes()
    {
        _sizesCts?.Cancel();
        var cts = _sizesCts = new CancellationTokenSource();
        var folders = _all.Where(i => i.IsDirectory && !i.IsInArchive).Select(i => i.FullPath).ToList();
        if (folders.Count == 0) return;
        await RunBusy($"Calculating {folders.Count:N0} folder size{(folders.Count == 1 ? "" : "s")}…", () =>
        {
            FolderSizes.CalculateAsync(folders, (path, size) => Dispatcher.UIThread.Post(() =>
            {
                // By path: a refresh may have replaced the items meanwhile.
                foreach (var i in _all.Concat(Items).Where(i => i.IsDirectory && i.FullPath == path)) i.FolderSize = size;
            }), cts.Token).GetAwaiter().GetResult();
            return true;
        });
        if (!cts.IsCancellationRequested && (SortColumn == SortColumn.Size || ThenBy == SortColumn.Size || GroupBy == GroupBy.Size))
            Dispatcher.UIThread.Post(Resort); // after the sizes posted above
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

    public void RemoveTag(IReadOnlyList<ItemViewModel> items, long tagId)
    {
        if (items.Count > 0) Run(() => App.Tags.RemoveTag(items.Select(i => i.FullPath), tagId));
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
        if (IsTagView || IsSearching) TagCatalog.AfterOwnWrite(); // counts in the sidebar change; tag views drop trashed items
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

    /// <summary>
    /// Paste: copies (or, after Cut, moves) files into this folder, or into <paramref name="into"/>. A copy whose name is taken gets "name copy"; a move never
    /// replaces anything. Values go along either way. Returns the new paths.
    /// </summary>
    public async Task<List<string>> PasteAsync(IReadOnlyList<string> sources, bool move, string? into = null)
    {
        if ((into ?? Current.Folder) is not { } folder || sources.Count == 0) return [];
        var snapshot = TagCarry.Capture(sources);
        var pairs = new List<(string Source, string Copy)>();
        var errors = new List<string>();
        await RunBusy($"{(move ? "Moving" : "Copying")} {sources.Count} item{(sources.Count == 1 ? "" : "s")}…", () =>
        {
            foreach (var src in sources)
            {
                try
                {
                    var target = Path.Combine(folder, Path.GetFileName(src));
                    var isDir = Directory.Exists(src);
                    if (isDir && (folder + Path.DirectorySeparatorChar).StartsWith(src + Path.DirectorySeparatorChar, FileIdentity.PathComparison))
                        throw new IOException("A folder can't be put inside itself.");
                    if (move)
                    {
                        if (target.Equals(src, FileIdentity.PathComparison)) continue; // it already is here
                        if (Path.Exists(target)) throw new IOException("There already is one with this name here.");
                        if (!isDir) File.Move(src, target);
                        else
                            try { Directory.Move(src, target); }
                            catch (IOException) when (!Path.Exists(target)) // another volume: copy it all, then take the original away
                            {
                                CopyDirectory(src, target);
                                Directory.Delete(src, true);
                            }
                    }
                    else
                    {
                        if (Path.Exists(target)) target = CopyName(src, folder);
                        if (isDir) CopyDirectory(src, target);
                        else File.Copy(src, target);
                    }
                    pairs.Add((src, target));
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(src)}: {ex.Message}"); }
            }
            return true;
        });
        if (errors.Count > 0) Error = string.Join("\n", errors);
        if (TagCarry.Apply(snapshot, pairs)) TagCatalog.AfterOwnWrite();
        await LoadAsync();
        return pairs.Select(p => p.Copy).ToList();
    }

    /// <summary>"report copy.pdf", "report copy 2.pdf", …; folders "Photos copy". Next to the original, or in another folder.</summary>
    public static string CopyName(string path, string? inFolder = null)
    {
        var folder = inFolder ?? Path.GetDirectoryName(path)!;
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
        Orbits.Changed -= OnOrbitsChanged;
        Rules.Changed -= OnRulesChanged;
        FileClipboard.CutChanged -= OnCutChanged;
        WatchItemFolders([]);
        _fsDebounce.Stop();
        _searchDebounce.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _loadCts?.Cancel();
        _sizesCts?.Cancel();
    }
}
