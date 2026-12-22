using Avalonia.Media.Immutable;
using Avalonia.Media;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>A part of the address.</summary>
public sealed record Crumb(string Name, NavLocation? Target);

/// <summary>An icon on a tab.</summary>
public sealed record TabIcon(TagIcon? Icon, IBrush Brush);

/// <summary>A heading in a grouped list: click it to fold the group away.</summary>
public sealed class GroupHeader(string name, int count, bool collapsed) : ObservableObject
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public string CountText => $" ({Count})";
    public bool IsCollapsed { get; } = collapsed;
    public TagIcon Chevron => IsCollapsed ? UiIcons.ChevronRight : UiIcons.ChevronDown;
    /// <summary>The value's icon and color, when the groups are values.</summary>
    public TagIcon? Icon { get; init; }
    public IBrush? Brush { get; init; }
    public bool HasIcon => Icon != null;
}

/// <summary>
/// One tab: where it is (a folder, values, an Orbit, a search, a page), its history, what it lists and how (search box,
/// sort, grouping, details or icons). Loads off the UI thread; a newer navigation always wins over a load still running.
/// Folders are watched, so the list follows changes made by other programs.
/// </summary>
public sealed class TabViewModel : ObservableObject, IDisposable
{
    private const int MaxSearchResults = 2000;
    private readonly AppServices _app;
    private readonly Stack<NavLocation> _back = new(), _forward = new();
    private readonly DispatcherTimer _searchDelay, _reloadDelay;
    private readonly HashSet<string> _collapsed = [];
    private List<ItemRow> _all = [];
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;

    public TabViewModel(AppServices app, NavLocation start)
    {
        _app = app;
        BackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        ForwardCommand = new RelayCommand(GoForward, () => _forward.Count > 0);
        UpCommand = new RelayCommand(GoUp, () => Parent(Current) != null);
        RefreshCommand = new RelayCommand(() => _ = LoadAsync());
        _searchDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => { _searchDelay!.Stop(); _ = LoadAsync(); });
        _reloadDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { _reloadDelay!.Stop(); _ = LoadAsync(); });
        _app.TagsChanged += OnTagsChanged;
        _app.FoldersChanged += OnFoldersChanged;
        _app.OrbitsChanged += OnOrbitsChanged;
        Navigate(start);
    }

    public RelayCommand BackCommand { get; }
    public RelayCommand ForwardCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand RefreshCommand { get; }

    /// <summary>What the list shows: rows, and group headings when grouped.</summary>
    public ObservableCollection<object> Items { get; } = [];

    /// <summary>The rows shown, in order, each once (a row can be under several group headings).</summary>
    public IReadOnlyList<ItemRow> Rows { get; private set; } = [];

    /// <summary>Raised before and after <see cref="Items"/> is replaced, so the view can keep the selection.</summary>
    public event Action? Rebuilding, Rebuilt;

    /// <summary>Raised after the tab moved somewhere else.</summary>
    public event Action? Navigated;

    private NavLocation _current = new HomeNav();
    public NavLocation Current { get => _current; private set { if (Set(ref _current, value)) { OnPropertyChanged(nameof(IsFolder)); OnLocationShown(); } } }

    private string _title = "";
    public string Title { get => _title; private set { if (Set(ref _title, value)) OnLocationShown(); } }

    private string _subtitle = "";
    public string Subtitle { get => _subtitle; private set { if (Set(ref _subtitle, value)) OnLocationShown(); } }

    private void OnLocationShown()
    {
        OnPropertyChanged(nameof(Crumbs));
        OnPropertyChanged(nameof(TabIcons));
        OnPropertyChanged(nameof(HasTabIcons));
        OnPropertyChanged(nameof(PlaceIcon));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(IconSource));
        OnPropertyChanged(nameof(ShowTabGlyph));
        LoadTabImage();
    }

    private Avalonia.Media.Imaging.Bitmap? _tabImage;
    private string? _tabImageFor;

    /// <summary>The system's 16 px icon of <see cref="IconSource"/>, on the tab.</summary>
    public Avalonia.Media.Imaging.Bitmap? TabImage
    {
        get => _tabImage;
        private set { if (Set(ref _tabImage, value)) OnPropertyChanged(nameof(ShowTabGlyph)); }
    }

    /// <summary>The glyph on the tab: when it has neither the system's icon nor attribute icons.</summary>
    public bool ShowTabGlyph => TabImage == null && !HasTabIcons;

    private async void LoadTabImage()
    {
        var source = HasTabIcons ? null : IconSource;
        if (source == _tabImageFor) return;
        _tabImageFor = source;
        TabImage = null;
        if (source == null) return;
        try
        {
            var image = await Services.Shell.Thumbnails.GetIconAsync(source, !File.Exists(source), 16);
            if (_tabImageFor == source) TabImage = image;
        }
        catch { /* no icon: the glyph shows */ }
    }

    /// <summary>The place's glyph in Windows' icon font, in front of the address (and on the tab when it has no icon).</summary>
    public string Glyph => Current switch
    {
        FolderNav => "\uE8B7",
        TagNav or WelcomeNav => "\uE8EC",
        ArchiveNav => "\uE7B8",
        SearchNav => "\uE721",
        TrashNav => "\uE74D",
        HomeNav => "\uE80F",
        _ => "\uE7F8",
    };

    /// <summary>What the system's icon on the tab is the icon of: the folder, the archive, Orbit itself, a special folder.</summary>
    public string? IconSource => Current switch
    {
        FolderNav f => f.Path,
        ArchiveNav { Inner.Length: 0 } a => a.Archive,
        TrashNav => OperatingSystem.IsWindows() ? "::{645FF040-5081-101B-9F08-00AA002F954E}" : null,
        WelcomeNav => Environment.ProcessPath,
        HomeNav => OperatingSystem.IsWindows() ? "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}" : null,
        ComputerNav => OperatingSystem.IsWindows() ? "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" : null,
        _ => null,
    };

    public bool HasTabIcons => TabIcons.Count > 0;

    /// <summary>The address as breadcrumbs: each part goes there when clicked (null: it doesn't go anywhere).</summary>
    public IReadOnlyList<Crumb> Crumbs => BuildCrumbs(Current);

    private IReadOnlyList<Crumb> BuildCrumbs(NavLocation location)
    {
        var store = _app.Store;
        switch (location)
        {
            case FolderNav f: return FolderCrumbs(f.Path);
            case ArchiveNav a:
            {
                var list = FolderCrumbs(Path.GetDirectoryName(a.Archive) ?? "").ToList();
                list.Add(new Crumb(Path.GetFileName(a.Archive), a with { Inner = "" }));
                var inner = "";
                foreach (var part in a.Inner.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    inner = inner.Length == 0 ? part : inner + "/" + part;
                    list.Add(new Crumb(part, a with { Inner = inner }));
                }
                return list;
            }
            case TagNav { OrbitId: { } id }: return [new Crumb("Orbits", location), new Crumb(Title, location)];
            case TagNav: return [new Crumb("Attributes", location), new Crumb(Title, location)];
            case SearchNav s: return [new Crumb(OperatingSystem.IsWindows() ? "This PC" : "Computer", new ComputerNav()), new Crumb("Search results", location)];
            case TrashNav: return [new Crumb(Title, location)];
            case WelcomeNav: return [new Crumb("Welcome to Orbit", location)];
            case HomeNav: return [new Crumb("Home", location)];
            default: return [new Crumb(Title, location)];
        }
    }

    private static IReadOnlyList<Crumb> FolderCrumbs(string path)
    {
        var list = new List<Crumb> { new(OperatingSystem.IsWindows() ? "This PC" : "Computer", new ComputerNav()) };
        if (path.Length == 0) return list;
        var root = Path.GetPathRoot(path) ?? "";
        var home = Places.Home.TrimEnd('\\', '/');
        var trimmed = path.Length > root.Length ? path.TrimEnd('\\', '/') : path;
        // Under the home folder: start from it, as Explorer and Finder do, rather than from the drive.
        // (On Windows from the drive, as the first Orbit did.)
        var start = !OperatingSystem.IsWindows() && trimmed.StartsWith(home, StringComparison.OrdinalIgnoreCase) && (trimmed.Length == home.Length || trimmed[home.Length] is '\\' or '/') ? home : root;
        if (start == home) list = [new Crumb(Path.GetFileName(home), new FolderNav(home))];
        else list.Add(new Crumb(OperatingSystem.IsWindows() ? root.TrimEnd('\\') : "/", new FolderNav(root)));
        var current = start;
        foreach (var part in trimmed[start.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            list.Add(new Crumb(part, new FolderNav(current)));
        }
        return list;
    }

    /// <summary>The icons on the tab: the Orbit's, or one per attribute and then one per value in its color (none elsewhere).</summary>
    public IReadOnlyList<TabIcon> TabIcons
    {
        get
        {
            var store = _app.Store;
            switch (Current)
            {
                case TagNav { OrbitId: { } id } when store.GetOrbits().FirstOrDefault(o => o.Id == id) is { } orbit:
                    return [new TabIcon(TagIcons.Find("orbit"), new ImmutableSolidColorBrush(Chips.ParseColor(orbit.Color ?? "#8E4EC6")))];
                case TagNav t:
                    var subtle = AttributeIconBrush;
                    return t.Attributes.Select(store.GetAttribute).OfType<TagAttribute>().Select(a => new TabIcon(TagIcons.Find(a.Icon), subtle))
                        .Concat(_app.Order.Sort(t.Values.Select(store.GetTag).OfType<Tag>())
                            .Select(v => new TabIcon(TagIcons.Find(v.Icon), new ImmutableSolidColorBrush(Chips.ParseColor(v.Color)))))
                        .ToList();
                default:
                    return [];
            }
        }
    }

    /// <summary>Attribute icons are drawn in the secondary text color.</summary>
    private static IBrush AttributeIconBrush =>
        Avalonia.Application.Current is { } app && app.Resources.TryGetResource("OrbitSubtleTextBrush", app.ActualThemeVariant, out var b) && b is IBrush brush
            ? brush : new ImmutableSolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0xA8));

    private static readonly IBrush FolderBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE8, 0xB2, 0x4C));

    /// <summary>The icon in front of the address.</summary>
    public TagIcon? PlaceIcon => Current switch
    {
        FolderNav f when Path.GetPathRoot(f.Path) is { } r && r.Length > 0 && f.Path.TrimEnd('\\', '/').Length <= r.TrimEnd('\\', '/').Length => UiIcons.Drive,
        FolderNav => UiIcons.Folder,
        ArchiveNav => UiIcons.Archive,
        TagNav { OrbitId: not null } => TagIcons.Find("orbit"),
        TagNav => UiIcons.TagOutline,
        SearchNav => UiIcons.Search,
        HomeNav => TagIcons.Find("home"),
        WelcomeNav => TagIcons.Find("orbit"),
        ComputerNav => UiIcons.Computer,
        TrashNav => UiIcons.Trash,
        _ => null,
    };

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private string? _note;
    /// <summary>Something to know about what's listed ("showing the first 2,000", "no value called …").</summary>
    public string? Note { get => _note; private set { if (Set(ref _note, value)) UpdateStatus(); } }

    private string? _error;
    public string? Error { get => _error; private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => Error != null;

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    public bool IsPage => Current is HomeNav or WelcomeNav;
    public bool IsList => !IsPage;
    public bool ShowLocationColumn => Current is TagNav or SearchNav or TrashNav || IsSearchingBelow;
    private bool IsSearchingBelow => Current is FolderNav && SearchText.Trim().Length > 0;

    // ---------- search box ----------

    private string _searchText = "";
    /// <summary>
    /// The search box. In a folder it searches everything below it (Everything or Spotlight); in value views, archives and
    /// the trash it filters what's listed; on the pages and in searches Enter searches the computer.
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            OnPropertyChanged(nameof(ShowLocationColumn));
            switch (Current)
            {
                case FolderNav: _searchDelay.Stop(); _searchDelay.Start(); break;
                case HomeNav or WelcomeNav or SearchNav: break; // Enter
                default: Rebuild(); break;
            }
        }
    }

    public string SearchPlaceholder => Current switch
    {
        FolderNav f => "Search " + (Path.GetFileName(f.Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : f.Path) + "  ·  tag:Work ext:pdf",
        TagNav { OrbitId: not null } => "Filter " + Title + "  ·  team:red  ext:pdf  dm:thisweek",
        TagNav => "Filter  ·  ext:pdf  dm:thisweek  tag:…",
        ArchiveNav a => "Filter " + Path.GetFileName(a.Archive),
        HomeNav => (OperatingSystem.IsWindows() ? "Search this PC" : "Search this Mac") + "  ·  tag:Work ext:pdf",
        TrashNav => (OperatingSystem.IsWindows() ? "Filter the Recycle Bin" : "Filter the Bin") + "  ·  ext:pdf  tag:…",
        _ => OperatingSystem.IsWindows() ? "Search this PC" : "Search this Mac",
    };

    /// <summary>Enter in the search box.</summary>
    public void SubmitSearch()
    {
        var q = SearchText.Trim();
        switch (Current)
        {
            case HomeNav or WelcomeNav or SearchNav when q.Length > 0:
                Navigate(new SearchNav(q));
                break;
            case FolderNav:
                _searchDelay.Stop();
                _ = LoadAsync();
                break;
        }
    }

    // ---------- view: sort, group, icons ----------

    private SortColumn _sort = SortColumn.Name;
    public SortColumn Sort { get => _sort; private set => Set(ref _sort, value); }
    private bool _descending;
    public bool Descending { get => _descending; private set => Set(ref _descending, value); }
    private GroupBy _group = GroupBy.None;
    public GroupBy Group { get => _group; private set => Set(ref _group, value); }
    private long? _groupAttribute;
    public long? GroupAttribute { get => _groupAttribute; private set => Set(ref _groupAttribute, value); }
    private long? _sortAttribute;
    public long? SortAttribute { get => _sortAttribute; private set => Set(ref _sortAttribute, value); }

    private int _iconSize;
    /// <summary>0: details (a row per item); otherwise icons of about this many pixels.</summary>
    public int IconSize
    {
        get => _iconSize;
        private set { if (Set(ref _iconSize, value)) { OnPropertyChanged(nameof(IsDetails)); OnPropertyChanged(nameof(IsIcons)); OnPropertyChanged(nameof(IconCellWidth)); } }
    }
    /// <summary>How wide each item is in the icons view: the icon and room for its name.</summary>
    public double IconCellWidth => Math.Max(96, IconSize + 32);
    public bool IsDetails => IconSize == 0;
    public bool IsIcons => IconSize > 0;

    /// <summary>Sorts by a column; the same column again flips the direction.</summary>
    public void SortBy(SortColumn column, long? attribute = null)
    {
        if (Sort == column && SortAttribute == attribute) Descending = !Descending;
        else
        {
            Sort = column;
            SortAttribute = attribute;
            Descending = column is SortColumn.Modified or SortColumn.Size; // newest and biggest first, like Explorer
        }
        SaveView();
        Rebuild();
    }

    public void GroupItemsBy(GroupBy group, long? attribute = null)
    {
        Group = group;
        GroupAttribute = group == GroupBy.Attribute ? attribute : null;
        _collapsed.Clear();
        SaveView();
        Rebuild();
    }

    public void SetIconSize(int size)
    {
        IconSize = Math.Clamp(size, 0, 256);
        SaveView();
    }

    public void ToggleGroup(GroupHeader header)
    {
        if (!_collapsed.Remove(header.Name)) _collapsed.Add(header.Name);
        Rebuild();
    }

    /// <summary>Key the view is remembered under, as the earlier Windows-only Orbit stored it, so saved views carry over.</summary>
    private string? ViewKey => Current switch
    {
        FolderNav f => "f:" + f.Path.TrimEnd('\\', '/').ToLowerInvariant(),
        TagNav { OrbitId: { } orbit } => "o:" + orbit,
        TagNav t => t.Serialize(),
        ArchiveNav a => "a:" + a.Archive.ToLowerInvariant(),
        ComputerNav => "home",
        TrashNav => "recyclebin",
        _ => null,
    };

    private void LoadView()
    {
        var s = _app.Settings;
        var v = (ViewKey is { } key ? s.FolderViews.GetValueOrDefault(key) : null) ?? s.DefaultView;
        Sort = v?.Sort ?? SortColumn.Name;
        Descending = v?.Descending ?? false;
        Group = v?.Group ?? GroupBy.None;
        GroupAttribute = v?.GroupAttribute ?? v?.GroupAttributes?.FirstOrDefault();
        if (Group == GroupBy.Attribute && GroupAttribute == null) Group = GroupBy.None;
        SortAttribute = v?.SortAttribute;
        IconSize = v?.IconSize ?? s.IconSize;
        _collapsed.Clear();
    }

    private void SaveView()
    {
        if (ViewKey is not { } key) return;
        _app.Settings.FolderViews[key] = new FolderView(IconSize, Sort, Descending, null, false, Group, GroupAttribute, SortAttribute,
            GroupAttribute is { } g ? [g] : []);
        _app.Settings.Save();
    }

    // ---------- navigation ----------

    public void Navigate(NavLocation location, bool record = true)
    {
        if (record && !Current.Equals(location) && _loadCts != null) // _loadCts: not the first navigation
        {
            _back.Push(Current);
            _forward.Clear();
        }
        Current = location;
        _searchText = location is SearchNav s ? s.Query : "";
        _searchDelay.Stop();
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(IsPage));
        OnPropertyChanged(nameof(IsList));
        OnPropertyChanged(nameof(ShowLocationColumn));
        LoadView();
        Watch(location as FolderNav);
        BackCommand.Refresh();
        ForwardCommand.Refresh();
        UpCommand.Refresh();
        _all = [];
        Rebuild();
        _ = LoadAsync();
        Navigated?.Invoke();
    }

    /// <summary>Opens a row: folders and archives show their contents; files open in their app.</summary>
    public void Open(ItemRow row, bool newTab = false)
    {
        if (row.Trashed != null) return; // restore it first
        if (!row.IsDirectory && row.InArchive == null && Services.Archives.ArchiveService.OpensOnDoubleClick(row.Path))
        {
            Navigate(new ArchiveNav(row.Path, ""));
            return;
        }
        if (row.InArchive != null && !row.IsDirectory)
        {
            _ = OpenFromArchiveAsync(row);
            return;
        }
        if (row.IsDirectory)
        {
            if (Current is ArchiveNav a) Navigate(a with { Inner = InnerOf(a, row.Path) });
            else Navigate(new FolderNav(row.Path));
            return;
        }
        Services.Platform.SystemShell.Open(row.Path);
        Services.Platform.RecentFiles.Add(row.Path);
    }

    /// <summary>A file inside an archive opens from a temporary copy.</summary>
    private async Task OpenFromArchiveAsync(ItemRow row)
    {
        try
        {
            var a = row.InArchive!;
            var inner = Services.Archives.ArchiveService.InnerOf(a, row.Path);
            var folder = await _app.ArchiveOps.ExtractToTempAsync(a, [inner], CancellationToken.None);
            Services.Platform.SystemShell.Open(Path.Combine(folder, row.Name));
        }
        catch (Services.Archives.ArchiveException ex) { Error = ex.Message; }
    }

    private static string InnerOf(ArchiveNav a, string itemPath) =>
        itemPath.Length > a.Archive.Length + 1 ? itemPath[(a.Archive.Length + 1)..].Replace('\\', '/') : "";

    private void GoBack()
    {
        if (_back.Count == 0) return;
        _forward.Push(Current);
        Navigate(_back.Pop(), record: false);
    }

    private void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Push(Current);
        Navigate(_forward.Pop(), record: false);
    }

    private void GoUp()
    {
        if (Parent(Current) is { } up) Navigate(up);
    }

    /// <summary>Where Up goes: the folder a folder is in (a drive goes to This computer), an archive's folder, a value's attribute.</summary>
    private NavLocation? Parent(NavLocation location) => location switch
    {
        FolderNav f => Directory.GetParent(f.Path.Length > 1 ? f.Path.TrimEnd('\\', '/') : f.Path) is { } p ? new FolderNav(p.FullName) : new ComputerNav(),
        ArchiveNav { Inner: "" } a => Path.GetDirectoryName(a.Archive) is { } d ? new FolderNav(d) : null,
        ArchiveNav a => a with { Inner = a.Inner.Contains('/') ? a.Inner[..a.Inner.LastIndexOf('/')] : "" },
        TagNav { Values: [var v], Attributes: [], OrbitId: null } when _app.Store.GetTag(v)?.AttributeId is { } attr => new TagNav([], [attr], TagMatch.All, []),
        TagNav or SearchNav => new HomeNav(),
        _ => null,
    };

    // ---------- loading ----------

    /// <summary>Loads what <see cref="Current"/> shows, off the UI thread, keeping the rows that are still there (and so the selection).</summary>
    public async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var location = Current;
        var search = SearchText.Trim();
        (Title, Subtitle) = Describe(location);
        if (location is HomeNav or WelcomeNav)
        {
            IsLoading = false;
            Error = null;
            return;
        }
        IsLoading = true;
        try
        {
            var (rows, note) = await Task.Run(() => Fetch(location, search, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            Error = null;
            Merge(rows);
            Note = note;
            Rebuild();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                       or PlatformNotSupportedException or Services.Archives.ArchiveException)
        {
            if (cts.IsCancellationRequested) return;
            Error = ex switch
            {
                UnauthorizedAccessException => "Orbit isn't allowed to open this folder.",
                DirectoryNotFoundException => "This folder doesn't exist anymore.",
                _ => ex.Message,
            };
            Note = null;
            _all = [];
            Rebuild();
        }
        finally
        {
            if (_loadCts == cts) IsLoading = false;
        }
    }

    private (List<ItemRow> Rows, string? Note) Fetch(NavLocation location, string search, CancellationToken ct)
    {
        var store = _app.Store;
        switch (location)
        {
            case FolderNav f when search.Length > 0:
                try { return Search(SearchFilter.Parse(search, store), f.Path, ct); }
                catch (InvalidOperationException ex)
                {
                    // No search engine: filter what's in the folder instead, and say why it doesn't look deeper.
                    return (List(f.Path, ct).Where(SearchFilter.Parse(search, store).Matches).ToList(),
                        $"only this folder: {ex.Message.TrimEnd('.')}");
                }
            case FolderNav f:
                return (List(f.Path, ct), null);
            case TagNav t:
            {
                var groups = t.Groups(store);
                if (groups.Count == 0 && t.Exclude.Length == 0) return ([], null);
                var rows = new List<ItemRow>();
                var missing = 0;
                foreach (var r in store.QueryGroups(groups, t.Match, t.Exclude))
                {
                    ct.ThrowIfCancellationRequested();
                    if (r.Missing || r.Entry == null) { missing++; continue; }
                    if (TagStore.IsInRecycleBin(r.LastKnownPath)) continue;
                    rows.Add(Row(r.Entry, r.TagIds));
                }
                return (rows, missing > 0 ? $"{missing} item{(missing == 1 ? "" : "s")} with these values not found (deleted, or on a drive that isn't connected)" : null);
            }
            case SearchNav s:
                return Search(SearchFilter.Parse(s.Query, store), null, ct);
            case ArchiveNav a:
            {
                var all = Services.Archives.ArchiveService.ListAsync(a.Archive, ct).GetAwaiter().GetResult();
                return (Services.Archives.ArchiveService.Children(all, a.Inner).Select(e => new ItemRow(
                    new FileEntry(Services.Archives.ArchiveService.ItemPath(a.Archive, e.Path), e.Name, e.IsFolder, e.IsFolder ? -1 : e.Size,
                        e.Modified, e.Modified, e.IsFolder ? FileAttributes.Directory : FileAttributes.Normal, default), [], e.IsFolder) { InArchive = a.Archive }).ToList(), null);
            }
            case TrashNav:
                return (Services.Files.Trash.List().Select(t => new ItemRow(
                    new FileEntry(t.Path, t.Name, t.IsDirectory, t.IsDirectory ? -1 : t.Size, t.Deleted ?? default, t.Deleted ?? default,
                        t.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, default), [], t.IsDirectory)
                    { Trashed = t, ShownLocation = t.OriginalPath is { } o ? Path.GetDirectoryName(o) ?? "" : "" }).ToList(), null);
            case ComputerNav:
                return (Places.Drives().Select(d => FileIdentity.GetEntry(d.Path) is { } e ? Row(e with { Name = d.Name }, []) : null).OfType<ItemRow>().ToList(), null);
            default:
                return ([], null);
        }
    }

    private List<ItemRow> List(string folder, CancellationToken ct)
    {
        var showHidden = _app.Settings.ShowHidden;
        var entries = FileIdentity.ListDirectory(folder);
        ct.ThrowIfCancellationRequested();
        var rows = new List<ItemRow>(entries.Count);
        foreach (var e in entries)
        {
            if (!showHidden && (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            rows.Add(Row(e, _app.Store.GetTagIds(e)));
        }
        return rows;
    }

    /// <summary>
    /// Searches with Everything or Spotlight, combined with values: value terms are taken out and checked on the results.
    /// With value terms the tag database is asked directly, which finds every match.
    /// </summary>
    private (List<ItemRow>, string?) Search(SearchFilter filter, string? folder, CancellationToken ct)
    {
        var store = _app.Store;
        if (filter.UnknownTags.Count > 0)
            return ([], "no value called " + string.Join(", ", filter.UnknownTags.Select(t => $"\"{t}\"")));
        var scope = folder == null ? null : folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (filter.Tags.Count > 0)
        {
            var rows = new List<ItemRow>();
            foreach (var r in store.QueryGroups(filter.Tags, TagMatch.All, filter.NotTags.ToArray()))
            {
                ct.ThrowIfCancellationRequested();
                if (r.Entry == null || TagStore.IsInRecycleBin(r.Entry.FullPath)) continue;
                if (scope != null && !r.Entry.FullPath.StartsWith(scope, StringComparison.OrdinalIgnoreCase)) continue;
                var row = Row(r.Entry, r.TagIds);
                if (filter.Matches(row)) rows.Add(row);
            }
            return (rows, null);
        }
        if (filter.EngineQuery.Trim().Length == 0 && scope == null) return ([], "type what to search for");
        // content: makes the engine read files. With nothing else to go on it would read every file on the computer.
        if (filter.Contents.Count > 0 && scope == null && filter.Words.Count == 0 && filter.Extensions.Count == 0 && filter.MinSize == null
            && filter.MaxSize == null && filter.From == null && filter.To == null)
            return ([], "searching inside files needs a folder, or something to narrow it, like ext:txt or dm:thisyear");

        var engine = _app.Search();
        var query = engine.Name == "Everything"
            ? (scope == null ? "" : $"\"{scope}\" ") + filter.EngineQuery + " !\"\\$Recycle.Bin\\\""
            : (scope == null ? "" : $"under:\"{scope.TrimEnd('/')}\" ") + filter.EngineQuery;
        var result = engine.SearchAsync(query.Trim(), MaxSearchResults, ct).GetAwaiter().GetResult();
        var list = new List<ItemRow>(result.Items.Count);
        foreach (var e in result.Items)
        {
            ct.ThrowIfCancellationRequested();
            if (TagStore.IsInRecycleBin(e.FullPath)) continue;
            var row = Row(e, store.GetTagIds(e));
            // The engine did the words and content:; check what it may not understand (sizes and dates on macOS, values).
            if (filter.Matches(row, contents: false)) list.Add(row);
        }
        return (list, result.TotalCount > result.Items.Count ? $"showing the first {MaxSearchResults:N0} of {result.TotalCount:N0} matches" : null);
    }

    private ItemRow Row(FileEntry e, long[] tagIds) => new(e, Chips.For(tagIds, _app.Store, _app.Order), e.IsDirectory);

    /// <summary>Keeps the row objects of items still there, so the selection and scroll position survive a reload.</summary>
    private void Merge(List<ItemRow> fresh)
    {
        var old = new Dictionary<string, ItemRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _all) old.TryAdd(r.Path, r);
        _all = fresh.Select(n => old.TryGetValue(n.Path, out var o) && o.Entry == n.Entry ? Keep(o, n) : n).ToList();

        static ItemRow Keep(ItemRow o, ItemRow n)
        {
            if (!o.Chips.Select(c => c.Id).SequenceEqual(n.Chips.Select(c => c.Id))) o.Chips = n.Chips;
            return o;
        }
    }

    // ---------- the list: filter, sort, group ----------

    /// <summary>Rebuilds <see cref="Items"/> from what's loaded: filtered (in value views), sorted and grouped.</summary>
    private void Rebuild()
    {
        IEnumerable<ItemRow> q = _all;
        string? filterNote = null;
        if (Current is not (FolderNav or SearchNav) && SearchText.Trim().Length > 0)
        {
            var f = SearchFilter.Parse(SearchText, _app.Store);
            q = q.Where(f.Matches);
            if (f.UnknownTags.Count > 0) filterNote = "no value called " + string.Join(", ", f.UnknownTags.Select(t => $"\"{t}\""));
        }
        var sorted = Sorted(q).ToList();
        Rows = sorted;

        var items = new List<object>(sorted.Count + 16);
        if (Group == GroupBy.None) items.AddRange(sorted);
        else
        {
            var groups = new Dictionary<string, (int Order, List<ItemRow> Rows)>();
            var valueOf = new Dictionary<string, long>();
            foreach (var r in sorted)
                foreach (var (order, name, value) in Grouping.KeysOf(r, Group, GroupAttribute, _app.Store, _app.Order).DistinctBy(k => k.Name))
                {
                    if (!groups.TryGetValue(name, out var g)) groups[name] = g = (order, []);
                    if (value is { } v) valueOf[name] = v;
                    g.Rows.Add(r);
                }
            foreach (var (name, g) in groups.OrderBy(g => g.Value.Order).ThenBy(g => g.Key, NaturalComparer.Instance))
            {
                var collapsed = _collapsed.Contains(name);
                var tag = valueOf.TryGetValue(name, out var vid) ? _app.Store.GetTag(vid) : null;
                items.Add(new GroupHeader(name.Length == 0 ? "Other" : name, g.Rows.Count, collapsed)
                {
                    Icon = tag == null ? null : tag.AttributeId is { } a && _app.Store.GetAttribute(a) is { } attr ? TagIcons.Find(attr.Icon) : TagIcons.Find(tag.Icon),
                    Brush = tag == null ? null : new ImmutableSolidColorBrush(Chips.ParseColor(tag.Color)),
                });
                if (!collapsed) items.AddRange(g.Rows);
            }
        }
        if (!items.SequenceEqual(Items))
        {
            Rebuilding?.Invoke();
            Items.Clear();
            foreach (var i in items) Items.Add(i);
            Rebuilt?.Invoke();
        }
        _filterNote = filterNote;
        UpdateStatus();
    }

    private string? _filterNote;

    private IEnumerable<ItemRow> Sorted(IEnumerable<ItemRow> rows)
    {
        var store = _app.Store;
        var order = _app.Order;
        var desc = Descending;
        // Folders first, except where the column itself says what matters most.
        // (By attributes, items with values come first, files or not; empty cells go last either way.)
        IOrderedEnumerable<ItemRow> q = Sort is SortColumn.Tags or SortColumn.Attribute
            ? rows.OrderBy(_ => 0)
            : rows.OrderBy(r => r.IsDirectory ? 0 : 1);
        if (Sort == SortColumn.Tags) q = q.ThenBy(r => r.Chips.Count == 0);
        if (Sort == SortColumn.Attribute && SortAttribute is { } sa) q = q.ThenBy(r => !r.Chips.Any(c => c.AttributeId == sa));
        q = Sort switch
        {
            SortColumn.Modified => By(q, r => r.Entry.Modified, desc),
            SortColumn.Size => By(q, r => r.IsDirectory ? -1 : r.Entry.Size, desc),
            SortColumn.Type => By(q, r => r.Kind, desc, StringComparer.CurrentCultureIgnoreCase),
            SortColumn.Location => By(q, r => r.Location, desc, NaturalComparer.Instance),
            SortColumn.Tags => By(q, r => r.Chips.Count == 0 ? int.MaxValue : order.ValueRank(r.Chips[0].Id), desc),
            SortColumn.Attribute when SortAttribute is { } a => By(q, r => r.Chips.Where(c => store.GetTag(c.Id)?.AttributeId == a)
                .Select(c => order.ValueRank(c.Id)).DefaultIfEmpty(int.MaxValue).Min(), desc),
            _ => q,
        };
        return Sort == SortColumn.Name ? By(q, r => r.Name, desc, NaturalComparer.Instance) : q.ThenBy(r => r.Name, NaturalComparer.Instance);

        static IOrderedEnumerable<ItemRow> By<T>(IOrderedEnumerable<ItemRow> q, Func<ItemRow, T> key, bool desc, IComparer<T>? cmp = null) =>
            desc ? q.ThenByDescending(key, cmp) : q.ThenBy(key, cmp);
    }

    // ---------- status ----------

    private int _selectedCount;
    private long _selectedSize;

    /// <summary>The view tells the tab what's selected, for the status bar.</summary>
    public void SetSelection(IReadOnlyList<ItemRow> selected)
    {
        var had = (_selectedCount > 0, _selectedCount == 1);
        _selectedCount = selected.Count;
        if (had != (_selectedCount > 0, _selectedCount == 1))
        {
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasOneSelected));
        }
        _selectedSize = selected.Where(r => !r.IsDirectory && r.Entry.Size > 0).Sum(r => r.Entry.Size);
        UpdateStatus();
    }

    /// <summary>Something is selected (the command bar's cut, copy, delete), or exactly one item (rename).</summary>
    public bool HasSelection => _selectedCount > 0;
    public bool HasOneSelected => _selectedCount == 1;

    /// <summary>Lists a real folder: new folder and paste work here.</summary>
    public bool IsFolder => Current is FolderNav;

    private void UpdateStatus()
    {
        var n = Rows.Count;
        var parts = new List<string>();
        if (IsPage) { Status = ""; return; }
        parts.Add(n == 0 ? (IsLoading ? "Loading…" : SearchText.Trim().Length > 0 ? "Nothing found" : "Empty") : $"{n:N0} item{(n == 1 ? "" : "s")}");
        if (n > 0 && n < _all.Count) parts[0] += $" (of {_all.Count:N0})";
        if (_selectedCount > 0)
            parts.Add($"{_selectedCount:N0} selected" + (_selectedSize > 0 ? $" ({ItemRow.FormatSize(_selectedSize)})" : ""));
        if ((_filterNote ?? Note) is { } note) parts.Add(note);
        Status = string.Join("  ·  ", parts);
    }

    // ---------- titles ----------

    public (string Title, string Subtitle) Describe(NavLocation location)
    {
        var store = _app.Store;
        switch (location)
        {
            case FolderNav f:
                var name = Path.GetFileName(f.Path.Length > 1 ? f.Path.TrimEnd('\\', '/') : f.Path);
                return (string.IsNullOrEmpty(name) ? f.Path : name, f.Path);
            case TagNav { OrbitId: { } id } t when store.GetOrbits().FirstOrDefault(o => o.Id == id) is { } orbit:
                return (orbit.Name, "Orbit · " + DescribeTags(t));
            case TagNav t:
                var d = DescribeTags(t);
                return (d, t.Values.Length + t.Attributes.Length == 1
                    ? (t.Attributes.Length == 1 ? "Any value of this attribute" : "Everything with this value")
                    : t.Match == TagMatch.All ? "Items with all of these" : "Items with any of these");
            case SearchNav s: return ("Search: " + s.Query, "This computer");
            case HomeNav: return ("Home", "");
            case WelcomeNav: return ("Welcome", "");
            case ComputerNav: return ("This computer", "Drives and volumes");
            case TrashNav: return (OperatingSystem.IsMacOS() ? "Trash" : "Recycle Bin", "What you deleted");
            case ArchiveNav a: return (a.Inner.Length == 0 ? Path.GetFileName(a.Archive) : a.Inner[(a.Inner.LastIndexOf('/') + 1)..], a.Archive + (a.Inner.Length > 0 ? " › " + a.Inner.Replace("/", " › ") : ""));
            default: return ("", "");
        }
    }

    private string DescribeTags(TagNav t)
    {
        var store = _app.Store;
        var parts = t.Values.Select(id => store.GetTag(id)?.FullName).OfType<string>()
            .Concat(t.Attributes.Select(id => store.GetAttribute(id)?.Name).OfType<string>()).ToList();
        var shown = parts.Count == 0 ? "Nothing selected" : string.Join(t.Match == TagMatch.All ? " + " : " or ", parts);
        if (t.Exclude.Length > 0) shown += " − " + string.Join(", ", t.Exclude.Select(id => store.GetTag(id)?.FullName).OfType<string>());
        return shown;
    }

    // ---------- changes ----------

    private void OnTagsChanged()
    {
        if (Current is TagNav t)
        {
            if (t.Values.Concat(t.Exclude).Any(id => _app.Store.GetTag(id) == null) || t.Attributes.Any(id => _app.Store.GetAttribute(id) == null))
            {
                Navigate(new HomeNav());
                return;
            }
        }
        // Chips now; in views chosen by values, which items belong may have changed too.
        foreach (var r in _all) r.Chips = Chips.For(_app.Store.GetTagIds(r.Path), _app.Store, _app.Order);
        if (Current is TagNav || (Current is SearchNav or FolderNav && SearchText.Trim().Length > 0)) ScheduleReload();
        else if (Group is GroupBy.Tags or GroupBy.Attribute || Sort is SortColumn.Tags or SortColumn.Attribute) Rebuild();
        (Title, Subtitle) = Describe(Current);
    }

    private void OnOrbitsChanged()
    {
        if (Current is TagNav { OrbitId: { } id })
        {
            var orbit = _app.Store.GetOrbits().FirstOrDefault(o => o.Id == id);
            if (orbit == null) Navigate(new HomeNav());
            else if (NavLocation.ParseTags(orbit.View) is { } t && !(t with { OrbitId = id }).Equals(Current))
            {
                Current = t with { OrbitId = id };
                _ = LoadAsync();
            }
            else (Title, Subtitle) = Describe(Current);
        }
    }

    private void OnFoldersChanged(IReadOnlyCollection<string> folders)
    {
        if (Current is FolderNav f && folders.Contains(f.Path.Length > 1 ? f.Path.TrimEnd('\\', '/') : f.Path)) ScheduleReload();
        else if (Current is not (FolderNav or HomeNav or WelcomeNav)) ScheduleReload();
    }

    private void ScheduleReload()
    {
        _reloadDelay.Stop();
        _reloadDelay.Start();
    }

    /// <summary>Follows changes other programs make in the folder shown.</summary>
    private void Watch(FolderNav? folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (folder == null || !Directory.Exists(folder.Path)) return;
        try
        {
            var w = new FileSystemWatcher(folder.Path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(ScheduleReload);
            w.Created += changed;
            w.Deleted += changed;
            w.Changed += changed;
            w.Renamed += (_, _) => Dispatcher.UIThread.Post(ScheduleReload);
            w.Error += (_, _) => Dispatcher.UIThread.Post(ScheduleReload);
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Some network and virtual folders can't be watched: F5 still works.
        }
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _watcher?.Dispose();
        _searchDelay.Stop();
        _reloadDelay.Stop();
        _app.TagsChanged -= OnTagsChanged;
        _app.FoldersChanged -= OnFoldersChanged;
        _app.OrbitsChanged -= OnOrbitsChanged;
    }
}
