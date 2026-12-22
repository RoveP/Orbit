using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>
/// The window: the sidebar (Home, Orbits, attributes and their values, quick access, drives), its tabs, and the tagging
/// commands. Every tab listens to the app's change events, so tagging here shows everywhere.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _app;
    private readonly TagStore _store;
    private readonly TagOrder _order;

    public MainViewModel(AppServices app)
    {
        _app = app;
        _store = app.Store;
        _order = app.Order;
        NavigateCommand = new RelayCommand(p => { if (p is SidebarEntry e) Navigate(e.Target); });
        ToggleCommand = new RelayCommand(p => { if (p is AttributeEntry a) ToggleAttribute(a); });
        NewTabCommand = new RelayCommand(() => NewTab(new WelcomeNav()));
        CloseTabCommand = new RelayCommand(p => CloseTab(p as TabViewModel ?? Tab));
        _app.TagsChanged += BuildSidebar;
        _app.OrbitsChanged += BuildSidebar;
        _app.PinnedChanged += BuildSidebar;
        BuildSidebar();
    }

    public ObservableCollection<SidebarEntry> Pages { get; } = [];
    public ObservableCollection<SidebarEntry> Orbits { get; } = [];
    public ObservableCollection<AttributeEntry> Attributes { get; } = [];
    public ObservableCollection<SidebarEntry> Folders { get; } = [];
    public ObservableCollection<SidebarEntry> Drives { get; } = [];
    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    public RelayCommand NavigateCommand { get; }
    public RelayCommand ToggleCommand { get; }
    public RelayCommand NewTabCommand { get; }
    public RelayCommand CloseTabCommand { get; }

    public AppServices App => _app;
    public TagStore Store => _store;

    private TabViewModel? _tab;
    /// <summary>The tab in front.</summary>
    public TabViewModel Tab
    {
        get => _tab!;
        set
        {
            if (value == null || !Set(ref _tab, value)) return;
            OnPropertyChanged(nameof(Title));
            UpdateCurrentEntry();
            SaveSession();
        }
    }

    public string Title => _tab?.Title ?? "";

    /// <summary>Where a new window starts: the Home page.</summary>
    public NavLocation StartLocation() => new WelcomeNav();

    /// <summary>Shows a location in the tab in front (or a new tab).</summary>
    public void Navigate(NavLocation location, bool newTab = false)
    {
        if (newTab || _tab == null) NewTab(location);
        else Tab.Navigate(location);
    }

    // ---------- tabs ----------

    /// <summary>Opens a tab, after the one in front unless <paramref name="at"/> says where.</summary>
    public TabViewModel NewTab(NavLocation location, bool select = true, int? at = null)
    {
        var tab = new TabViewModel(_app, location);
        tab.Navigated += () => OnTabNavigated(tab);
        tab.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TabViewModel.Title) && tab == _tab) OnPropertyChanged(nameof(Title)); };
        Tabs.Insert(at ?? (_tab == null ? Tabs.Count : Tabs.IndexOf(_tab) + 1), tab);
        if (select || _tab == null) Tab = tab;
        SaveSession();
        return tab;
    }

    /// <summary>Closes a tab; the last one is replaced by a Home tab (closing the window is the window's business).</summary>
    public void CloseTab(TabViewModel? tab)
    {
        if (tab == null) return;
        var i = Tabs.IndexOf(tab);
        if (i < 0) return;
        if (Tabs.Count == 1) NewTab(new WelcomeNav());
        Tabs.Remove(tab);
        if (_tab == tab) Tab = Tabs[Math.Min(i, Tabs.Count - 1)];
        tab.Dispose();
        SaveSession();
    }

    /// <summary>Ctrl+Tab and Ctrl+Shift+Tab.</summary>
    public void CycleTab(int step)
    {
        if (Tabs.Count < 2) return;
        Tab = Tabs[((Tabs.IndexOf(Tab) + step) % Tabs.Count + Tabs.Count) % Tabs.Count];
    }

    public void MoveTab(TabViewModel tab, int to)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0) return;
        to = Math.Clamp(to, 0, Tabs.Count - 1);
        if (from != to) Tabs.Move(from, to);
        SaveSession();
    }

    private void OnTabNavigated(TabViewModel tab)
    {
        if (tab == _tab) UpdateCurrentEntry();
        SaveSession();
    }

    /// <summary>Opens the tabs of the last session (or one Home tab).</summary>
    public void RestoreSession()
    {
        var saved = _app.Settings.PaneTabs.FirstOrDefault() ?? [];
        _restoring = true;
        foreach (var s in saved)
            if (NavLocation.FromStored(s, _store) is { } loc) NewTab(loc, select: false, at: Tabs.Count);
        if (Tabs.Count == 0) NewTab(StartLocation());
        var selected = _app.Settings.PaneSelectedTab.FirstOrDefault();
        _restoring = false;
        Tab = Tabs[Math.Clamp(selected, 0, Tabs.Count - 1)];
    }

    private bool _restoring;

    /// <summary>Whether this window's tabs are the ones Orbit reopens next time (the first window's; later ones are extra).</summary>
    public bool KeepsSession { get; set; } = true;

    private void SaveSession()
    {
        if (_restoring || !KeepsSession || Tabs.Count == 0) return;
        var s = _app.Settings;
        var tabs = Tabs.Select(t => t.Current.Serialize()).ToList();
        if (s.PaneTabs.Count == 0) s.PaneTabs.Add(tabs); else s.PaneTabs[0] = tabs;
        var selected = _tab == null ? 0 : Math.Max(0, Tabs.IndexOf(_tab));
        if (s.PaneSelectedTab.Count == 0) s.PaneSelectedTab.Add(selected); else s.PaneSelectedTab[0] = selected;
        s.Save();
    }

    // ---------- sidebar ----------

    /// <summary>Builds the sidebar from the tag database and settings. Attributes folded away stay folded.</summary>
    public void BuildSidebar()
    {
        var subtle = new ImmutableSolidColorBrush(Color.FromRgb(0x8C, 0x8C, 0x98));
        var folded = _app.Settings.CollapsedAttributes.ToHashSet();

        Pages.Clear();
        Pages.Add(new SidebarEntry("Home", UiIcons.For("home"), subtle, new HomeNav()));

        Orbits.Clear();
        foreach (var o in _store.GetOrbits())
            if (NavLocation.ParseTags(o.View) is { } t)
                Orbits.Add(new SidebarEntry(o.Name, TagIcons.Find("orbit"), new ImmutableSolidColorBrush(Chips.ParseColor(o.Color ?? "#8B5CF6")), t with { OrbitId = o.Id }) { OrbitId = o.Id });

        Attributes.Clear();
        foreach (var a in _order.Sort(_store.GetAttributes()))
        {
            var icon = TagIcons.Find(a.Icon);
            var values = _order.Sort(_store.GetValues(a.Id)).Select(v =>
                new SidebarEntry(v.Name, icon, new ImmutableSolidColorBrush(Chips.ParseColor(v.Color)), new TagNav([v.Id], [], TagMatch.All, []),
                    v.Count > 0 ? v.Count.ToString() : null) { ToolTip = v.FullName, ValueId = v.Id, AttributeId = a.Id });
            Attributes.Add(new AttributeEntry(a.Name, icon, subtle, new TagNav([], [a.Id], TagMatch.All, []), values)
            {
                AttributeId = a.Id,
                IsExpanded = !folded.Contains(a.Id),
            });
        }

        Folders.Clear();
        var home = Places.Home;
        Folders.Add(new SidebarEntry(Path.GetFileName(home.TrimEnd('\\', '/')), UiIcons.For("home"), subtle, new FolderNav(home)) { ToolTip = home });
        foreach (var p in _app.Settings.Pinned)
            Folders.Add(new SidebarEntry(Path.GetFileName(p.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : p, UiIcons.For("folder"), subtle, new FolderNav(p)) { ToolTip = p, PinnedPath = p });
        Drives.Clear();
        foreach (var p in Places.Drives()) Drives.Add(new SidebarEntry(p.Name, UiIcons.For(p.Icon), subtle, new FolderNav(p.Path)) { ToolTip = p.Path });
        UpdateCurrentEntry();
    }

    private void ToggleAttribute(AttributeEntry a)
    {
        a.IsExpanded = !a.IsExpanded;
        if (a.AttributeId is not { } id) return;
        var folded = _app.Settings.CollapsedAttributes;
        folded.Remove(id);
        if (!a.IsExpanded) folded.Add(id);
        _app.Settings.Save();
        OnPropertyChanged(nameof(AllFolded)); OnPropertyChanged(nameof(FoldAllGlyph));
    }

    private IEnumerable<SidebarEntry> AllEntries() =>
        Pages.Concat(Orbits).Concat(Attributes).Concat(Attributes.SelectMany(a => a.Values)).Concat(Folders).Concat(Drives);

    private void UpdateCurrentEntry()
    {
        var current = _tab?.Current;
        // A selection of several values (Ctrl+click) marks each of them.
        var picked = current as TagNav is { OrbitId: null } t ? t : null;
        foreach (var e in AllEntries())
            e.IsCurrent = current != null && (e.Target.Equals(current)
                || picked != null && (e is AttributeEntry ? e.AttributeId is { } a && picked.Attributes.Contains(a) : e.ValueId is { } v && picked.Values.Contains(v)));
        if (picked != null && picked.Values.Length + picked.Attributes.Length > 1) Match = picked.Match;
    }

    // ---------- combining values ----------

    private TagMatch _match = TagMatch.All;
    /// <summary>With several values picked: items with all of them, or any of them.</summary>
    public TagMatch Match
    {
        get => _match;
        private set { if (Set(ref _match, value)) OnPropertyChanged(nameof(MatchLabel)); }
    }
    public string MatchLabel => Match == TagMatch.All ? "All" : "Any";

    /// <summary>Switches between All and Any; the values picked now are shown again that way.</summary>
    public void ToggleMatch()
    {
        Match = Match == TagMatch.All ? TagMatch.Any : TagMatch.All;
        if (_tab?.Current is TagNav { OrbitId: null } t && t.Match != Match) _tab.Navigate(t with { Match = Match });
    }

    /// <summary>Ctrl/Cmd+click on a value or attribute: adds it to the values shown, or takes it out.</summary>
    public void Combine(SidebarEntry entry)
    {
        if (_tab == null) return;
        if (_tab.Current is not TagNav { OrbitId: null } t || entry.Target is not TagNav)
        {
            Navigate(entry.Target);
            return;
        }
        var values = t.Values.ToList();
        var attributes = t.Attributes.ToList();
        if (entry is AttributeEntry { AttributeId: { } a }) { if (!attributes.Remove(a)) attributes.Add(a); }
        else if (entry.ValueId is { } v) { if (!values.Remove(v)) values.Add(v); }
        else return;
        if (values.Count + attributes.Count == 0) { Navigate(new HomeNav()); return; }
        _tab.Navigate(t with { Values = [.. values], Attributes = [.. attributes], Match = Match });
    }

    /// <summary>Whether every attribute's values are folded away (the Attributes header's button folds or unfolds all).</summary>
    public bool AllFolded => Attributes.Count > 0 && Attributes.All(a => !a.IsExpanded);

    /// <summary>The fold-all button's chevrons: up to fold everything when something is open, down to open all.</summary>
    public string FoldAllGlyph => AllFolded ? "\uE96E" : "\uE96D";

    public void FoldAll(bool fold)
    {
        foreach (var a in Attributes) a.IsExpanded = !fold;
        _app.Settings.CollapsedAttributes = fold ? Attributes.Select(a => a.AttributeId).OfType<long>().ToList() : [];
        _app.Settings.Save();
        OnPropertyChanged(nameof(AllFolded)); OnPropertyChanged(nameof(FoldAllGlyph));
    }

    /// <summary>The Attributes section, and the Locations section with its parts, open or folded (kept in settings).</summary>
    public bool TagsExpanded { get => _app.Settings.TagsExpanded; set { _app.Settings.TagsExpanded = value; _app.Settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(TagsChevron)); } }
    public string TagsChevron => TagsExpanded ? "\uE70D" : "\uE76C";
    public bool PlacesExpanded { get => _app.Settings.PlacesExpanded; set { _app.Settings.PlacesExpanded = value; _app.Settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(PlacesChevron)); } }
    public string PlacesChevron => PlacesExpanded ? "\uE70D" : "\uE76C";
    public bool QuickAccessExpanded { get => _app.Settings.QuickAccessExpanded; set { _app.Settings.QuickAccessExpanded = value; _app.Settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(QuickAccessChevron)); } }
    public string QuickAccessChevron => QuickAccessExpanded ? "\uE70D" : "\uE76C";
    public bool DrivesExpanded { get => _app.Settings.DrivesExpanded; set { _app.Settings.DrivesExpanded = value; _app.Settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(DrivesChevron)); } }
    public string DrivesChevron => DrivesExpanded ? "\uE70D" : "\uE76C";

    // ---------- pins ----------

    public bool IsPinned(string path) => _app.Settings.Pinned.Any(p => string.Equals(p.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));

    public void Pin(string path)
    {
        if (IsPinned(path)) return;
        _app.Settings.Pinned.Add(path);
        _app.RaisePinnedChanged();
    }

    public void Unpin(string path)
    {
        _app.Settings.Pinned.RemoveAll(p => string.Equals(p.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
        _app.RaisePinnedChanged();
    }

    // ---------- tagging ----------

    /// <summary>Attributes in sidebar order, each with its values in order: what the Attributes menu lists.</summary>
    public IReadOnlyList<(TagAttribute Attribute, IReadOnlyList<Tag> Values)> AttributesWithValues() =>
        _order.Sort(_store.GetAttributes()).Select(a => (a, (IReadOnlyList<Tag>)_order.Sort(_store.GetValues(a.Id)).ToList())).ToList();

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
        TagsChanged?.Invoke(new TagChange(paths, valueId, on));
        _app.RaiseTagsChanged();
    }

    /// <summary>A value given to or taken from items here: for undo.</summary>
    public sealed record TagChange(IReadOnlyList<string> Paths, long ValueId, bool Added);

    /// <summary>Raised after <see cref="SetValue"/> and <see cref="NewValue"/> changed items' values.</summary>
    public event Action<TagChange>? TagsChanged;

    /// <summary>
    /// Creates a value from what was typed ("Team: Red" goes in Team, created if needed; "Urgent" goes in Tags), or of
    /// <paramref name="attributeId"/> when given, and gives it to the items. Returns it. Throws with a message for the user.
    /// </summary>
    public Tag NewValue(string text, string? color, long? attributeId, IReadOnlyList<ItemRow> rows)
    {
        var tag = attributeId is { } a ? _store.CreateValue(a, text, color) : _store.CreateTag(text, color);
        if (rows.Count > 0)
        {
            var paths = rows.Select(r => r.Path).ToList();
            _store.AddTag(paths, tag.Id);
            TagsChanged?.Invoke(new TagChange(paths, tag.Id, true));
        }
        _app.RaiseTagsChanged();
        return tag;
    }

    public void RenameValue(long id, string name) { _store.RenameTag(id, name); _app.RaiseTagsChanged(); }
    public void RecolorValue(long id, string color) { _store.SetTagColor(id, color); _app.RaiseTagsChanged(); }
    public void DeleteValue(long id) { _store.DeleteTag(id); _app.RaiseTagsChanged(); }
    public TagAttribute NewAttribute(string name) { var a = _store.CreateAttribute(name); _app.RaiseTagsChanged(); return a; }
    public void RenameAttribute(long id, string name) { _store.RenameAttribute(id, name); _app.RaiseTagsChanged(); }
    public void DeleteAttribute(long id) { _store.DeleteAttribute(id); _app.RaiseTagsChanged(); }

    /// <summary>How many items have a value or any value of an attribute: for "Delete Red? 12 items have it".</summary>
    public int CountWith(long? valueId, long? attributeId) => valueId is { } v ? _store.GetTag(v)?.Count ?? 0
        : attributeId is { } a ? _store.QueryGroups([_store.GetValues(a).Select(t => t.Id).ToList()], TagMatch.All).Count : 0;

    public void Dispose()
    {
        _app.TagsChanged -= BuildSidebar;
        _app.OrbitsChanged -= BuildSidebar;
        _app.PinnedChanged -= BuildSidebar;
        foreach (var t in Tabs) t.Dispose();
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
