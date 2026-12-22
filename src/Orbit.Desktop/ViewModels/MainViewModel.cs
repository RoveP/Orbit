using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>The window: the sidebar (Orbits, attributes and their values, locations) and the list of what's selected in it.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _app;
    private readonly TagStore _store;
    private readonly TagOrder _order;
    private readonly Stack<NavLocation> _back = new(), _forward = new();
    private List<ItemRow> _all = [];
    private int _loadVersion;

    public MainViewModel(AppServices app)
    {
        _app = app;
        _store = app.Store;
        _order = app.Order;
        BackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        ForwardCommand = new RelayCommand(GoForward, () => _forward.Count > 0);
        UpCommand = new RelayCommand(GoUp, () => Current is FolderNav f && Directory.GetParent(f.Path) != null);
        RefreshCommand = new RelayCommand(() => { BuildSidebar(); _ = LoadAsync(); });
        NavigateCommand = new RelayCommand(p => { if (p is SidebarEntry e) Navigate(e.Target); });
        ToggleCommand = new RelayCommand(p => { if (p is AttributeEntry a) a.IsExpanded = !a.IsExpanded; });
        BuildSidebar();
    }

    public ObservableCollection<SidebarEntry> Orbits { get; } = [];
    public ObservableCollection<AttributeEntry> Attributes { get; } = [];
    public ObservableCollection<SidebarEntry> Folders { get; } = [];
    public ObservableCollection<SidebarEntry> Drives { get; } = [];
    public ObservableCollection<ItemRow> Items { get; } = [];

    public RelayCommand BackCommand { get; }
    public RelayCommand ForwardCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand ToggleCommand { get; }

    private NavLocation? _current;
    public NavLocation? Current { get => _current; private set => Set(ref _current, value); }

    private string _title = "";
    public string Title { get => _title; private set => Set(ref _title, value); }

    private string _subtitle = "";
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private string? _error;
    public string? Error { get => _error; private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => Error != null;

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    private string _filter = "";
    /// <summary>Words the names must contain, all of them.</summary>
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) ApplyFilter(); } }

    /// <summary>Where a new window starts: the home folder.</summary>
    public NavLocation StartLocation() => new FolderNav(Places.Home);

    public void Navigate(NavLocation location, bool record = true)
    {
        if (record && Current != null && !Current.Equals(location))
        {
            _back.Push(Current);
            _forward.Clear();
        }
        Current = location;
        _filter = "";
        OnPropertyChanged(nameof(Filter));
        UpdateCurrentEntry();
        RefreshCommands();
        _ = LoadAsync();
    }

    /// <summary>Opens a row: a folder shows its contents, a file opens in its app.</summary>
    public void Open(ItemRow row)
    {
        if (row.IsDirectory) Navigate(new FolderNav(row.Path));
        else Places.Open(row.Path);
    }

    private void GoBack()
    {
        if (_back.Count == 0) return;
        if (Current != null) _forward.Push(Current);
        Navigate(_back.Pop(), record: false);
    }

    private void GoForward()
    {
        if (_forward.Count == 0) return;
        if (Current != null) _back.Push(Current);
        Navigate(_forward.Pop(), record: false);
    }

    private void GoUp()
    {
        if (Current is FolderNav f && Directory.GetParent(f.Path.Length > 1 ? f.Path.TrimEnd('\\', '/') : f.Path) is { } parent)
            Navigate(new FolderNav(parent.FullName));
    }

    private void RefreshCommands()
    {
        BackCommand.Refresh();
        ForwardCommand.Refresh();
        UpCommand.Refresh();
    }

    // ---------- loading ----------

    /// <summary>Loads what <see cref="Current"/> shows, off the UI thread. A newer navigation wins over a load still running.</summary>
    public async Task LoadAsync()
    {
        if (Current is not { } location) return;
        var version = ++_loadVersion;
        IsLoading = true;
        Error = null;
        (Title, Subtitle) = Describe(location);
        try
        {
            var rows = await Task.Run(() => Load(location));
            if (version != _loadVersion) return;
            _all = rows;
            ApplyFilter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (version != _loadVersion) return;
            _all = [];
            ApplyFilter();
            Error = ex is UnauthorizedAccessException ? "Orbit isn't allowed to open this folder." : ex.Message;
        }
        finally
        {
            if (version == _loadVersion) IsLoading = false;
        }
    }

    private List<ItemRow> Load(NavLocation location)
    {
        IEnumerable<(FileEntry Entry, long[] Tags)> found = location switch
        {
            FolderNav f => FileIdentity.ListDirectory(f.Path)
                .Where(e => (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(e => (e, _store.GetTagIds(e))),
            TagNav t => _store.QueryGroups(t.Groups(_store), t.Match, t.Exclude)
                .Where(i => !i.Missing && i.Entry != null && !TagStore.IsInRecycleBin(i.LastKnownPath))
                .Select(i => (i.Entry!, i.TagIds)),
            _ => [],
        };
        return found
            .OrderBy(x => x.Entry.IsDirectory ? 0 : 1)
            .ThenBy(x => x.Entry.Name, NaturalComparer.Instance)
            .Select(x => new ItemRow(x.Entry, Chips(x.Tags), x.Entry.IsDirectory))
            .ToList();
    }

    private List<TagChip> Chips(long[] tagIds)
    {
        if (tagIds.Length == 0) return [];
        var tags = tagIds.Select(_store.GetTag).OfType<Tag>();
        return _order.Sort(tags).Select(t =>
        {
            var color = ParseColor(t.Color);
            var icon = t.AttributeId is { } a && _store.GetAttribute(a) is { } attr ? TagIcons.Find(attr.Icon) : TagIcons.Find(t.Icon);
            return new TagChip(t.Id, t.Name, t.FullName, icon, ChipText(color), new ImmutableSolidColorBrush(color, 0.16));
        }).ToList();
    }

    private void ApplyFilter()
    {
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = words.Length == 0 ? _all : _all.Where(r => words.All(w => r.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        Items.Clear();
        foreach (var r in shown) Items.Add(r);
        var folders = shown.Count(r => r.IsDirectory);
        Status = shown.Count == 0 ? (words.Length > 0 ? "Nothing matches the filter" : "Empty")
            : $"{shown.Count} item{(shown.Count == 1 ? "" : "s")}" + (folders > 0 && folders < shown.Count ? $" · {folders} folder{(folders == 1 ? "" : "s")}" : "")
              + (shown.Count < _all.Count ? $" (of {_all.Count})" : "");
    }

    private (string Title, string Subtitle) Describe(NavLocation location)
    {
        switch (location)
        {
            case FolderNav f:
                var name = Path.GetFileName(f.Path.Length > 1 ? f.Path.TrimEnd('\\', '/') : f.Path);
                return (string.IsNullOrEmpty(name) ? f.Path : name, f.Path);
            case TagNav { OrbitId: { } id } when _store.GetOrbits().FirstOrDefault(o => o.Id == id) is { } orbit:
                return (orbit.Name, "Orbit · " + DescribeTags((TagNav)location));
            case TagNav t:
                var d = DescribeTags(t);
                return (d, t.Values.Length + t.Attributes.Length == 1 ? (t.Attributes.Length == 1 ? "Any value of this attribute" : "Everything with this value") : t.Match == TagMatch.All ? "Items with all of these" : "Items with any of these");
            default:
                return ("", "");
        }
    }

    private string DescribeTags(TagNav t)
    {
        var parts = t.Values.Select(id => _store.GetTag(id)?.FullName).OfType<string>()
            .Concat(t.Attributes.Select(id => _store.GetAttribute(id)?.Name).OfType<string>()).ToList();
        return parts.Count == 0 ? "Nothing selected" : string.Join(t.Match == TagMatch.All ? " + " : " or ", parts);
    }

    // ---------- sidebar ----------

    /// <summary>Builds the sidebar from the tag database. Attributes folded away stay folded.</summary>
    public void BuildSidebar()
    {
        var folded = Attributes.Where(a => !a.IsExpanded).Select(a => a.AttributeId).ToHashSet();

        Orbits.Clear();
        foreach (var o in _store.GetOrbits())
            if (NavLocation.ParseTags(o.View) is { } t)
                Orbits.Add(new SidebarEntry(o.Name, TagIcons.Find("orbit"), new ImmutableSolidColorBrush(ParseColor(o.Color ?? "#8B5CF6")), t with { OrbitId = o.Id }) { OrbitId = o.Id });

        Attributes.Clear();
        var subtle = new ImmutableSolidColorBrush(Color.FromRgb(0x8C, 0x8C, 0x98));
        foreach (var a in _order.Sort(_store.GetAttributes()))
        {
            var icon = TagIcons.Find(a.Icon);
            var values = _order.Sort(_store.GetValues(a.Id)).Select(v =>
                new SidebarEntry(v.Name, icon, new ImmutableSolidColorBrush(ParseColor(v.Color)), new TagNav([v.Id], [], TagMatch.All, []),
                    v.Count > 0 ? v.Count.ToString() : null) { ToolTip = v.FullName, ValueId = v.Id, AttributeId = a.Id });
            Attributes.Add(new AttributeEntry(a.Name, icon, subtle, new TagNav([], [a.Id], TagMatch.All, []), values)
            {
                AttributeId = a.Id,
                IsExpanded = !folded.Contains(a.Id),
            });
        }

        Folders.Clear();
        foreach (var p in Places.Folders()) Folders.Add(new SidebarEntry(p.Name, UiIcons.For(p.Icon), subtle, new FolderNav(p.Path)) { ToolTip = p.Path });
        Drives.Clear();
        foreach (var p in Places.Drives()) Drives.Add(new SidebarEntry(p.Name, UiIcons.For(p.Icon), subtle, new FolderNav(p.Path)) { ToolTip = p.Path });
        UpdateCurrentEntry();
    }

    // ---------- tagging ----------

    /// <summary>Attributes in sidebar order, each with its values in order: what the Attributes menu lists.</summary>
    public IReadOnlyList<(TagAttribute Attribute, IReadOnlyList<Tag> Values)> AttributesWithValues() =>
        _order.Sort(_store.GetAttributes()).Select(a => (a, (IReadOnlyList<Tag>)_order.Sort(_store.GetValues(a.Id)).ToList())).ToList();

    public TagStore Store => _store;

    /// <summary>Whether the items have a value: true when all of them do, false when none do, null when some do.</summary>
    public bool? ValueState(IReadOnlyList<ItemRow> rows, long valueId)
    {
        if (rows.Count == 0) return false;
        var n = rows.Count(r => r.Chips.Any(c => c.Id == valueId));
        return n == 0 ? false : n == rows.Count ? true : null;
    }

    /// <summary>Gives the items a value, or takes it away from them.</summary>
    public void SetValue(IReadOnlyList<ItemRow> rows, long valueId, bool on)
    {
        if (rows.Count == 0) return;
        var paths = rows.Select(r => r.Path).ToList();
        if (on) _store.AddTag(paths, valueId);
        else _store.RemoveTag(paths, valueId);
        TagsChanged(rows);
    }

    /// <summary>
    /// Creates a value from what was typed ("Team: Red" goes in Team, created if needed; "Urgent" goes in Tags), or of
    /// <paramref name="attributeId"/> when given, and gives it to the items. Returns it. Throws with a message for the user.
    /// </summary>
    public Tag NewValue(string text, string? color, long? attributeId, IReadOnlyList<ItemRow> rows)
    {
        var tag = attributeId is { } a ? _store.CreateValue(a, text, color) : _store.CreateTag(text, color);
        if (rows.Count > 0) _store.AddTag(rows.Select(r => r.Path), tag.Id);
        TagsChanged(rows.Count > 0 ? rows : null);
        return tag;
    }

    public void RenameValue(long id, string name) { _store.RenameTag(id, name); TagsChanged(); }
    public void RecolorValue(long id, string color) { _store.SetTagColor(id, color); TagsChanged(); }
    public void DeleteValue(long id) { _store.DeleteTag(id); TagsChanged(); }
    public TagAttribute NewAttribute(string name) { var a = _store.CreateAttribute(name); TagsChanged(); return a; }
    public void RenameAttribute(long id, string name) { _store.RenameAttribute(id, name); TagsChanged(); }
    public void DeleteAttribute(long id) { _store.DeleteAttribute(id); TagsChanged(); }

    /// <summary>How many items have a value or any value of an attribute: for "Delete Red? 12 items have it".</summary>
    public int CountWith(long? valueId, long? attributeId) => valueId is { } v ? _store.GetTag(v)?.Count ?? 0
        : attributeId is { } a ? _store.QueryGroups([_store.GetValues(a).Select(t => t.Id).ToList()], TagMatch.All).Count : 0;

    /// <summary>
    /// After values changed: the sidebar (counts, names, colors), the chips of <paramref name="rows"/> (null: every row), and,
    /// in a view of values, the list itself; a view of a value that's gone goes home.
    /// </summary>
    private void TagsChanged(IReadOnlyList<ItemRow>? rows = null)
    {
        BuildSidebar();
        if (Current is TagNav t)
        {
            if (t.Values.Any(id => _store.GetTag(id) == null) || t.Attributes.Any(id => _store.GetAttribute(id) == null))
            {
                Navigate(StartLocation());
                return;
            }
            if (t.OrbitId == null) (Title, Subtitle) = Describe(t);
        }
        foreach (var r in rows ?? _all) r.Chips = Chips(_store.GetTagIds(r.Path));
    }

    private IEnumerable<SidebarEntry> AllEntries() =>
        Orbits.Concat(Attributes).Concat(Attributes.SelectMany(a => a.Values)).Concat(Folders).Concat(Drives);

    private void UpdateCurrentEntry()
    {
        foreach (var e in AllEntries()) e.IsCurrent = Current != null && e.Target.Equals(Current);
    }

    // ---------- colors ----------

    private static Color ParseColor(string hex) => Color.TryParse(hex, out var c) ? c : Colors.Gray;

    /// <summary>A value's color for text: very dark and very light colors (black, white) would vanish on one of the themes.</summary>
    private static IBrush ChipText(Color c)
    {
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return lum < 0.18 || lum > 0.92 ? new ImmutableSolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA8)) : new ImmutableSolidColorBrush(c);
    }
}

/// <summary>Sorts names the way people count: "file2" before "file10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x == null || y == null) return string.Compare(x, y, StringComparison.Ordinal);
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var a = x[si..i].TrimStart('0');
                var b = y[sj..j].TrimStart('0');
                var c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                if (c != 0) return c;
                continue;
            }
            var d = string.Compare(x, i, y, j, 1, StringComparison.CurrentCultureIgnoreCase);
            if (d != 0) return d;
            i++;
            j++;
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
