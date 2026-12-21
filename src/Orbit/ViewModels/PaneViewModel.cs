using System.Collections.ObjectModel;

namespace Orbit.ViewModels;

/// <summary>A pane: its own row of tabs. A window has one or two panes side by side.</summary>
public sealed class PaneViewModel : ObservableObject, IDisposable
{
    private TabViewModel? _selectedTab;
    private bool _isActive;

    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    public TabViewModel? SelectedTab
    {
        get => _selectedTab;
        set => Set(ref _selectedTab, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public TabViewModel AddTab(Location loc, bool select = true, int? index = null) =>
        Insert(new TabViewModel(loc), index, select);

    /// <summary>Puts an existing tab (e.g. one dragged from another pane) into this pane, keeping its history.</summary>
    public TabViewModel Insert(TabViewModel tab, int? index = null, bool select = true)
    {
        var i = index ?? (SelectedTab != null ? Tabs.IndexOf(SelectedTab) + 1 : Tabs.Count);
        Tabs.Insert(Math.Clamp(i, 0, Tabs.Count), tab);
        if (select || SelectedTab == null) SelectedTab = tab;
        return tab;
    }

    /// <summary>Moves a tab within this pane.</summary>
    public void Move(TabViewModel tab, int index)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0) return;
        var to = Math.Clamp(index > from ? index - 1 : index, 0, Tabs.Count - 1);
        if (from != to) Tabs.Move(from, to);
        SelectedTab = tab;
    }

    /// <summary>Takes a tab out without disposing it. The pane may be left empty; the caller handles that.</summary>
    public void Detach(TabViewModel tab)
    {
        var i = Tabs.IndexOf(tab);
        if (i < 0) return;
        if (SelectedTab == tab) SelectedTab = Tabs.Count == 1 ? null : Tabs[i == Tabs.Count - 1 ? i - 1 : i + 1];
        Tabs.RemoveAt(i);
    }

    /// <summary>Closes a tab. Returns false when it was the last one (the caller decides what that means).</summary>
    public bool CloseTab(TabViewModel tab)
    {
        if (Tabs.Count == 1) return false;
        if (!Tabs.Contains(tab)) return true;
        Detach(tab);
        tab.Dispose();
        return true;
    }

    public void Dispose()
    {
        foreach (var t in Tabs) t.Dispose();
        Tabs.Clear();
    }
}
