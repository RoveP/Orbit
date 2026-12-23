using System.Collections.ObjectModel;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Services;

namespace Orbit.ViewModels;

public sealed record Crumb(string Name, Location Target);
public sealed record TagTabIcon(string Icon, System.Windows.Media.Brush Brush);

/// <summary>Columns to sort by. Attribute is the column of one attribute (<see cref="TabViewModel.SortAttribute"/>).</summary>
public enum SortColumn { Name, Tags, Modified, Type, Size, Location, Attribute }
/// <summary>How a list is grouped. Attribute groups by the values of one attribute (<see cref="TabViewModel.GroupAttribute"/>).</summary>
public enum GroupBy { None, Name, Type, Modified, Size, Tags, Location, Attribute }

/// <summary>One tab: a location, its history, its items, search and sorting. Keeps itself up to date.</summary>
public sealed class TabViewModel : ObservableObject, IDisposable
{
    private Location _current;
    private readonly Stack<Location> _back = new();
    private readonly Stack<Location> _forward = new();
    private ObservableCollection<ItemViewModel> _items = [];
    private List<ItemViewModel> _all = [];
    private string _title = "";
    private string _glyph = "\uE8B7";
    private IReadOnlyList<Crumb> _crumbs = [];
    private bool _isLoading;
    private string? _error;
    private string _searchText = "";
    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortDescending;
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;
    private readonly Dictionary<string, FileSystemWatcher> _itemWatchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _refreshDebounce;
    private readonly DispatcherTimer _searchDebounce;
    private string? _searchNote;   // from loading (e.g. "showing the first 2,000")
    private string? _filterNote;   // from the local filter (e.g. unknown tag)
    private int _iconSize = App.Settings?.IconSize ?? 0;
    private SortColumn? _thenBy;
    private bool _thenDescending;
    private GroupBy _groupBy;
    private List<long> _groupAttributes = [];
    private Dictionary<string, int>[] _groupRanks = [];
    private long? _sortAttribute;

    /// <summary>The attribute sorted by when <see cref="SortColumn"/> is Attribute.</summary>
    public long? SortAttribute => _sortAttribute;

    /// <summary>Sorts by one attribute's column (again: the other way round).</summary>
    public void SortByAttribute(long attributeId)
    {
        if (_sortColumn == SortColumn.Attribute && _sortAttribute == attributeId) _sortDescending = !_sortDescending;
        else { _sortColumn = SortColumn.Attribute; _sortAttribute = attributeId; _sortDescending = false; }
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        RememberView();
        ApplyFilterAndSort();
    }

    /// <summary>0 = details list; otherwise icons/thumbnails of this size.</summary>
    public int IconSize { get => _iconSize; set { if (Set(ref _iconSize, value)) RememberView(); } }

    public GroupBy GroupBy => _groupBy;
    /// <summary>The (first) attribute grouped by when <see cref="GroupBy"/> is Attribute.</summary>
    public long? GroupAttribute => _groupAttributes.Count > 0 ? _groupAttributes[0] : null;
    /// <summary>The attributes grouped by, one level each (Team, then Feature inside each team).</summary>
    public IReadOnlyList<long> GroupAttributes => _groupAttributes;
    /// <summary>How many levels of groups the list has.</summary>
    public int GroupLevels => _groupBy == GroupBy.None ? 0 : _groupBy == GroupBy.Attribute ? _groupAttributes.Count : 1;
    /// <summary>Changes whenever the kind of grouping does (so the list knows to rebuild its groups).</summary>
    public string GroupSignature => _groupBy + ":" + string.Join(",", _groupAttributes);

    /// <summary>Where a group goes at a level: sidebar order for values, then the usual order (dates, sizes), "No …" last.</summary>
    public int GroupRank(int level, string name) =>
        level < _groupRanks.Length && _groupRanks[level].TryGetValue(name, out var r) ? r : int.MaxValue;

    /// <summary>Adds an attribute as a further level of groups, or removes it.</summary>
    public void ToggleGroupLevel(long attribute)
    {
        if (_groupBy != GroupBy.Attribute || _groupAttributes.Count == 0) { SetGroupBy(GroupBy.Attribute, attribute); return; }
        if (_groupAttributes.Contains(attribute)) { if (_groupAttributes.Count > 1) _groupAttributes.Remove(attribute); else { SetGroupBy(GroupBy.None); return; } }
        else _groupAttributes.Add(attribute);
        OnPropertyChanged(nameof(GroupBy));
        RememberView();
        ApplyFilterAndSort();
    }
    /// <summary>The attributes an Orbit is about: the ones it shows any value of, then those of its single values.</summary>
    public IReadOnlyList<long> OrbitAttributes => _current is TagLocation { Orbit: not null } t
        ? (t.Attributes ?? []).Concat(t.Include.Select(id => App.Tags.GetTag(id)?.AttributeId ?? 0))
            .Where(a => a != 0 && App.Tags.GetAttribute(a) != null).Distinct().ToList()
        : [];

    public SortColumn? ThenBy => _thenBy;
    public bool ThenDescending => _thenDescending;

    public void SetGroupBy(GroupBy g, long? attribute = null)
    {
        if (g != GroupBy.Attribute) attribute = null;
        if (g == GroupBy.Attribute && attribute == null) g = GroupBy.None;
        List<long> attrs = attribute is { } a ? [a] : [];
        if (_groupBy == g && _groupAttributes.SequenceEqual(attrs)) return;
        _groupBy = g;
        _groupAttributes = attrs;
        OnPropertyChanged(nameof(GroupBy));
        RememberView();
        ApplyFilterAndSort();
    }

    /// <summary>Second sort key (Shift+click a column header). Null clears it.</summary>
    public void SetThenBy(SortColumn? col)
    {
        if (col == _sortColumn || col == SortColumn.Attribute) col = null;
        if (col != null && col == _thenBy) _thenDescending = !_thenDescending;
        else { _thenBy = col; _thenDescending = col is SortColumn.Modified or SortColumn.Size; }
        OnPropertyChanged(nameof(ThenBy));
        RememberView();
        ApplyFilterAndSort();
    }

    // ---------- remembered views ----------

    /// <summary>Key the view is remembered under: per folder, tag selection or archive (not searches).</summary>
    public string? ViewKey => _current switch
    {
        FolderLocation f => "f:" + f.Path.TrimEnd('\\').ToLowerInvariant(),
        TagLocation { Orbit: { } orbit } => "o:" + orbit,
        TagLocation t => t.Serialize(),
        ArchiveLocation a => "a:" + a.Archive.ToLowerInvariant(),
        HomeLocation => "home",
        StartLocation => "start",
        RecycleBinLocation => "recyclebin",
        _ => null,
    };

    private bool _restoringView;

    private void RememberView()
    {
        if (_restoringView || App.Settings == null || ViewKey is not { } key) return;
        var views = App.Settings.FolderViews;
        views[key] = CurrentView;
        if (views.Count > 5000) foreach (var k in views.Keys.Take(1000).ToList()) views.Remove(k);
    }

    public FolderView CurrentView => new(_iconSize, _sortColumn, _sortDescending, _thenBy, _thenDescending, _groupBy, GroupAttribute, _sortAttribute, _groupAttributes.ToArray());

    /// <summary>Makes this tab's view the one for every folder without its own, and forgets the per-folder ones.</summary>
    public void UseViewEverywhere()
    {
        App.Settings.DefaultView = CurrentView;
        App.Settings.IconSize = _iconSize;
        App.Settings.FolderViews.Clear();
    }

    private void RestoreView()
    {
        var v = ViewKey is { } key && App.Settings?.FolderViews.TryGetValue(key, out var saved) == true ? saved : App.Settings?.DefaultView;
        // Search results keep whatever the tab had.
        if (ViewKey == null) return;
        v ??= new FolderView(App.Settings?.IconSize ?? 0, SortColumn.Name, false, null, false, GroupBy.None);
        // An Orbit seen for the first time is grouped by the attribute it's about (Red team: by Team).
        if (_current is TagLocation { Orbit: { } orbitId } && App.Settings?.FolderViews.ContainsKey("o:" + orbitId) != true
            && OrbitAttributes is [var first, ..])
            v = v with { Group = GroupBy.Attribute, GroupAttribute = first, GroupAttributes = [first] };
        _restoringView = true;
        try
        {
            IconSize = v.IconSize;
            _sortColumn = v.Sort; _sortDescending = v.Descending;
            _thenBy = v.ThenBy; _thenDescending = v.ThenDescending;
            _groupBy = v.Group;
            _groupAttributes = (v.GroupAttributes ?? (v.GroupAttribute is { } g ? [g] : [])).Where(a => App.Tags.GetAttribute(a) != null).Distinct().ToList();
            if (_groupBy != GroupBy.Attribute) _groupAttributes = [];
            else if (_groupAttributes.Count == 0) _groupBy = GroupBy.None;
            _sortAttribute = v.SortAttribute;
            if (_sortColumn == SortColumn.Attribute && (_sortAttribute is not { } sa || App.Tags.GetAttribute(sa) == null)) { _sortColumn = SortColumn.Name; _sortAttribute = null; _sortDescending = false; }
            OnPropertyChanged(nameof(SortColumn)); OnPropertyChanged(nameof(SortDescending));
            OnPropertyChanged(nameof(ThenBy)); OnPropertyChanged(nameof(GroupBy));
        }
        finally { _restoringView = false; }
    }

    public TabViewModel(Location location)
    {
        _current = location;
        _refreshDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => { _refreshDebounce!.Stop(); _ = LoadAsync(preserve: true); }, Dispatcher.CurrentDispatcher);
        _searchDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => { _searchDebounce!.Stop(); _ = LoadAsync(preserve: false); }, Dispatcher.CurrentDispatcher);
        _refreshDebounce.Stop();
        _searchDebounce.Stop();
        AppEvents.TagsChanged += OnTagsChanged;
        AppEvents.FoldersChanged += OnFoldersChanged;
        AppEvents.OrbitsChanged += OnOrbitsChanged;
        UpdateHeader();
        RestoreView();
        _ = LoadAsync(preserve: false);
    }

    // ---------- bindable state ----------

    public Location Current => _current;
    public ObservableCollection<ItemViewModel> Items { get => _items; private set => Set(ref _items, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Glyph { get => _glyph; private set => Set(ref _glyph, value); }

    private IReadOnlyList<TagTabIcon> _tagIcons = [];
    private string? _iconSource;

    /// <summary>For a tag tab: its tags' selected icons and colors.</summary>
    public IReadOnlyList<TagTabIcon> TagIcons
    {
        get => _tagIcons;
        private set { _tagIcons = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasTagIcons)); OnPropertyChanged(nameof(ShowGlyph)); }
    }

    public bool HasTagIcons => _tagIcons.Count > 0;

    /// <summary>Windows' icon for the place (the same one the sidebar shows), loaded when the tab is drawn.</summary>
    public System.Windows.Media.ImageSource? Icon
    {
        get
        {
            if (_iconSource is not { } src) return null;
            return Services.Thumbnails.CachedShellIcon(src, () =>
            {
                if (_iconSource != src) return;
                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(ShowGlyph));
            });
        }
    }

    /// <summary>The plain glyph: no tag colors, and Windows has no icon for the place (not while it's still loading).</summary>
    public bool ShowGlyph => !HasTagIcons && (_iconSource == null || (Services.Thumbnails.IsShellIconLoaded(_iconSource) && Icon == null));

    private void SetIcon(string? source, IReadOnlyList<TagTabIcon>? tagIcons = null)
    {
        _iconSource = source;
        TagIcons = tagIcons ?? [];
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(ShowGlyph));
    }
    public IReadOnlyList<Crumb> Crumbs { get => _crumbs; private set => Set(ref _crumbs, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _error != null;
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    public bool CanGoUp => _current is FolderLocation or TagLocation or SearchLocation or ArchiveLocation;
    /// <summary>Views filtered in memory by the search box (the rest search with Everything).</summary>
    private bool FiltersLocally => _current is TagLocation or HomeLocation or ArchiveLocation or RecycleBinLocation;
    public string? FolderPath => (_current as FolderLocation)?.Path;
    public bool IsFolder => _current is FolderLocation;
    public bool IsSearching => _current is FolderLocation or StartLocation or WelcomeLocation && _searchText.Trim().Length > 0;
    /// <summary>The Home page is showing (not search results typed on it).</summary>
    public bool IsStartPage => _current is StartLocation && _searchText.Trim().Length == 0;
    /// <summary>The welcome page of a new tab is showing (not search results typed on it).</summary>
    public bool IsWelcomePage => _current is WelcomeLocation && _searchText.Trim().Length == 0;
    public bool ShowLocationColumn => _current is TagLocation or SearchLocation or RecycleBinLocation || IsSearching;
    public string AddressText => _current switch
    {
        FolderLocation f => f.Path,
        SearchLocation s => s.Query,
        ArchiveLocation a => a.Inner.Length == 0 ? a.Archive : Path.Combine(a.Archive, a.Inner),
        _ => "",
    };

    public string SearchPlaceholder => _current switch
    {
        FolderLocation f => "Search " + (Path.GetFileName(f.Path.TrimEnd('\\')) is { Length: > 0 } n ? n : f.Path) + "  ·  tag:Work ext:pdf",
        TagLocation { Orbit: not null } => "Filter " + Title + "  ·  team:red  ext:pdf  dm:thisweek",
        TagLocation => "Filter  ·  ext:pdf  dm:thisweek  tag:…",
        ArchiveLocation a => "Filter " + Path.GetFileName(a.Archive),
        StartLocation => "Search this PC  ·  tag:Work ext:pdf",
        RecycleBinLocation => "Filter the Recycle Bin  ·  ext:pdf  tag:…",
        _ => "Search this PC",
    };

    public string StatusText
    {
        get
        {
            if (IsStartPage || IsWelcomePage) return "";
            var s = $"{_items.Count:N0} item{(_items.Count == 1 ? "" : "s")}";
            if ((_filterNote ?? _searchNote) is { } note) s += "  ·  " + note;
            return s;
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            OnPropertyChanged(nameof(IsSearching));
            OnPropertyChanged(nameof(IsStartPage));
            OnPropertyChanged(nameof(IsWelcomePage));
            OnPropertyChanged(nameof(ShowLocationColumn));
            if (FiltersLocally) ApplyFilterAndSort();
            else { _searchDebounce.Stop(); _searchDebounce.Start(); }
        }
    }

    public SortColumn SortColumn => _sortColumn;
    public bool SortDescending => _sortDescending;

    /// <summary>Sorts again (after sizes or other sort keys changed).</summary>
    public void Resort() => ApplyFilterAndSort(preserve: true);

    public void SortBy(SortColumn col)
    {
        if (col == SortColumn.Attribute) { if (_sortAttribute is { } a) SortByAttribute(a); return; }
        if (_sortColumn == col) _sortDescending = !_sortDescending;
        else
        {
            _sortColumn = col; _sortDescending = col is SortColumn.Modified or SortColumn.Size;
            if (_thenBy == col) { _thenBy = null; OnPropertyChanged(nameof(ThenBy)); }
        }
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        RememberView();
        ApplyFilterAndSort();
    }

    // ---------- navigation ----------

    public void Navigate(Location loc, bool addToHistory = true)
    {
        if (loc.Equals(_current) && _searchText.Length == 0) { _ = LoadAsync(preserve: true); return; }
        if (addToHistory) { _back.Push(_current); _forward.Clear(); }
        _current = loc;
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        AfterNavigate();
    }

    public void GoBack()
    {
        if (_back.Count == 0) return;
        _forward.Push(_current);
        _current = _back.Pop();
        AfterNavigate();
    }

    public void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Push(_current);
        _current = _forward.Pop();
        AfterNavigate();
    }

    public void GoUp()
    {
        switch (_current)
        {
            case FolderLocation f:
                var parent = Path.GetDirectoryName(f.Path.TrimEnd('\\'));
                Navigate(parent == null ? new HomeLocation() : new FolderLocation(parent.Length == 2 ? parent + "\\" : parent));
                break;
            case ArchiveLocation a:
                if (a.Inner.Length > 0) Navigate(a with { Inner = Path.GetDirectoryName(a.Inner) ?? "" });
                else Navigate(new FolderLocation(Path.GetDirectoryName(a.Archive)!));
                break;
            default:
                Navigate(new HomeLocation());
                break;
        }
    }

    public void Refresh() => _ = LoadAsync(preserve: true);
    public Task RefreshAsync() => LoadAsync(preserve: true);

    /// <summary>Changes the location without adding a history entry (e.g. toggling All/Any on a tag view).</summary>
    public void Replace(Location loc)
    {
        _current = loc;
        AfterNavigate();
    }

    private void AfterNavigate()
    {
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        UpdateHeader();
        foreach (var n in new[] { nameof(Current), nameof(CanGoBack), nameof(CanGoForward), nameof(CanGoUp), nameof(FolderPath),
                     nameof(IsFolder), nameof(IsSearching), nameof(IsStartPage), nameof(IsWelcomePage), nameof(ShowLocationColumn), nameof(AddressText), nameof(SearchPlaceholder) })
            OnPropertyChanged(n);
        RestoreView();
        _ = LoadAsync(preserve: false);
    }

    private void UpdateHeader()
    {
        switch (_current)
        {
            case FolderLocation f:
            {
                var name = Path.GetFileName(f.Path.TrimEnd('\\'));
                Title = name.Length > 0 ? name : f.Path.TrimEnd('\\');
                Glyph = "\uE8B7";
                SetIcon(f.Path);
                var crumbs = new List<Crumb> { new("This PC", new HomeLocation()) };
                var root = Path.GetPathRoot(f.Path) ?? f.Path;
                crumbs.Add(new Crumb(root.TrimEnd('\\'), new FolderLocation(root)));
                var acc = root;
                foreach (var part in f.Path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    acc = Path.Combine(acc, part);
                    crumbs.Add(new Crumb(part, new FolderLocation(acc)));
                }
                Crumbs = crumbs;
                SetupWatcher(f.Path);
                break;
            }
            case TagLocation { Orbit: { } orbitId } t when Services.Orbits.Get(orbitId) is { } orbit:
            {
                Title = orbit.Name;
                Glyph = "\uE8EC";
                var (icon, brush) = Services.Orbits.IconOf(orbit);
                SetIcon(null, [new TagTabIcon(icon, brush)]);
                Crumbs = [new Crumb("Orbits", t), new Crumb(Title, t)];
                SetupWatcher(null);
                break;
            }
            case TagLocation t:
            {
                Title = TagTitle(t);
                Glyph = "\uE8EC";
                // An icon per attribute (any of its values), then one per value in its color.
                SetIcon(null, t.AnyOf.Select(App.Tags.GetAttribute).OfType<TagAttribute>().Select(a => new TagTabIcon(a.Icon, TagBrushes.AttributeIcon))
                    .Concat(Services.TagSort.Sorted(t.Include.Select(App.Tags.GetTag).OfType<Tag>(), x => x.Id, x => x.Name)
                        .Select(x => new TagTabIcon(x.Icon, TagBrushes.For(x.Color)))).ToList());
                Crumbs = [new Crumb("Attributes", t), new Crumb(Title, t)];
                SetupWatcher(null);
                break;
            }
            case ArchiveLocation a:
            {
                Title = a.Inner.Length == 0 ? Path.GetFileName(a.Archive) : Path.GetFileName(a.Inner);
                Glyph = "\uE7B8";
                SetIcon(a.Inner.Length == 0 ? a.Archive : null);
                var crumbs = new List<Crumb> { new("This PC", new HomeLocation()) };
                var root = Path.GetPathRoot(a.Archive) ?? "";
                crumbs.Add(new Crumb(root.TrimEnd('\\'), new FolderLocation(root)));
                var acc = root;
                foreach (var part in (Path.GetDirectoryName(a.Archive) ?? "")[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    acc = Path.Combine(acc, part);
                    crumbs.Add(new Crumb(part, new FolderLocation(acc)));
                }
                crumbs.Add(new Crumb(Path.GetFileName(a.Archive), a with { Inner = "" }));
                var inner = "";
                foreach (var part in a.Inner.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    inner = inner.Length == 0 ? part : inner + "\\" + part;
                    crumbs.Add(new Crumb(part, a with { Inner = inner }));
                }
                Crumbs = crumbs;
                SetupWatcher(null);
                break;
            }
            case SearchLocation s:
                Title = "Search: " + s.Query;
                Glyph = "\uE721";
                SetIcon(null);
                Crumbs = [new Crumb("This PC", new HomeLocation()), new Crumb("Search results", s)];
                SetupWatcher(null);
                break;
            case RecycleBinLocation:
                Title = "Recycle Bin";
                Glyph = "\uE74D";
                SetIcon("::{645FF040-5081-101B-9F08-00AA002F954E}");
                Crumbs = [new Crumb("Recycle Bin", new RecycleBinLocation())];
                SetupWatcher(null);
                break;
            case WelcomeLocation:
                Title = "Welcome";
                Glyph = "\uE8EC";
                SetIcon(Environment.ProcessPath); // the app's own icon
                Crumbs = [new Crumb("Welcome to Orbit", new WelcomeLocation())];
                SetupWatcher(null);
                break;
            case StartLocation:
                Title = "Home";
                Glyph = "\uE80F";
                SetIcon("::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}");
                Crumbs = [new Crumb("Home", new StartLocation())];
                SetupWatcher(null);
                break;
            default:
                Title = "This PC";
                Glyph = "\uE7F8";
                SetIcon("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}");
                Crumbs = [new Crumb("This PC", new HomeLocation())];
                SetupWatcher(null);
                break;
        }
    }

    /// <summary>
    /// "Feature + Team: Red + Black + Tags: Urgent − Done": attributes (any of their values) by name, then the values of each
    /// attribute together; joined by + (Match All) or | (Any).
    /// </summary>
    public static string TagTitle(TagLocation t)
    {
        var join = t.Match == TagMatch.All ? " + " : " | ";
        var parts = t.AnyOf.Select(App.Tags.GetAttribute).OfType<TagAttribute>().Select(a => a.Name).ToList();
        foreach (var g in Services.TagSort.Sorted(t.Include.Select(App.Tags.GetTag).OfType<Tag>(), x => x.Id, x => x.Name).GroupBy(x => x.AttributeId))
            parts.Add($"{g.First().AttributeName}: {string.Join(join, g.Select(x => x.Name))}");
        var title = parts.Count == 0 ? "Attributes" : string.Join(join, parts);
        if (t.Exclude.Length > 0) title += " − " + string.Join(", ", t.Exclude.Select(id => App.Tags.GetTag(id)?.FullName ?? "?"));
        return title;
    }

    /// <summary>
    /// An attribute view lists items from anywhere, so it watches the folders they're in: renamed (say in Obsidian), moved
    /// out or deleted elsewhere, the list follows. Capped, so a value on thousands of scattered items doesn't hold a
    /// thousand watchers; the rest are picked up on the next refresh.
    /// </summary>
    private void WatchItemFolders(IEnumerable<ItemViewModel> items)
    {
        var folders = items.Select(i => Path.GetDirectoryName(i.FullPath.TrimEnd('\\'))).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).Take(100).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _itemWatchers.Keys.Where(k => !folders.Contains(k)).ToList())
        {
            _itemWatchers[gone].Dispose();
            _itemWatchers.Remove(gone);
        }
        foreach (var folder in folders.Where(f => !_itemWatchers.ContainsKey(f)))
        {
            try
            {
                var w = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                w.Renamed += (_, _) => QueueRefresh();
                w.Deleted += (_, _) => QueueRefresh();
                w.EnableRaisingEvents = true;
                _itemWatchers[folder] = w;
            }
            catch { /* a folder that can't be watched */ }
        }
    }

    private void StopItemWatchers()
    {
        foreach (var w in _itemWatchers.Values) w.Dispose();
        _itemWatchers.Clear();
    }

    private void SetupWatcher(string? folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        StopItemWatchers();
        if (folder == null) return;
        try
        {
            var w = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                               NotifyFilters.Size | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler changed = (_, e) => { FolderSizes.Forget(e.FullPath); QueueRefresh(); };
            w.Created += changed; w.Deleted += changed; w.Changed += changed;
            w.Renamed += (_, e) => { FolderSizes.Forget(e.FullPath); FolderSizes.Forget(e.OldFullPath); QueueRefresh(); };
            w.Error += (_, _) => QueueRefresh();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { /* e.g. network share that doesn't support notifications */ }
    }

    private void QueueRefresh() => _refreshDebounce.Dispatcher.BeginInvoke(() => { _refreshDebounce.Stop(); _refreshDebounce.Start(); });

    // ---------- change notifications ----------

    /// <summary>A tab showing an Orbit follows it: new name, new contents. A deleted Orbit leaves its view behind, unnamed.</summary>
    private void OnOrbitsChanged()
    {
        if (_current is not TagLocation { Orbit: { } id } t) return;
        _current = Services.Orbits.Resolve(id) ?? t with { Orbit = null };
        UpdateHeader();
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(SearchPlaceholder));
        _ = LoadAsync(preserve: true);
    }

    private void OnTagsChanged()
    {
        if (_current is ArchiveLocation) return;
        if (_current is TagLocation) { UpdateHeader(); _ = LoadAsync(preserve: true); return; }
        foreach (var i in _all) i.RefreshTags();
        if (_sortColumn is SortColumn.Tags or SortColumn.Attribute || _thenBy == SortColumn.Tags || _groupBy is GroupBy.Tags or GroupBy.Attribute) ApplyFilterAndSort();
    }

    private void OnFoldersChanged(IReadOnlyCollection<string> folders)
    {
        foreach (var f0 in folders) if (f0 != null) FolderSizes.Forget(f0);
        if (_current is FolderLocation f && !IsSearching)
        {
            if (folders.Contains(f.Path.TrimEnd('\\'))) _ = LoadAsync(preserve: true);
        }
        else if (_current is TagLocation or SearchLocation or RecycleBinLocation || IsSearching) QueueRefresh();
    }

    // ---------- loading ----------

    private static bool _markedStartup;

    private async Task LoadAsync(bool preserve)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var loc = _current;
        var search = _searchText.Trim();
        var showHidden = App.Settings.ShowHidden;
        if (!preserve && loc is TagLocation tl && search.Length == 0 && CachedTaggedItems(tl) is var (quick, quickNote))
        {
            // Show what the last look found now; the query below checks the disk and updates it in place.
            _searchNote = quickNote;
            _all = quick;
            ApplyFilterAndSort();
            preserve = true;
        }
        if (!preserve) IsLoading = true;
        Error = null;
        try
        {
            var (items, note) = await Task.Run(() => Fetch(loc, search, showHidden, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            _searchNote = note;
            if (preserve && _all.Count > 0) Merge(items);
            else _all = items;
            ApplyFilterAndSort(preserve);
            if (loc is TagLocation) WatchItemFolders(items);
            if (!_markedStartup)
            {
                _markedStartup = true;
                App.Mark($"folder read ({items.Count} items)");
                System.Windows.Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => App.Mark("first folder listed"));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            Error = ex switch
            {
                UnauthorizedAccessException => "You don't have permission to open this folder.",
                DirectoryNotFoundException => "This folder doesn't exist anymore.",
                _ => ex.Message,
            };
            _all = [];
            Items = [];
        }
        finally
        {
            if (_loadCts == cts) IsLoading = false;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private static (List<ItemViewModel>, string?) Fetch(Location loc, string search, bool showHidden, CancellationToken ct)
    {
        switch (loc)
        {
            case StartLocation or WelcomeLocation when search.Length > 0:
                return Search(SearchFilter.Parse(search), null, ct);
            case StartLocation or WelcomeLocation:
                return ([], null);
            case FolderLocation f when search.Length > 0:
                return Search(SearchFilter.Parse(search), f.Path, ct);
            case FolderLocation f:
            {
                var entries = FileIdentity.ListDirectory(f.Path);
                ct.ThrowIfCancellationRequested();
                var list = new List<ItemViewModel>(entries.Count);
                foreach (var e in entries)
                {
                    if (!showHidden && (e.Attributes & FileAttributes.Hidden) != 0) continue;
                    var vm = new ItemViewModel(e);
                    vm.RefreshTags();
                    list.Add(vm);
                }
                return (list, null);
            }
            case TagLocation t:
            {
                if (t.IsEmpty) return ([], null);
                var results = App.Tags.QueryGroups(t.Groups(), t.Match, t.Exclude);
                ct.ThrowIfCancellationRequested();
                return TaggedItems(results);
            }
            case SearchLocation s:
                return Search(SearchFilter.Parse(s.Query), null, ct);
            case RecycleBinLocation:
                return (RecycleBinItems.List().Select(RecycledItemViewModel.From).OfType<ItemViewModel>().ToList(), null);
            case ArchiveLocation a:
            {
                var list = new List<ItemViewModel>();
                foreach (var e in Archives.Children(a.Archive, a.Inner))
                {
                    ct.ThrowIfCancellationRequested();
                    list.Add(new ItemViewModel(new FileEntry(a.Archive + "\\" + e.Path, e.Name, e.IsDirectory, e.IsDirectory ? -1 : e.Size,
                        e.Modified, e.Modified, e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, default)));
                }
                return (list, null);
            }
            default:
                return (HomeItems(), null);
        }
    }

    private static (List<ItemViewModel>, string?) TaggedItems(List<TaggedItem> results)
    {
        var list = new List<ItemViewModel>(results.Count);
        var missing = 0;
        foreach (var r in results)
        {
            if (r.Entry == null) { missing++; continue; }
            var vm = new ItemViewModel(r.Entry);
            vm.RefreshTags(r.TagIds);
            list.Add(vm);
        }
        return (list, missing > 0 ? $"{missing} tagged item{(missing == 1 ? "" : "s")} not found (deleted, or on a drive that isn't connected)" : null);
    }

    /// <summary>
    /// An attribute view as the last look found it, without touching the disk: shown at once while the real query
    /// checks where everything is now. Null when some item hasn't been looked up yet.
    /// </summary>
    private static (List<ItemViewModel>, string?)? CachedTaggedItems(TagLocation t)
    {
        try { return t.IsEmpty ? null : App.Tags.QueryGroupsCached(t.Groups(), t.Match, t.Exclude) is { } r ? TaggedItems(r) : null; }
        catch { return null; } // the real query reports any problem
    }

    /// <summary>
    /// Everything search, combined with tags: tag terms are taken out and applied to the results. With only tag terms
    /// (e.g. "tag:Work ext:pdf" has more, "tag:Work" alone doesn't) the tag database is asked directly, which finds every match.
    /// </summary>
    private static (List<ItemViewModel>, string?) Search(SearchFilter filter, string? folder, CancellationToken ct)
    {
        if (filter.UnknownTags.Count > 0)
            return ([], "no value called " + string.Join(", ", filter.UnknownTags.Select(t => $"\"{t}\"")));
        var scope = folder == null ? null : folder.TrimEnd('\\') + "\\";
        if (filter.Tags.Count > 0)
        {
            var list = new List<ItemViewModel>();
            foreach (var r in App.Tags.QueryGroups(filter.Tags, TagMatch.All, filter.NotTags.ToArray()))
            {
                ct.ThrowIfCancellationRequested();
                if (r.Entry == null || InRecycleBin(r.Entry.FullPath)) continue;
                if (scope != null && !r.Entry.FullPath.StartsWith(scope, StringComparison.OrdinalIgnoreCase)) continue;
                var vm = new ItemViewModel(r.Entry);
                vm.RefreshTags(r.TagIds);
                if (filter.Matches(vm)) list.Add(vm);
            }
            return (list, null);
        }
        // content: makes Everything read files. With nothing else to go on it would read every file on the PC.
        if (filter.Contents.Count > 0 && scope == null && filter.Words.Count == 0 && filter.Extensions.Count == 0 && filter.MinSize == null
            && filter.MaxSize == null && filter.From == null && filter.To == null)
            return ([], "searching inside files needs a folder, or something to narrow it, like ext:txt or dm:thisyear");
        // Deleted files are the Recycle Bin view's business, not search results.
        var query = (scope == null ? "" : $"\"{scope}\" ") + filter.EverythingQuery + " !\"\\$Recycle.Bin\\\"";
        var (items, note) = EverythingSearch(query, ct);
        items = items.Where(i => !InRecycleBin(i.FullPath)).ToList();
        if (filter.HasTagTerms) items = items.Where(filter.MatchesTags).ToList();
        return (items, note);
    }

    private static bool InRecycleBin(string path) => path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);

    private static (List<ItemViewModel>, string?) EverythingSearch(string query, CancellationToken ct)
    {
        if (App.Everything == null)
            throw new InvalidOperationException("Search couldn't connect to Everything. Restart Orbit and try again.");
        if (!EverythingClient.EnsureRunning(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException(EverythingClient.FindExe() == null
                ? "Search needs Everything (voidtools.com), which isn't installed. Install it and try again."
                : "Everything didn't start. Start it and try again.");
        const int max = 2000;
        var r = App.Everything.SearchAsync(query, max, ct).GetAwaiter().GetResult();
        var list = new List<ItemViewModel>(r.Items.Count);
        foreach (var e in r.Items)
        {
            var vm = new ItemViewModel(e);
            vm.RefreshTags();
            list.Add(vm);
        }
        return (list, r.TotalCount > r.Items.Count ? $"showing the first {max:N0} of {r.TotalCount:N0} matches" : null);
    }

    private static List<ItemViewModel> HomeItems() => DriveItems().Cast<ItemViewModel>().ToList();

    public static List<DriveItem> DriveItems()
    {
        var list = new List<DriveItem>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                var label = d.IsReady && d.VolumeLabel.Length > 0 ? d.VolumeLabel : d.DriveType switch
                {
                    DriveType.Removable => "USB Drive",
                    DriveType.Network => "Network Drive",
                    DriveType.CDRom => "DVD Drive",
                    _ => "Local Disk",
                };
                var name = $"{label} ({d.Name.TrimEnd('\\')})";
                var size = d.IsReady ? d.TotalSize : -1;
                var free = d.IsReady ? d.AvailableFreeSpace : -1;
                var e = new FileEntry(d.RootDirectory.FullName, name, true, -1, DateTime.MinValue, DateTime.MinValue, FileAttributes.Directory, default);
                list.Add(new DriveItem(e, size, free));
            }
            catch { /* drive vanished */ }
        }
        return list;
    }

    private void Merge(List<ItemViewModel> fresh)
    {
        var old = _all.ToDictionary(i => i.FullPath, StringComparer.OrdinalIgnoreCase);
        var merged = new List<ItemViewModel>(fresh.Count);
        foreach (var n in fresh)
        {
            if (old.TryGetValue(n.FullPath, out var o) && o.GetType() == n.GetType())
            {
                if (o.Entry != n.Entry) o.Entry = n.Entry;
                o.RefreshTags(n.Tags.Select(t => t.Id).ToArray());
                merged.Add(o);
            }
            else merged.Add(n);
        }
        _all = merged;
    }

    private void ApplyFilterAndSort(bool preserve = false)
    {
        IEnumerable<ItemViewModel> q = _all;
        if (FiltersLocally && _searchText.Trim().Length > 0)
        {
            var f = SearchFilter.Parse(_searchText);
            q = q.Where(f.Matches);
            _filterNote = f.UnknownTags.Count > 0 ? "no value called " + string.Join(", ", f.UnknownTags.Select(t => $"\"{t}\"")) : null;
        }
        else _filterNote = null;
        var sorted = Sort(q).ToList();

        if (preserve && _items.Count > 0)
        {
            // Update in place so selection and scroll position survive a refresh.
            var keep = sorted.ToHashSet();
            for (var i = _items.Count - 1; i >= 0; i--)
                if (!keep.Contains(_items[i])) _items.RemoveAt(i);
            for (var i = 0; i < sorted.Count; i++)
            {
                if (i < _items.Count && ReferenceEquals(_items[i], sorted[i])) continue;
                var existing = _items.IndexOf(sorted[i]);
                if (existing >= 0) _items.Move(existing, i);
                else _items.Insert(i, sorted[i]);
            }
        }
        else Items = new ObservableCollection<ItemViewModel>(sorted);
        OnPropertyChanged(nameof(StatusText));
    }

    private IEnumerable<ItemViewModel> Sort(IEnumerable<ItemViewModel> items)
    {
        IOrderedEnumerable<ItemViewModel> o;
        if (_groupBy != GroupBy.None)
        {
            // One level per grouping (several attributes nest); an item with two values is in both groups.
            var levels = _groupBy == GroupBy.Attribute ? _groupAttributes.Select(a => (By: GroupBy.Attribute, Attr: (long?)a)).ToList() : [(_groupBy, null)];
            var keys = new Dictionary<ItemViewModel, List<(int Order, string Name)>[]>();
            foreach (var i in items)
            {
                var k = levels.Select(l => Grouping.KeysOf(i, l.By, l.Attr)).ToArray();
                keys[i] = k;
                i.SetGroupKeys(k.Select(l => l.Select(x => x.Name).ToArray()).ToArray());
            }
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            _groupRanks = levels.Select((_, n) => keys.Values.SelectMany(k => k[n]).Distinct()
                .OrderBy(x => x.Order).ThenBy(x => x.Name, cmp)
                .Select((x, r) => (x.Name, r)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.Min(x => x.r))).ToArray();
            o = keys.Keys.OrderBy(i => GroupRank(0, keys[i][0][0].Name));
            for (var n = 1; n < levels.Count; n++) { var level = n; o = o.ThenBy(i => GroupRank(level, keys[i][level][0].Name)); }
            o = o.ThenBy(i => FoldersFirst && i.IsDirectory ? 0 : 1);
        }
        else o = items.OrderBy(i => FoldersFirst && i.IsDirectory ? 0 : 1);
        o = ThenByColumn(o, _sortColumn, _sortDescending, _sortAttribute);
        if (_thenBy is { } then) o = ThenByColumn(o, then, _thenDescending, null);
        return o.ThenBy(i => i.Name, NaturalComparer.Instance);
    }

    /// <summary>Folders come before files, except when sorting by attributes: then items with values come first, files or not.</summary>
    private bool FoldersFirst => _sortColumn is not (SortColumn.Attribute or SortColumn.Tags);

    private static IOrderedEnumerable<ItemViewModel> ThenByColumn(IOrderedEnumerable<ItemViewModel> o, SortColumn col, bool desc, long? attribute)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        // Empty cells go last either way.
        if (col == SortColumn.Attribute)
        {
            o = o.ThenBy(i => i.SortKeyOf(attribute).Length == 0);
            return desc ? o.ThenByDescending(i => i.SortKeyOf(attribute), cmp) : o.ThenBy(i => i.SortKeyOf(attribute), cmp);
        }
        return (col, desc) switch
        {
            (SortColumn.Modified, false) => o.ThenBy(i => i.Modified),
            (SortColumn.Modified, true) => o.ThenByDescending(i => i.Modified),
            (SortColumn.Size, false) => o.ThenBy(i => i.Size),
            (SortColumn.Size, true) => o.ThenByDescending(i => i.Size),
            (SortColumn.Type, false) => o.ThenBy(i => i.TypeName, cmp),
            (SortColumn.Type, true) => o.ThenByDescending(i => i.TypeName, cmp),
            (SortColumn.Tags, false) => o.ThenBy(i => i.Tags.Count == 0).ThenBy(i => i.TagSortKey, cmp),
            (SortColumn.Tags, true) => o.ThenBy(i => i.Tags.Count == 0).ThenByDescending(i => i.TagSortKey, cmp),
            (SortColumn.Location, false) => o.ThenBy(i => i.Location, cmp),
            (SortColumn.Location, true) => o.ThenByDescending(i => i.Location, cmp),
            (_, true) => o.ThenByDescending(i => i.Name, NaturalComparer.Instance),
            _ => o.ThenBy(i => i.Name, NaturalComparer.Instance),
        };
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _watcher?.Dispose();
        StopItemWatchers();
        _refreshDebounce.Stop();
        _searchDebounce.Stop();
        AppEvents.TagsChanged -= OnTagsChanged;
        AppEvents.FoldersChanged -= OnFoldersChanged;
        AppEvents.OrbitsChanged -= OnOrbitsChanged;
    }
}

/// <summary>
/// Something in the Recycle Bin. Shown under its original name, with the folder it was deleted from as its location and
/// the time it was deleted as its date. Its path is the $R item Windows keeps, which still has the file id, so its tags show.
/// </summary>
public sealed class RecycledItemViewModel(FileEntry e, RecycledItem item) : ItemViewModel(e)
{
    public RecycledItem Item { get; } = item;
    public override string Location => Path.GetDirectoryName(Item.OriginalPath) ?? "";

    public static RecycledItemViewModel? From(RecycledItem item)
    {
        if (FileIdentity.GetEntry(item.Path) is not { } e) return null;
        var vm = new RecycledItemViewModel(e with { Name = Path.GetFileName(item.OriginalPath), Modified = item.Deleted }, item);
        vm.RefreshTags();
        return vm;
    }
}

/// <summary>A drive on the This PC page, with a usage bar.</summary>
public sealed class DriveItem(FileEntry e, long total, long free) : ItemViewModel(e)
{
    public long Total { get; } = total;
    public long Free { get; } = free;
    public double UsedFraction => Total > 0 ? 1 - (double)Free / Total : 0;
    public string SpaceText => Total > 0 ? $"{FormatSize(Free)} free of {FormatSize(Total)}" : "";
}

/// <summary>Sorts "file2" before "file10", like Explorer.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
}
