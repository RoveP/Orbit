using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>
/// One Orbit window: the sidebar (places, volumes, tags) and one or two panes of tabs. Sidebar clicks act on the active tab.
/// </summary>
public sealed partial class WindowViewModel : ObservableObject, IDisposable
{
    /// <summary>Recently closed tabs, for Cmd+Shift+T: where they were and in which pane.</summary>
    private readonly Stack<(Location Loc, int Pane)> _closed = new();
    private bool _syncingMatch;

    /// <summary>The sidebar's Quick access: Home, the usual folders, the pinned ones and the Trash.</summary>
    public ObservableCollection<PlaceViewModel> Places { get; } = [];
    public ObservableCollection<PlaceViewModel> CloudFolders { get; } = [];
    [ObservableProperty] private bool _hasCloud;
    public ObservableCollection<PlaceViewModel> Volumes { get; } = [];
    public ObservableCollection<OrbitViewModel> OrbitRows { get; } = [];
    /// <summary>The sidebar's attribute rows (<see cref="AttributeViewModel"/>), each followed by its values (<see cref="TagViewModel"/>) while open.</summary>
    public ObservableCollection<object> Tags { get; } = [];
    public IEnumerable<TagViewModel> TagRows => Tags.OfType<TagViewModel>();
    public IEnumerable<AttributeViewModel> AttributeRows => Tags.OfType<AttributeViewModel>();
    /// <summary>No attributes at all (a hint shows instead).</summary>
    [ObservableProperty] private bool _noAttributes;
    /// <summary>A tip under the attributes while there are only a few values, as in the WPF app.</summary>
    [ObservableProperty] private bool _showTagHint;
    public string TagHint => $"{(OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl")}+click to combine. Drop files on a value to give it to them.";
    /// <summary>What's typed in the sidebar's attribute filter; empty shows everything.</summary>
    [ObservableProperty] private string _tagFilter = "";
    public ObservableCollection<PaneViewModel> Panes { get; } = [];

    [ObservableProperty] private PaneViewModel _activePane = null!;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MatchLabel))] private bool _matchAll = true;
    public string MatchLabel => MatchAll ? "All" : "Any";
    [ObservableProperty] private bool _placesExpanded = App.Settings.PlacesExpanded;
    [ObservableProperty] private bool _tagsExpanded = App.Settings.TagsExpanded;
    [ObservableProperty] private bool _quickAccessExpanded = App.Settings.QuickAccessExpanded;
    [ObservableProperty] private bool _cloudExpanded = App.Settings.CloudExpanded;
    [ObservableProperty] private bool _drivesExpanded = App.Settings.DrivesExpanded;
    /// <summary>Some attribute shows its values (the button beside the heading then folds them all, else it opens them).</summary>
    [ObservableProperty] private bool _anyExpanded;
    [ObservableProperty] private string _title = "Orbit";

    public TabViewModel? ActiveTab => ActivePane is { } p ? p.SelectedTab : null; // null only while the window is being built
    public bool IsSplit => Panes.Count > 1;
    public bool CanReopenTab => _closed.Count > 0;

    /// <summary>The window should close (its last tab was closed or moved away).</summary>
    public event Action? CloseRequested;
    /// <summary>Open a new window holding this tab.</summary>
    public event Action<TabViewModel>? TearOffRequested;

    /// <summary>A new window. With no session, one pane with one tab at <paramref name="start"/> (the Welcome page if null).</summary>
    public WindowViewModel(WindowSession? session = null, Location? start = null, TabViewModel? tab = null)
    {
        LoadPlaces();
        LoadVolumes();
        LoadOrbits();
        LoadTags();

        if (session != null)
            foreach (var ps in session.Panes.Take(2))
            {
                var tabs = ps.Tabs.Select(Location.Parse).OfType<Location>().Where(l => l.StillExists).ToList();
                if (tabs.Count == 0) continue;
                var pane = NewPane();
                foreach (var l in tabs) pane.AddTab(l, select: false);
                pane.SelectedTab = pane.Tabs[Math.Clamp(ps.Selected, 0, pane.Tabs.Count - 1)];
            }
        if (Panes.Count == 0)
        {
            var pane = NewPane();
            if (tab != null) pane.Insert(tab);
            else pane.AddTab(start ?? Location.Welcome);
        }
        _activePane = Panes[Math.Clamp(session?.ActivePane ?? 0, 0, Panes.Count - 1)];
        _activePane.IsActive = true;
        Watch(_activePane);
        TagCatalog.Changed += OnTagsChanged;
        Orbits.Changed += LoadOrbits;
        QuickAccess.Changed += LoadPlaces;
        SyncFromActiveTab();
    }

    private PaneViewModel NewPane(int? index = null)
    {
        var p = new PaneViewModel();
        Panes.Insert(index ?? Panes.Count, p);
        OnPropertyChanged(nameof(IsSplit));
        return p;
    }

    private void OnTagsChanged()
    {
        LoadTags();
        Title = ActiveTab is { } t ? t.Title : "Orbit";
    }

    // ---------- sidebar ----------

    private void LoadPlaces()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new List<PlaceViewModel>
        {
            new("Home", "", "start"),
            new(Path.GetFileName(home) is { Length: > 0 } user ? user : "User folder", home, "home"),
            new("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desktop"),
            new("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "documents"),
            new("Downloads", Path.Combine(home, "Downloads"), "downloads"),
        };
        places.AddRange(QuickAccess.Pinned());
        places.Add(new(App.Shell.TrashName, "", "trash"));
        Places.Clear();
        foreach (var p in places) { Places.Add(p); p.LoadIcon(); }
        CloudFolders.Clear();
        foreach (var c in Cloud.Folders()) { var p = new PlaceViewModel(c.Name, c.Path, c.Kind); CloudFolders.Add(p); p.LoadIcon(); }
        HasCloud = CloudFolders.Count > 0;
    }

    /// <summary>The Orbits section, updated in place so rows keep their selection.</summary>
    public void LoadOrbits()
    {
        var all = Orbits.All;
        for (var i = OrbitRows.Count - 1; i >= 0; i--)
            if (!all.Any(o => o.Id == OrbitRows[i].Id)) OrbitRows.RemoveAt(i);
        for (var i = 0; i < all.Count; i++)
        {
            var cur = OrbitRows.ToList().FindIndex(r => r.Id == all[i].Id);
            if (cur < 0) OrbitRows.Insert(i, new OrbitViewModel(all[i]));
            else
            {
                if (cur != i) OrbitRows.Move(cur, i);
                OrbitRows[i].Update(all[i]);
            }
        }
        SyncTagSelection();
    }

    /// <summary>A view made from what is selected under Attributes: the attribute view in the active tab, or null.</summary>
    public Location? SelectedView => ActiveTab?.Current is { IsTagView: true, IsEmptyTagView: false } t ? t.AsOrbit(null) : null;

    public void LoadVolumes()
    {
        Volumes.Clear();
        foreach (var v in App.Shell.GetVolumes()) { var p = new PlaceViewModel(v.Name, v.Path, v.Kind); Volumes.Add(p); p.LoadIcon(); }
    }

    private readonly Dictionary<long, TagViewModel> _tagRows = new();
    private readonly Dictionary<long, AttributeViewModel> _attrRows = new();

    partial void OnTagFilterChanged(string value) => LoadTags();

    /// <summary>
    /// Rebuilds the attribute rows (in sidebar order) with their values under the open ones, updating rows in place. With a
    /// filter: an attribute shows when its name or one of its values matches, a value when it or its attribute's name does.
    /// </summary>
    public void LoadTags()
    {
        var filter = (TagFilter ?? "").Trim();
        bool Has(string s) => filter.Length == 0 || s.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        var rows = new List<object>();
        var liveTags = new HashSet<long>();
        var liveAttrs = new HashSet<long>();
        foreach (var a in TagCatalog.Attributes)
        {
            var values = TagCatalog.ValuesOf(a.Id).ToList();
            if (!_attrRows.TryGetValue(a.Id, out var avm)) _attrRows[a.Id] = avm = new AttributeViewModel(a);
            avm.Update(a, values.Select(v => v.Id).ToArray());
            liveAttrs.Add(a.Id);
            if (Has(a.Name) || values.Any(v => Has(v.Name))) rows.Add(avm);
            foreach (var v in values)
            {
                if (!_tagRows.TryGetValue(v.Id, out var tvm)) _tagRows[v.Id] = tvm = new TagViewModel(v);
                tvm.Update(v);
                liveTags.Add(v.Id);
                if ((avm.IsExpanded || filter.Length > 0) && Has(v.FullName)) rows.Add(tvm); // a filter looks inside folded attributes too
            }
        }
        foreach (var id in _tagRows.Keys.Where(k => !liveTags.Contains(k)).ToList()) _tagRows.Remove(id);
        foreach (var id in _attrRows.Keys.Where(k => !liveAttrs.Contains(k)).ToList()) _attrRows.Remove(id);
        // Update in place so selection and scroll position survive.
        for (var i = Tags.Count - 1; i >= 0; i--)
            if (!rows.Contains(Tags[i])) Tags.RemoveAt(i);
        for (var i = 0; i < rows.Count; i++)
        {
            var cur = Tags.IndexOf(rows[i]);
            if (cur < 0) Tags.Insert(i, rows[i]);
            else if (cur != i) Tags.Move(cur, i);
        }
        AnyExpanded = AttributeRows.Any(a => a.IsExpanded);
        NoAttributes = TagCatalog.Attributes.Count == 0;
        ShowTagHint = TagCatalog.Ordered.Count is > 0 and < 4;
        SyncTagSelection();
    }

    /// <summary>The view of one sidebar row: a value, or any value of an attribute.</summary>
    public Location LocationOf(object row) => row switch
    {
        AttributeViewModel a => new Location([], MatchAll ? TagMatch.All : TagMatch.Any, attributeIds: [a.Id]),
        TagViewModel t => new Location([t.Id], MatchAll ? TagMatch.All : TagMatch.Any),
        _ => Location.Start,
    };

    /// <summary>
    /// A click on a sidebar value or attribute. Plain click shows it; with Cmd (Ctrl on Windows) it is added to or taken out of
    /// the current view, which then shows items with all of them (Match All) or any of them (Match Any).
    /// </summary>
    public void ClickTag(object row, bool combine)
    {
        if (ActiveTab is not { } tab) return;
        var cur = tab.Current;
        // An Orbit shows none of the rows here as selected, so there is nothing to combine with.
        if (!combine || !cur.IsTagView || cur.OrbitId != null) { tab.Navigate(LocationOf(row)); return; }
        var tags = cur.TagIds;
        var attrs = cur.AttributeIds;
        var exclude = cur.Exclude;
        switch (row)
        {
            case TagViewModel t:
                tags = tags.Contains(t.Id) ? tags.Where(i => i != t.Id).ToArray() : [.. tags, t.Id];
                exclude = exclude.Where(i => i != t.Id).ToArray();
                break;
            case AttributeViewModel a:
                attrs = attrs.Contains(a.Id) ? attrs.Where(i => i != a.Id).ToArray() : [.. attrs, a.Id];
                break;
            default: return;
        }
        var next = cur.WithFilter(tags, attrs, exclude);
        if (next.IsEmptyTagView) tab.GoBack();
        else tab.Navigate(next);
    }

    /// <summary>Option+click (Alt+click on Windows): hide items with this value in the current view.</summary>
    public void ExcludeTag(TagViewModel t)
    {
        if (ActiveTab is not { } tab) return;
        var cur = tab.Current.IsTagView ? tab.Current : new Location([], MatchAll ? TagMatch.All : TagMatch.Any);
        tab.Navigate(cur.WithFilter(cur.TagIds.Where(x => x != t.Id).ToArray(), cur.AttributeIds, cur.Exclude.Append(t.Id).Distinct().ToArray()));
    }

    /// <summary>Folds an attribute's values open or shut (in every window; remembered).</summary>
    public static void ToggleAttribute(AttributeViewModel a)
    {
        var list = App.Settings.CollapsedAttributes.Where(id => id != a.Id).ToList();
        if (a.IsExpanded) list.Add(a.Id);
        App.Settings.CollapsedAttributes = list;
        App.Settings.Save();
        TagCatalog.RaiseChanged();
    }

    /// <summary>Folds every attribute open or shut.</summary>
    public static void SetAllAttributesExpanded(bool expanded)
    {
        App.Settings.CollapsedAttributes = expanded ? [] : TagCatalog.Attributes.Select(a => a.Id).ToList();
        App.Settings.Save();
        TagCatalog.RaiseChanged();
    }

    public void NavigateActive(string folder) => ActiveTab?.NavigateFolder(folder);

    public void NavigatePlace(PlaceViewModel p)
    {
        ActiveTab?.Navigate(LocationOf(p));
    }

    public static Location LocationOf(PlaceViewModel p) => p.Kind switch
    {
        "trash" => Location.Trash,
        "start" => Location.Start,
        _ => Location.ForFolder(p.Path),
    };

    partial void OnMatchAllChanged(bool value)
    {
        // Switching All/Any re-runs the current tag view in place; it isn't a new history step.
        if (_syncingMatch || ActiveTab is not { Current.IsTagView: true } tab) return;
        tab.Current = tab.Current.WithMatch(value ? TagMatch.All : TagMatch.Any);
    }

    private void SyncTagSelection()
    {
        var loc = ActiveTab?.Current;
        // An Orbit is selected as itself, not as the values it's made of.
        foreach (var o in OrbitRows) o.IsSelected = loc?.OrbitId == o.Id;
        foreach (var t in TagRows) t.IsSelected = loc is { IsTagView: true, OrbitId: null } && loc.TagIds.Contains(t.Id);
        foreach (var a in AttributeRows) a.IsSelected = loc is { IsTagView: true, OrbitId: null } && loc.AttributeIds.Contains(a.Id);
    }

    partial void OnPlacesExpandedChanged(bool value) => App.Settings.PlacesExpanded = value;
    partial void OnQuickAccessExpandedChanged(bool value) => App.Settings.QuickAccessExpanded = value;
    partial void OnCloudExpandedChanged(bool value) => App.Settings.CloudExpanded = value;
    partial void OnDrivesExpandedChanged(bool value) => App.Settings.DrivesExpanded = value;
    partial void OnTagsExpandedChanged(bool value) => App.Settings.TagsExpanded = value;

    // ---------- active pane and tab ----------

    private PaneViewModel? _watchedPane;
    private TabViewModel? _watchedTab;

    /// <summary>Follows the active pane's selected tab, to keep the title, sidebar and All/Any switch in step.</summary>
    private void Watch(PaneViewModel pane)
    {
        if (_watchedPane != null) _watchedPane.PropertyChanged -= OnPaneChanged;
        _watchedPane = pane;
        pane.PropertyChanged += OnPaneChanged;
    }

    private void OnPaneChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.SelectedTab)) SyncFromActiveTab();
    }

    private void OnTabChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.Current) or nameof(TabViewModel.Title)) SyncFromActiveTab();
    }

    private void SyncFromActiveTab()
    {
        var tab = ActiveTab;
        if (_watchedTab != tab)
        {
            if (_watchedTab != null) _watchedTab.PropertyChanged -= OnTabChanged;
            _watchedTab = tab;
            if (tab != null) tab.PropertyChanged += OnTabChanged;
        }
        OnPropertyChanged(nameof(ActiveTab));
        Title = tab?.Title ?? "Orbit";
        if (tab is { Current.IsTagView: true })
        {
            _syncingMatch = true;
            MatchAll = tab.Current.Match == TagMatch.All;
            _syncingMatch = false;
        }
        SyncTagSelection();
    }

    partial void OnActivePaneChanged(PaneViewModel? oldValue, PaneViewModel newValue)
    {
        if (oldValue != null) oldValue.IsActive = false;
        newValue.IsActive = true;
        Watch(newValue);
        SyncFromActiveTab();
    }

    public PaneViewModel? OtherPane(PaneViewModel pane) => Panes.FirstOrDefault(p => p != pane);

    /// <summary>F6: the other pane becomes active.</summary>
    public void SwitchPane()
    {
        if (OtherPane(ActivePane) is { } o) ActivePane = o;
    }

    // ---------- tabs ----------

    /// <summary>Cmd+T: a new tab after the current one, at the Welcome page.</summary>
    public TabViewModel NewTab(Location? loc = null, PaneViewModel? pane = null) => (pane ?? ActivePane).AddTab(loc ?? Location.Welcome);

    public void CloseTab(TabViewModel tab)
    {
        var pane = PaneOf(tab);
        if (pane == null) return;
        Remember(tab, pane);
        if (pane.Tabs.Count == 1 && !IsSplit) pane.AddTab(Location.Welcome); // never close the window: its last tab becomes a fresh Welcome tab
        pane.Detach(tab);
        tab.Dispose();
        AfterTabLeft(pane);
    }

    /// <summary>Right-click → Close all tabs. Two panes: closes this pane. One pane: leaves a single Welcome tab.</summary>
    public void CloseAllTabs(PaneViewModel pane)
    {
        if (!Panes.Contains(pane)) return;
        if (IsSplit) { RemovePane(pane); return; }
        var fresh = pane.AddTab(Location.Welcome);
        CloseOtherTabs(fresh);
    }

    /// <summary>A pane that lost its last tab closes. Only a window whose last tab moved to another window closes.</summary>
    private void AfterTabLeft(PaneViewModel pane)
    {
        if (pane.Tabs.Count > 0) return;
        if (IsSplit) RemovePane(pane);
        else CloseRequested?.Invoke();
    }

    private void Remember(TabViewModel tab, PaneViewModel pane)
    {
        _closed.Push((tab.Current, Panes.IndexOf(pane)));
        OnPropertyChanged(nameof(CanReopenTab));
    }

    /// <summary>Cmd+Shift+T: reopens the last closed tab, in the pane it was in when that pane still exists.</summary>
    public void ReopenClosedTab()
    {
        if (_closed.Count == 0) return;
        var (loc, paneIndex) = _closed.Pop();
        OnPropertyChanged(nameof(CanReopenTab));
        var pane = paneIndex >= 0 && paneIndex < Panes.Count ? Panes[paneIndex] : ActivePane;
        pane.AddTab(loc);
        ActivePane = pane;
    }

    public void DuplicateTab(TabViewModel tab)
    {
        if (PaneOf(tab) is not { } pane) return;
        pane.Insert(tab.Duplicate(), pane.Tabs.IndexOf(tab) + 1);
    }

    public void CloseOtherTabs(TabViewModel keep, bool onlyToTheRight = false)
    {
        if (PaneOf(keep) is not { } pane) return;
        var start = onlyToTheRight ? pane.Tabs.IndexOf(keep) + 1 : 0;
        foreach (var t in pane.Tabs.Skip(start).Where(t => t != keep).ToList())
        {
            Remember(t, pane);
            pane.Detach(t);
            t.Dispose();
        }
        pane.SelectedTab = keep;
    }

    public PaneViewModel? PaneOf(TabViewModel tab) => Panes.FirstOrDefault(p => p.Tabs.Contains(tab));

    /// <summary>Takes a tab out of this window without closing it (it moves elsewhere).</summary>
    public void DetachTab(TabViewModel tab)
    {
        if (PaneOf(tab) is not { } pane) return;
        pane.Detach(tab);
        AfterTabLeft(pane);
    }

    /// <summary>Moves a tab to another position, in its own pane or the other one.</summary>
    public void MoveTab(TabViewModel tab, PaneViewModel to, int index)
    {
        var from = PaneOf(tab);
        if (from == null) return;
        if (from == to) { to.Move(tab, index); return; }
        from.Detach(tab);
        to.Insert(tab, index);
        ActivePane = to;
        if (from.Tabs.Count == 0) RemovePane(from);
    }

    /// <summary>Right-click → Move to other pane. Opens the second pane first if there is only one.</summary>
    public void MoveTabToOtherPane(TabViewModel tab)
    {
        if (PaneOf(tab) is not { } from) return;
        if (OtherPane(from) is { } other) { MoveTab(tab, other, other.Tabs.Count); return; }
        if (from.Tabs.Count == 1) return; // nothing would be left behind
        from.Detach(tab);
        var pane = NewPane();
        pane.Insert(tab);
        ActivePane = pane;
    }

    /// <summary>Right-click → Move to new window, or a tab dragged out of the window.</summary>
    public void MoveTabToNewWindow(TabViewModel tab)
    {
        if (PaneOf(tab) is not { } from) return;
        if (!IsSplit && from.Tabs.Count == 1) return; // it already is the only thing in its window
        from.Detach(tab);
        if (from.Tabs.Count == 0) RemovePane(from);
        TearOffRequested?.Invoke(tab);
    }

    // ---------- panes ----------

    /// <summary>Cmd+\: two panes or one. The second pane opens at the Welcome page (or <paramref name="open"/>); closing it closes its tabs.</summary>
    public void ToggleSplit(Location? open = null)
    {
        if (IsSplit) RemovePane(Panes[1]);
        else
        {
            var pane = NewPane();
            pane.AddTab(open ?? Location.Welcome);
            ActivePane = pane;
        }
    }

    private void RemovePane(PaneViewModel pane)
    {
        if (!Panes.Contains(pane) || Panes.Count == 1) return;
        foreach (var t in pane.Tabs) Remember(t, pane);
        if (ActivePane == pane) ActivePane = OtherPane(pane)!;
        Panes.Remove(pane);
        pane.Dispose();
        OnPropertyChanged(nameof(IsSplit));
    }

    // ---------- session ----------

    public WindowSession ToSession(WindowSession bounds)
    {
        bounds.ActivePane = Panes.IndexOf(ActivePane);
        bounds.Panes = Panes.Select(p => new PaneSession
        {
            Tabs = p.Tabs.Select(t => t.Current.Serialize()).ToList(),
            Selected = p.SelectedTab is { } s ? p.Tabs.IndexOf(s) : 0,
        }).ToList();
        return bounds;
    }

    public void Dispose()
    {
        TagCatalog.Changed -= OnTagsChanged;
        Orbits.Changed -= LoadOrbits;
        QuickAccess.Changed -= LoadPlaces;
        if (_watchedTab != null) _watchedTab.PropertyChanged -= OnTabChanged;
        if (_watchedPane != null) _watchedPane.PropertyChanged -= OnPaneChanged;
        foreach (var p in Panes) p.Dispose();
    }
}
