using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>Icons for XAML ({x:Static v:Icons.Back}).</summary>
public static class Icons
{
    public static TagIcon Back => UiIcons.Back;
    public static TagIcon Forward => UiIcons.Forward;
    public static TagIcon Up => UiIcons.Up;
    public static TagIcon Refresh => UiIcons.Refresh;
    public static TagIcon Search => UiIcons.Search;
    public static TagIcon Plus => UiIcons.Plus;
    public static TagIcon Close => UiIcons.Close;
    public static TagIcon Details => UiIcons.Details;
    public static TagIcon Grid => UiIcons.Grid;
    public static TagIcon Sort => UiIcons.Sort;
    public static TagIcon Group => UiIcons.Group;
    public static TagIcon? Tag => TagIcons.Find("tag");
    public static TagIcon TagOutline => UiIcons.TagOutline;
    public static TagIcon ChevronRight => UiIcons.ChevronRight;
    public static TagIcon ChevronDown => UiIcons.ChevronDown;
    public static TagIcon ChevronUp => UiIcons.ChevronUp;
    public static TagIcon NewFolder => UiIcons.NewFolder;
    public static TagIcon Cut => UiIcons.Cut;
    public static TagIcon Copy => UiIcons.Copy;
    public static TagIcon Paste => UiIcons.Paste;
    public static TagIcon Rename => UiIcons.Rename;
    public static TagIcon Trash => UiIcons.Trash;
    public static TagIcon PreviewPane => UiIcons.PreviewPane;
    public static TagIcon More => UiIcons.More;
}

public partial class MainWindow : Window
{
    private readonly ColumnLayout _columns = new();
    private MainViewModel? _vm;
    private TabViewModel? _tab;

    public MainWindow()
    {
        InitializeComponent();
        ColumnsPanel.SetLayout(List, _columns);
        ColumnsPanel.SetLayout(Header, _columns);

        // Mouse back/forward buttons; middle-click opens a folder in a new tab, or closes a tab.
        AddHandler(PointerPressedEvent, OnPointerPressedAnywhere, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(ContextRequestedEvent, OnContextRequested);
        SetUpDragDrop();
        SetUpMacMenu();
        SetUpPlatform();
        SetUpChrome();
        foreach (var list in new[] { List, IconList })
        {
            list.DoubleTapped += OnListDoubleTapped;
            list.KeyDown += OnListKeyDown;
            list.SelectionChanged += (_, _) => { _tab?.SetSelection(SelectedRows); UpdatePreview(); };
            list.AddHandler(PointerWheelChangedEvent, OnListWheel, RoutingStrategies.Tunnel);
            list.ContainerPrepared += (_, e) =>
            {
                e.Container.Classes.Set("group", e.Container.DataContext is GroupHeader);
                if (list == List) LoadSmallIcon(e.Container);
            };
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnVmChanged;
            _vm.TagsChanged -= OnValuesChanged;
        }
        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmChanged;
            _vm.TagsChanged += OnValuesChanged;
            Services.FileOps.ResolveConflict ??= ResolveConflictAsync;
            if (_preview == null) SetUpPreview();
        }
        WatchServices();
        ApplySidebarWidth();
        OnTabChanged();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Tab)) OnTabChanged();
    }

    private void OnTabChanged()
    {
        if (_tab != null)
        {
            _tab.PropertyChanged -= OnTabPropertyChanged;
            _tab.Rebuilding -= OnRebuilding;
            _tab.Rebuilt -= OnRebuilt;
        }
        _tab = _vm?.Tab;
        if (_tab != null)
        {
            _tab.PropertyChanged += OnTabPropertyChanged;
            _tab.Rebuilding += OnRebuilding;
            _tab.Rebuilt += OnRebuilt;
        }
        Header.Tab = _tab;
        _columns.ShowLocation = _tab?.ShowLocationColumn ?? false;
        UpdateAttributeColumns();
        UpdateOrbitHeader();
        UpdatePage();
        _tab?.SetSelection(SelectedRows);
    }

    private HashSet<string>? _keepSelected;

    /// <summary>A reload or re-sort replaces the list's items: remember what was selected, by path, and select it again.</summary>
    private void OnRebuilding() => _keepSelected = SelectedRows.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void OnRebuilt()
    {
        // Rows in groups sit a little further in, as WPF's group items had them
        List.Classes.Set("grouped", _tab?.Items.Any(i => i is GroupHeader) == true);
        UpdateAttributeColumns();
        UpdateOrbitHeader();
        if (_keepSelected is not { Count: > 0 } keep || _tab == null) { _keepSelected = null; return; }
        _keepSelected = null;
        var list = ActiveList;
        foreach (var r in _tab.Rows.Where(r => keep.Contains(r.Path))) list.SelectedItems?.Add(r);
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.ShowLocationColumn): _columns.ShowLocation = _tab?.ShowLocationColumn ?? false; break;
            case nameof(TabViewModel.Current): UpdatePage(); UpdateOrbitHeader(); break;
            case nameof(TabViewModel.Group) or nameof(TabViewModel.GroupAttribute) or nameof(TabViewModel.IsLoading): UpdateOrbitHeader(); UpdateAttributeColumns(); break;
            case nameof(TabViewModel.IconSize): ReloadThumbnails(); break;
        }
    }

    /// <summary>Shows the page a tab is on (Home, Welcome) in place of the list.</summary>
    private void UpdatePage()
    {
        PageHost.Content = _vm != null && _tab is { IsPage: true } tab ? CreatePage(tab.Current) : null;
        ApplyPreview();
    }

    /// <summary>The list showing the tab's items (details or icons).</summary>
    public ListBox ActiveList => _tab?.IsIcons == true ? IconList : List;

    /// <summary>The selected rows of the list, in list order, each once.</summary>
    public IReadOnlyList<ItemRow> SelectedRows
    {
        get
        {
            var list = ActiveList;
            if (_tab == null || list.SelectedItems == null || list.SelectedItems.Count == 0) return [];
            var selected = list.SelectedItems.OfType<ItemRow>().ToHashSet();
            return _tab.Rows.Where(selected.Contains).ToList();
        }
    }

    /// <summary>Selects these rows (after a rename, paste, new folder…) and brings the first into view.</summary>
    public void Select(IEnumerable<ItemRow> rows)
    {
        var list = ActiveList;
        list.SelectedItems?.Clear();
        ItemRow? first = null;
        foreach (var r in rows)
        {
            list.SelectedItems?.Add(r);
            first ??= r;
        }
        if (first != null) list.ScrollIntoView(first);
    }

    private void OnPointerPressedAnywhere(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not { } vm) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsXButton1Pressed) { vm.Tab.BackCommand.Execute(null); e.Handled = true; }
        else if (props.IsXButton2Pressed) { vm.Tab.ForwardCommand.Execute(null); e.Handled = true; }
        else if (props.IsMiddleButtonPressed && e.Source is Control c)
        {
            switch (c.DataContext)
            {
                case TabViewModel tab when c.FindAncestorOfType<ListBox>(includeSelf: true) == TabStrip:
                    vm.CloseTab(tab);
                    e.Handled = true;
                    break;
                case ItemRow { IsDirectory: true } row:
                    vm.NewTab(new FolderNav(row.Path), select: false);
                    e.Handled = true;
                    break;
                case SidebarEntry entry:
                    vm.NewTab(entry.Target, select: false);
                    e.Handled = true;
                    break;
            }
        }
    }

    private void OnGroupHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is GroupHeader h && _tab != null)
        {
            _tab.ToggleGroup(h);
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+wheel in the list: bigger or smaller icons, down to details.</summary>
    private void OnListWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_tab == null || !e.KeyModifiers.HasFlag(PlatformKeys.Command)) return;
        int[] sizes = [0, 48, 64, 96, 128, 192, 256];
        var i = Array.FindIndex(sizes, s => s >= _tab.IconSize);
        i = Math.Clamp((i < 0 ? sizes.Length - 1 : i) + (e.Delta.Y > 0 ? 1 : -1), 0, sizes.Length - 1);
        _tab.SetIconSize(sizes[i]);
        e.Handled = true;
    }

    /// <summary>Right-click: the Attributes menu on the list, and value, attribute and heading menus in the sidebar.</summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is not { } vm || e.Source is not Control source) return;
        List<Control>? items = null;
        if (source.DataContext is not SidebarEntry && source.FindAncestorOfType<Button>(includeSelf: true) == null
            && (source == AttributesHeader || source.FindAncestorOfType<DockPanel>(includeSelf: true) == AttributesHeader))
            items = TagMenus.ForAttributesSection(this, vm);
        else if (source.DataContext is not SidebarEntry && (source == OrbitsSection || source.GetVisualAncestors().Contains(OrbitsSection)))
            items = [Item("New Orbit…", () => _ = NewOrbitAsync())];
        else if (source.DataContext is SidebarEntry entry)
        {
            items = TagMenus.ForSidebar(this, vm, entry) ?? [];
            var extra = SidebarExtras(vm, entry);
            if (items.Count > 0 && extra.Count > 0) items.Add(new Separator());
            items.AddRange(extra);
        }
        else if (source.FindAncestorOfType<ListBox>(includeSelf: true) is { } lb && (lb == List || lb == IconList))
        {
            // Right-clicking an unselected row selects it first, like every file manager; empty space clears the selection.
            if (source.DataContext is ItemRow row) { if (lb.SelectedItems?.Contains(row) != true) Select([row]); }
            else lb.SelectedItems?.Clear();
            items = ItemMenu(vm, SelectedRows);
        }
        if (items == null || items.Count == 0) return;
        ShowMenu(items, source, PlacementMode.Pointer);
        e.Handled = true;
    }

    public void ShowMenu(List<Control> items, Control target, PlacementMode placement)
    {
        var menu = new ContextMenu { ItemsSource = items, Placement = placement, PlacementTarget = target };
        menu.Open(target);
    }

    /// <summary>The Attributes menu for the selection, under the selected row (keyboard) or a button.</summary>
    public void OpenAttributesMenu(Control? at = null)
    {
        if (_vm is not { } vm) return;
        var rows = SelectedRows;
        var list = ActiveList;
        var target = at ?? (rows.Count > 0 ? list.ContainerFromItem(rows[0]) : null) ?? list;
        ShowMenu(TagMenus.ForItems(this, vm, rows), target, PlacementMode.BottomEdgeAlignedLeft);
    }

    private void OnAttributesButton(object? sender, RoutedEventArgs e) => OpenAttributesMenu(AttributesButton);

    private void OnSortButton(object? sender, RoutedEventArgs e)
    {
        if (_tab is not { } tab || _vm is not { } vm) return;
        // Sort, and grouping under it, as the earlier Orbit had them.
        var items = ViewMenus.Sort(tab, vm);
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Group by", ItemsSource = ViewMenus.Group(tab, vm) });
        ShowMenu(items, SortButton, PlacementMode.BottomEdgeAlignedRight);
    }


    private void OnViewButton(object? sender, RoutedEventArgs e)
    {
        if (_tab is { } tab) ShowMenu(ViewMenus.Layout(tab), ViewButton, PlacementMode.BottomEdgeAlignedRight);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tab == null) return;
        if (e.Key == Key.Enter) { _tab.SubmitSearch(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            _tab.SearchText = "";
            ActiveList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _tab.IsList)
        {
            ActiveList.Focus();
            if (ActiveList.SelectedItems?.Count is null or 0 && _tab.Rows.Count > 0) Select([_tab.Rows[0]]);
            e.Handled = true;
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is ItemRow row) _tab?.Open(row);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tab is not { } tab) return;
        var rows = SelectedRows;
        if (e.Key == Key.Enter && rows.Count > 0)
        {
            foreach (var r in rows.Take(rows.Count == 1 ? 1 : 16)) tab.Open(r);
            e.Handled = true;
        }
        else if (e.Key == Key.Back) { tab.UpCommand.Execute(null); e.Handled = true; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is not { } vm || e.Handled) return;
        if (HandleCommandKey(e)) { e.Handled = true; return; }
        var tab = vm.Tab;
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var cmd = e.KeyModifiers.HasFlag(PlatformKeys.Command);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.Handled = true;
        if ((alt && e.Key == Key.Left) || (cmd && e.Key == Key.OemOpenBrackets)) tab.BackCommand.Execute(null);
        else if ((alt && e.Key == Key.Right) || (cmd && e.Key == Key.OemCloseBrackets)) tab.ForwardCommand.Execute(null);
        else if ((alt || cmd) && e.Key == Key.Up) tab.UpCommand.Execute(null);
        else if (e.Key == Key.F5 || (cmd && e.Key == Key.R)) tab.RefreshCommand.Execute(null);
        else if (cmd && e.Key == Key.G) OpenAttributesMenu();
        else if (cmd && e.Key == Key.T) vm.NewTab(new WelcomeNav());
        else if (cmd && e.Key == Key.W) vm.CloseTab(tab);
        else if (ctrl && e.Key == Key.Tab) vm.CycleTab(shift ? -1 : 1);
        else if (cmd && e.Key is >= Key.D1 and <= Key.D9 && !shift)
        {
            var i = e.Key == Key.D9 ? vm.Tabs.Count - 1 : e.Key - Key.D1;
            if (i < vm.Tabs.Count) vm.Tab = vm.Tabs[i];
        }
        else if (cmd && e.Key == Key.L || (alt && e.Key == Key.D)) EditAddress();
        else if (cmd && e.Key is Key.F or Key.E || e.Key == Key.F3) { SearchBox.Focus(); SearchBox.SelectAll(); }
        else if (cmd && shift && e.Key == Key.D1) tab.SetIconSize(0);
        else if (cmd && shift && e.Key == Key.D2) tab.SetIconSize(96);
        else e.Handled = false;
    }
}

/// <summary>The platform's command key: Cmd on macOS, Ctrl elsewhere.</summary>
public static class PlatformKeys
{
    public static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    /// <summary>"Ctrl" or "Cmd", for menus and tooltips.</summary>
    public static string CommandName => OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
}
