using System.Collections;
using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>One pane: its tab strip, the selected tab's path bar, and the details list or icon view.</summary>
public partial class PaneView : UserControl
{
    /// <summary>Icon view tile sizes, smallest to largest. Cmd+mouse wheel steps through them (and below the first, to details).</summary>
    public static readonly int[] IconSizes = [48, 64, 80, 112, 160, 224];

    private PaneViewModel? _pane;
    private TabViewModel? _tab;
    private KeyModifiers _headerModifiers;

    public PaneView()
    {
        InitializeComponent();

        // Any click or focus inside the pane makes it the active one.
        AddHandler(PointerPressedEvent, (_, _) => Activate(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => Activate(), RoutingStrategies.Bubble, handledEventsToo: true);

        // Tab strip
        TabStrip.AddHandler(PointerPressedEvent, OnTabPressed, RoutingStrategies.Bubble);
        TabStrip.AddHandler(PointerMovedEvent, OnTabMoved, RoutingStrategies.Bubble);
        TabStrip.AddHandler(PointerReleasedEvent, OnTabReleased, RoutingStrategies.Bubble);
        TabStrip.AddHandler(PointerCaptureLostEvent, (_, _) => EndTabDrag(), RoutingStrategies.Bubble);
        TabStrip.AddHandler(Button.ClickEvent, OnTabCloseClick);
        TabStrip.ContextRequested += OnTabContextRequested;
        NewTabButton.Click += (_, _) => { if (Window?.Vm is { } w) { w.ActivePane = _pane!; w.NewTab(); FocusList(); } };
        SplitButton.Click += (_, _) => Window?.Vm.ToggleSplit();
        PreviewButton.Click += (_, _) => Window?.TogglePreview();
        ToolTip.SetTip(PreviewButton, $"Show or hide the preview pane ({(Mac ? "Option" : "Alt")}+P)");
        // The tab row is the title bar: what isn't a tab or a button drags the window.
        TabRow.AddHandler(PointerPressedEvent, (_, e) => { if (!e.Handled) Window?.TitleBarPressed(e); }, RoutingStrategies.Bubble);
        TabRow.SizeChanged += (_, _) => FitTabStrip();
        TagCatalog.Changed += OnTagsChanged;
        DetachedFromVisualTree += (_, _) => TagCatalog.Changed -= OnTagsChanged;
        AttachedToVisualTree += (_, _) => { TagCatalog.Changed -= OnTagsChanged; TagCatalog.Changed += OnTagsChanged; };

        // Path bar and view menu
        PathBox.KeyDown += OnPathKeyDown;
        PathBox.LostFocus += (_, _) => _tab?.ResetPathText();
        ViewButton.Click += (_, _) => ShowViewMenu();

        // Search box. Tunnel: before the text box takes the keys itself.
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        // A narrow pane keeps most of the bar for the path.
        NavBar.SizeChanged += (_, _) => SearchBox.Width = Math.Clamp(NavBar.Bounds.Width * 0.24, 110, 220);
        ClearSearch.Click += (_, _) => { if (_tab != null) _tab.SearchText = ""; FocusList(); };

        // Home page
        StartPage.NavigateRequested += (loc, background) =>
        {
            if (background) _pane?.AddTab(loc, select: false);
            else { _tab?.Navigate(loc); FocusList(); }
        };
        StartPage.RevealRequested += ShowInFolder;

        // Details list
        Grid.SelectionChanged += (_, _) => SyncSelection();
        Grid.DoubleTapped += OnDoubleTapped;
        Grid.ContextRequested += OnListContextRequested;
        Grid.Sorting += OnGridSorting;
        Grid.LoadingRow += (_, e) => (e.Row.DataContext as ItemViewModel)?.EnsureIcon();
        // The header click arrives as a release; note Shift before the grid sorts.
        Grid.AddHandler(PointerReleasedEvent, (_, e) => _headerModifiers = e.KeyModifiers, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Tunnel: the DataGrid handles Enter itself (moves to the next row) before a bubbling handler would see it.
        Grid.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);

        // Icon view
        IconList.SelectionChanged += (_, _) => SyncSelection();
        IconList.DoubleTapped += OnDoubleTapped;
        IconList.ContextRequested += OnListContextRequested;
        IconList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        IconList.ContainerPrepared += OnIconContainerPrepared;

        // Cmd+mouse wheel: bigger or smaller icons, down to the details list.
        ListHost.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);

        // Dragging items out of the list. Tunnel: before the list changes the selection on the press.
        ListHost.AddHandler(PointerPressedEvent, OnListPressed, RoutingStrategies.Tunnel);
        ListHost.AddHandler(PointerMovedEvent, OnListMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        ListHost.AddHandler(PointerReleasedEvent, OnListReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The window this pane is in (set by the window).</summary>
    public MainWindow? Window { get; set; }
    public PaneViewModel? Pane => _pane;
    public TabViewModel? Tab => _tab;

    // ---------- title bar ----------

    /// <summary>Room for the window buttons: traffic lights at the left of the first pane (macOS), caption buttons at the right of the last (Windows).</summary>
    private static double TrafficLights => OperatingSystem.IsMacOS() ? 78 : 0;
    private static double CaptionButtons => OperatingSystem.IsWindows() ? 140 : 0;
    /// <summary>Empty space kept free at the end of the tab row, to drag the window by.</summary>
    private const double DragGap = 40;

    /// <summary>This pane's part in the title bar: the first shows the Orbit icon after the traffic lights.</summary>
    public void SetTitleBar(bool first, bool last)
    {
        AppIcon.IsVisible = first;
        TabRowGrid.Margin = new Thickness(first ? TrafficLights + 4 : 6, 0, last ? CaptionButtons : 0, 0);
        FitTabStrip();
    }

    /// <summary>Keeps the list (and error bar) clear of the sidebar: the first pane spans it, under its header.</summary>
    /// <remarks>The last pane does the same for the preview at the right.</remarks>
    public void SetInset(double left, double right)
    {
        ListHost.Margin = new Thickness(left, 0, right, 0);
        ErrorBar.Margin = new Thickness(left, 0, right, 0);
    }

    /// <summary>The tabs scroll within what's left after the icon, the + button and the drag gap.</summary>
    private void FitTabStrip()
    {
        var icon = AppIcon.IsVisible ? AppIcon.Width + AppIcon.Margin.Left + AppIcon.Margin.Right : 0;
        var plus = NewTabButton.Bounds.Width + NewTabButton.Margin.Left + NewTabButton.Margin.Right;
        var width = TabRow.Bounds.Width - TabRowGrid.Margin.Left - TabRowGrid.Margin.Right;
        TabScroller.MaxWidth = Math.Max(0, width - icon - plus - DragGap);
    }

    private void Activate()
    {
        if (Window?.Vm is { } w && _pane != null && w.ActivePane != _pane) w.ActivePane = _pane;
    }

    private static bool CommandKey(KeyModifiers m) => m.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    // ---------- following the pane's selected tab ----------

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_pane != null) _pane.PropertyChanged -= OnPaneChanged;
        _pane = DataContext as PaneViewModel;
        if (_pane != null) _pane.PropertyChanged += OnPaneChanged;
        SetTab(_pane?.SelectedTab);
    }

    private void OnPaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.SelectedTab)) SetTab(_pane?.SelectedTab);
    }

    private void SetTab(TabViewModel? tab)
    {
        if (_tab == tab) return;
        if (_tab != null)
        {
            _tab.PropertyChanged -= OnTabChanged;
            _tab.RestoreSelection = null;
        }
        _tab = tab;
        if (tab != null)
        {
            tab.PropertyChanged += OnTabChanged;
            tab.RestoreSelection = Reselect;
        }
        ApplyViewMode();
        ShowItems();
        UpdateTagColumns();
        UpdateColumns();
        Window?.PreviewSelection(this);
        if (tab != null) Dispatcher.UIThread.Post(() => TabStrip.ContainerFromItem(tab)?.BringIntoView());
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.Items):
                ShowItems();
                UpdateTagColumns();
                UpdateColumns();
                break;
            case nameof(TabViewModel.IconSize):
                ApplyViewMode();
                ShowItems();
                break;
            case nameof(TabViewModel.Current):
                Window?.PreviewSelection(this);
                break;
            case nameof(TabViewModel.IsStartPage):
                ApplyViewMode();
                break;
            case nameof(TabViewModel.IsLoading):
                ShowEmptyText();
                break;
            case nameof(TabViewModel.IsTagView):
            case nameof(TabViewModel.ShowLocation):
            case nameof(TabViewModel.SortAttribute):
            case nameof(TabViewModel.SortColumn):
            case nameof(TabViewModel.SortDescending):
            case nameof(TabViewModel.ThenBy):
            case nameof(TabViewModel.ThenDescending):
                UpdateColumns();
                break;
        }
    }

    private bool IsIconView => _tab?.IsIconView == true;

    private void ApplyViewMode()
    {
        var size = _tab?.IconSize ?? 0;
        var hadFocus = Grid.IsKeyboardFocusWithin || IconList.IsKeyboardFocusWithin;
        var sel = _tab?.Selection ?? [];
        var start = _tab?.IsStartPage == true;
        Grid.IsVisible = size == 0 && !start;
        IconList.IsVisible = size > 0 && !start;
        StartPage.IsVisible = start;
        ViewButton.IsEnabled = !start;
        if (size > 0)
        {
            IconList.Resources["TileSize"] = (double)size;
            IconList.Resources["TileWidth"] = (double)Math.Max(size, 84) + 8;
        }
        ViewIcon.Data = Application.Current!.Styles.TryGetResource(size == 0 ? "DetailsIcon" : "IconsIcon", null, out var g) ? g as Geometry : null;
        if (hadFocus) Dispatcher.UIThread.Post(FocusList, DispatcherPriority.Input);
        if (sel.Count > 0) Dispatcher.UIThread.Post(() => Reselect(sel));
    }

    /// <summary>Puts the tab's items in the visible list: grouped in the details list, with headings in the icon view.</summary>
    private void ShowItems()
    {
        var items = _tab?.Items;
        ShowEmptyText();
        var grouped = _tab is { GroupBy: not GroupBy.None };
        if (IsIconView)
        {
            Grid.ItemsSource = null;
            if (items == null) { IconList.ItemsSource = null; return; }
            if (!grouped) IconList.ItemsSource = items;
            else
            {
                var list = new List<object>();
                foreach (var g in items.GroupBy(i => i.GroupName))
                {
                    var members = g.ToList();
                    list.Add(new GroupHeader(g.Key, members.Count));
                    list.AddRange(members);
                }
                IconList.ItemsSource = list;
            }
        }
        else
        {
            IconList.ItemsSource = null;
            if (items == null) { Grid.ItemsSource = null; return; }
            if (!grouped) Grid.ItemsSource = items;
            else
            {
                var view = new DataGridCollectionView(items);
                view.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(ItemViewModel.GroupName)));
                Grid.ItemsSource = view;
            }
        }
    }

    private void ShowEmptyText()
    {
        var text = _tab switch
        {
            null or { Error: not null } or { IsLoading: true } or { IsStartPage: true } or { Items.Count: > 0 } => null,
            { SearchText: var t } when t.Trim().Length > 0 => $"Nothing found for \"{t.Trim()}\".",
            { Current.IsSearch: true } => $"Nothing found for \"{_tab.Current.Query}\".",
            { IsTrash: true } => $"The {App.Shell.TrashName} is empty.",
            { IsTagView: true } => "Nothing has this yet.\nRight-click files or folders and choose Attributes to set them.",
            _ => null,
        };
        EmptyText.Text = text;
        EmptyText.IsVisible = text != null;
    }

    private void OnIconContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ListBoxItem li) return;
        if (li.DataContext is GroupHeader)
        {
            li.Classes.Add("header");
            // A heading takes a whole row of the wrap panel.
            li.Width = Math.Max(100, IconList.Bounds.Width - 24);
        }
        else
        {
            li.Classes.Remove("header");
            li.ClearValue(WidthProperty);
            if (li.DataContext is ItemViewModel item && _tab != null) item.EnsureThumbnail(_tab.IconSize);
        }
    }

    // ---------- columns ----------

    /// <summary>A column per attribute (by id), kept so it keeps the width it was dragged to while hidden.</summary>
    private readonly Dictionary<long, DataGridTemplateColumn> _attributeColumns = new();

    private void OnTagsChanged()
    {
        UpdateTagColumns();
        UpdateColumns();
    }

    /// <summary>
    /// The details list's attribute columns, as in the WPF app: one per attribute that an item in the list has a value of; or,
    /// with "All attributes in one column", one Attributes column (when any item has a value).
    /// </summary>
    private void UpdateTagColumns()
    {
        var cols = Grid.Columns;
        var oneColumn = App.Settings.TagsInOneColumn;
        var used = (_tab?.Items ?? []).SelectMany(i => i.Tags).Select(c => c.AttributeId ?? 0).ToHashSet();
        var all = TagCatalog.Attributes;
        foreach (var (id, c) in _attributeColumns.ToList())
            if (!all.Any(a => a.Id == id)) { cols.Remove(c); _attributeColumns.Remove(id); }
        var attrs = oneColumn ? [] : all.Where(a => used.Contains(a.Id)).ToList();
        foreach (var (id, c) in _attributeColumns)
            if (!attrs.Any(a => a.Id == id)) cols.Remove(c);
        for (var i = 0; i < attrs.Count; i++)
        {
            var a = attrs[i];
            if (!_attributeColumns.TryGetValue(a.Id, out var col))
                _attributeColumns[a.Id] = col = new DataGridTemplateColumn
                {
                    Width = new DataGridLength(130), MinWidth = 50, Tag = "attr:" + a.Id, CellTemplate = ChipsTemplate(a.Id), CanUserSort = true,
                };
            if (!cols.Contains(col)) cols.Insert(1, col);
            var at = cols.IndexOf(col);
            if (at != 1 + i) { cols.RemoveAt(at); cols.Insert(1 + i, col); }
            // The grid keeps its own display order: put the column right after Name and the earlier attributes.
            col.DisplayIndex = 1 + i;
        }
        var tagsColumn = cols.First(c => c.Tag is "Tags");
        tagsColumn.IsVisible = oneColumn && used.Count > 0;
    }

    /// <summary>A cell with the chips of one attribute's values.</summary>
    private IDataTemplate ChipsTemplate(long attributeId) => new FuncDataTemplate<ItemViewModel>((_, _) =>
    {
        var list = new ItemsControl
        {
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(4, 0), ClipToBounds = true,
            ItemTemplate = (IDataTemplate)this.FindResource("ChipTemplate")!,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal }),
        };
        list.Bind(ItemsControl.ItemsSourceProperty, new Avalonia.Data.Binding(nameof(ItemViewModel.Tags))
        {
            Converter = new FuncValueConverter<IReadOnlyList<TagChip>?, List<TagChip>>(chips => chips?.Where(c => c.AttributeId == attributeId).ToList() ?? []),
        });
        return list;
    });

    /// <summary>Header texts with sort arrows, the attribute columns' icons, and the Folder column in tag views and the Trash.</summary>
    private void UpdateColumns()
    {
        var trash = _tab?.IsTrash == true;
        foreach (var col in Grid.Columns)
        {
            if (col.Tag is string attrKey && attrKey.StartsWith("attr:") && long.TryParse(attrKey[5..], out var attrId))
            {
                var a = App.Tags.GetAttribute(attrId);
                var arrow = _tab is { SortColumn: SortColumn.Attribute } t && t.SortAttribute == attrId ? (t.SortDescending ? "  ▼" : "  ▲") : "";
                var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5 };
                var glyph = MainWindow.AttributeGlyph(a?.Icon ?? TagIcons.Default);
                glyph.Width = glyph.Height = 13;
                header.Children.Add(glyph);
                header.Children.Add(new TextBlock { Text = (a?.Name ?? "?") + arrow, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                ToolTip.SetTip(header, $"{a?.Name}: its values. Click to sort.");
                col.Header = header;
                continue;
            }
            if (col.Tag is not string key || !Enum.TryParse<SortColumn>(key, out var sc)) continue;
            var label = sc switch
            {
                SortColumn.Modified when trash => "Date Deleted",
                SortColumn.Location when trash => "Original Location",
                SortColumn.Modified => "Date Modified",
                _ => Grouping.Label(sc),
            };
            if (_tab?.SortColumn == sc) label += _tab.SortDescending ? "  ▼" : "  ▲";
            else if (_tab?.ThenBy == sc) label += _tab.ThenDescending ? "  ▽" : "  △";
            col.Header = label;
            if (sc == SortColumn.Location) col.IsVisible = _tab?.ShowLocation == true;
        }
    }

    private void OnGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        // We sort ourselves (folders first, natural order, groups, a second key), so the grid only reports the click.
        e.Handled = true;
        if (_tab == null || e.Column.Tag is not string key) return;
        if (key.StartsWith("attr:") && long.TryParse(key[5..], out var attr)) { _tab.SortByAttribute(attr); return; }
        if (!Enum.TryParse<SortColumn>(key, out var col)) return;
        if (_headerModifiers.HasFlag(KeyModifiers.Shift)) _tab.SetThenBy(col);
        else _tab.SortBy(col);
    }

    /// <summary>Switches between a column per attribute and one Attributes column (in every window).</summary>
    public static void ToggleTagColumns()
    {
        App.Settings.TagsInOneColumn = !App.Settings.TagsInOneColumn;
        App.Settings.Save();
        TagCatalog.RaiseChanged();
    }

    // ---------- selection ----------

    private IList SelectedList => IsIconView ? IconList.SelectedItems! : Grid.SelectedItems;

    public List<ItemViewModel> SelectedItems() => SelectedList.OfType<ItemViewModel>().ToList();

    private void SyncSelection()
    {
        if (_tab != null) _tab.Selection = SelectedItems();
        Window?.PreviewSelection(this);
    }

    private void Reselect(IReadOnlyList<ItemViewModel> rows)
    {
        // Items are rebuilt on each load: match by path.
        var paths = rows.Select(r => r.FullPath).ToHashSet();
        var list = SelectedList;
        list.Clear();
        foreach (var r in _tab?.Items.Where(i => paths.Contains(i.FullPath)) ?? []) list.Add(r);
    }

    /// <summary>Selects these paths once the list has them (after a reload).</summary>
    public void SelectPaths(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0 || _tab == null) return;
        var set = paths.ToHashSet(Orbit.Core.FileIdentity.PathComparer);
        var rows = _tab.Items.Where(i => set.Contains(i.FullPath)).ToList();
        if (rows.Count == 0) return;
        SelectedList.Clear();
        foreach (var r in rows) SelectedList.Add(r);
        if (IsIconView) IconList.ScrollIntoView(rows[0]);
        else Grid.ScrollIntoView(rows[0], null);
    }

    public void SelectPath(string path)
    {
        var row = _tab?.Items.FirstOrDefault(i => i.FullPath == path);
        if (row == null) return;
        SelectedList.Clear();
        SelectedList.Add(row);
        if (IsIconView) IconList.ScrollIntoView(row);
        else Grid.ScrollIntoView(row, null);
    }

    public void FocusList()
    {
        if (_tab?.IsStartPage == true) StartPage.Focus();
        else if (IsIconView) IconList.Focus();
        else Grid.Focus();
    }

    /// <summary>Focuses the list with something selected, so the arrow keys work at once.</summary>
    private void FocusFirstItem()
    {
        if (_tab is { IsStartPage: false, Items: { Count: > 0 } items } && SelectedList.Count == 0)
        {
            var first = IsIconView ? IconList.ItemsSource?.OfType<ItemViewModel>().FirstOrDefault() : items[0];
            if (first != null) SelectPath(first.FullPath);
        }
        FocusList();
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Esc clears the search (and, when empty, goes back to the list); Down and Enter go to the results.</summary>
    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tab is not { } tab) return;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                tab.SearchText = "";
                FocusList();
                break;
            case Key.Enter or Key.Down:
                e.Handled = true;
                await tab.SearchNow();
                if (_tab == tab && SearchBox.IsKeyboardFocusWithin) FocusFirstItem();
                break;
        }
    }

    // ---------- keyboard, mouse ----------

    private void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _tab?.GoToPathTextCommand.Execute(null); FocusList(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _tab?.ResetPathText(); FocusList(); e.Handled = true; }
    }

    public void FocusPathBar()
    {
        PathBox.Focus();
        PathBox.SelectAll();
    }

    private static ItemViewModel? ItemAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<DataGridRow>(true)?.DataContext as ItemViewModel
        ?? (source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext as ItemViewModel;

    // ---------- dragging items out (onto a value in the sidebar, or to another app) ----------

    private PointerPressedEventArgs? _itemPress;
    private ItemViewModel? _pressedItem;
    private bool _selectOnRelease;

    private void OnListPressed(object? sender, PointerPressedEventArgs e)
    {
        EndItemPress();
        if (_tab is not { IsTrash: false } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || ItemAt(e.Source) is not { } item) return;
        _itemPress = e;
        _pressedItem = item;
        // On one of several selected items: keep them all selected so they can be dragged; a plain click selects it on release.
        if (e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1 && SelectedList.Count > 1 && SelectedList.Contains(item))
        {
            _selectOnRelease = true;
            FocusList();
            e.Handled = true;
        }
    }

    private void OnListReleased(object? sender, PointerReleasedEventArgs e)
    {
        _buttonDown = false;
        if (_selectOnRelease && _pressedItem is { } item && SelectedList.Contains(item))
        {
            SelectedList.Clear();
            SelectedList.Add(item);
        }
        EndItemPress();
    }

    private void EndItemPress()
    {
        _itemPress = null;
        _pressedItem = null;
        _selectOnRelease = false;
    }

    private async void OnListMoved(object? sender, PointerEventArgs e)
    {
        if (_itemPress is not { } press || _pressedItem is not { } item) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { EndItemPress(); return; }
        var moved = e.GetPosition(this) - press.GetPosition(this);
        if (Math.Abs(moved.X) < 5 && Math.Abs(moved.Y) < 5) return;
        EndItemPress();
        var selected = SelectedItems();
        var items = selected.Contains(item) ? selected : [item];
        try
        {
            if (_tab is { IsArchive: true } tab) await DragOutOfArchive(press, tab, items);
            else await DragItems(press, items.Select(i => (i.FullPath, i.IsDirectory)), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception ex) { if (_tab != null) _tab.Error = ex.Message; }
    }

    /// <summary>True while files from inside an archive are dragged: they're throwaway copies, so the sidebar's values don't take them.</summary>
    public static bool DraggingFromArchive { get; private set; }
    private bool _buttonDown;

    private async Task DragOutOfArchive(PointerPressedEventArgs press, TabViewModel tab, IReadOnlyList<ItemViewModel> items)
    {
        _buttonDown = true;
        var paths = await tab.ExtractToTemp(items);
        if (paths.Count == 0 || !_buttonDown) return; // let go while it was extracting
        DraggingFromArchive = true;
        try { await DragItems(press, paths.Select(p => (p, Directory.Exists(p))), DragDropEffects.Copy); }
        finally { DraggingFromArchive = false; }
    }

    private async Task DragItems(PointerPressedEventArgs press, IEnumerable<(string Path, bool IsDirectory)> items, DragDropEffects effects)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var data = new DataTransfer();
        foreach (var i in items)
        {
            IStorageItem? file = i.IsDirectory ? await storage.TryGetFolderFromPathAsync(i.Path) : await storage.TryGetFileFromPathAsync(i.Path);
            if (file != null) data.Add(DataTransferItem.CreateFile(file));
        }
        if (data.Items.Count == 0) return;
        await DragDrop.DoDragDropAsync(press, data, effects);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        var item = ItemAt(e.Source);
        if (item != null) _tab?.Open(item);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tab == null) return;
        var sel = SelectedItems();
        var cmd = CommandKey(e.KeyModifiers);
        if (_tab.IsTrash)
        {
            // Finder's keys in the Trash: Cmd+Delete puts back, Option+Cmd+Delete (or Delete) deletes immediately.
            if (e.Key == Key.Back && cmd && e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.Key == Key.Delete) { DeleteSelectionForever(); e.Handled = true; return; }
            if (e.Key == Key.Back && cmd || e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control && OperatingSystem.IsWindows()) { PutBackSelection(); e.Handled = true; return; }
        }
        if (_tab.IsArchive && (e.Key == Key.Delete || e.Key == Key.D && cmd || e.Key == Key.Back && cmd)) { e.Handled = true; return; } // archives aren't changed
        if (e.Key == Key.F2 && sel.Count == 1 && _tab.AllowsFileActions) { AskRename(sel[0]); e.Handled = true; return; }
        if (e.Key == Key.C && (Mac ? cmd && e.KeyModifiers.HasFlag(KeyModifiers.Alt) : cmd && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) && sel.Count > 0)
        {
            _ = CopyText(string.Join(Environment.NewLine, sel.Select(i => i.FullPath)));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.D && cmd && !_tab.IsTrash) { DuplicateSelection(); e.Handled = true; return; }
        if (e.Key == Key.Enter && sel.Count == 1) { _tab.Open(sel[0]); e.Handled = true; }
        else if (e.Key == Key.Space && sel.Count > 0 && App.Shell.SupportsQuickLook) { QuickLookSelection(); e.Handled = true; }
        else if ((e.Key == Key.Back && CommandKey(e.KeyModifiers) || e.Key == Key.Delete) && sel.Count > 0) { _tab.MoveToTrash(sel); e.Handled = true; }
        else if (e.Key == Key.Up && CommandKey(e.KeyModifiers)) { _tab.GoUp(); e.Handled = true; }
        else if (e.Key == Key.Down && CommandKey(e.KeyModifiers) && sel.Count == 1) { _tab.Open(sel[0]); e.Handled = true; }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None) { _tab.GoBack(); e.Handled = true; }
    }

    private void OpenItems(IReadOnlyList<ItemViewModel> items)
    {
        // Several folders can't all open here: they get tabs.
        if (items.Count > 1 && items.Any(i => i.IsDirectory)) OpenInNewTabs(items.Where(i => i.IsDirectory));
        foreach (var i in items.Where(i => items.Count == 1 || i.IsFile).ToList()) _tab?.Open(i);
    }

    private async void QuickLookSelection()
    {
        var sel = SelectedItems();
        if (_tab is not { } tab || sel.Count == 0) return;
        var paths = tab.IsArchive ? await tab.ExtractToTemp(sel, "Opening…") : sel.Select(s => s.FullPath).ToList();
        if (paths.Count > 0) App.Shell.QuickLook(paths, toggle: true);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!CommandKey(e.KeyModifiers) || _tab == null || e.Delta.Y == 0) return;
        e.Handled = true;
        Zoom(e.Delta.Y > 0 ? 1 : -1);
    }

    /// <summary>One step bigger (+1) or smaller (-1): details → smallest icons → … → largest icons.</summary>
    public void Zoom(int direction)
    {
        if (_tab == null) return;
        var steps = new[] { 0 }.Concat(IconSizes).ToArray();
        var cur = Array.FindLastIndex(steps, s => s <= _tab.IconSize);
        var next = Math.Clamp(cur + direction, 0, steps.Length - 1);
        _tab.SetIconSize(steps[next]);
    }

    // ---------- view menu ----------

    private void ShowViewMenu()
    {
        if (_tab is not { IsStartPage: false } tab) return;
        var menu = new ContextMenu();
        var cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        menu.Items.Add(Check("as Details", tab.IconSize == 0, () => tab.SetIconSize(0), cmd + "2"));
        menu.Items.Add(Check("as Icons", tab.IconSize > 0, () => tab.SetIconSize(tab.IconSize > 0 ? tab.IconSize : App.Settings.LastIconSize), cmd + "1"));
        var sizes = new MenuItem { Header = "Icon size" };
        foreach (var s in IconSizes) sizes.Items.Add(Check($"{s} px", tab.IconSize == s, () => tab.SetIconSize(s)));
        menu.Items.Add(sizes);
        menu.Items.Add(new Separator());
        menu.Items.Add(SortMenu(tab));
        menu.Items.Add(ThenByMenu(tab));
        menu.Items.Add(GroupMenu(tab));
        var oneCol = Check("All attributes in one column", App.Settings.TagsInOneColumn, ToggleTagColumns);
        ToolTip.SetTip(oneCol, "Off: each attribute gets its own column in the details view.");
        menu.Items.Add(oneCol);
        menu.Items.Add(new Separator());
        if (CanCalculateSizes) menu.Items.Add(SizesItem(tab));
        var all = Item("Use this view for all folders", () => tab.UseViewEverywhere());
        ToolTip.SetTip(all, "Every folder without its own view gets this view, sort and grouping. Folder-specific views are forgotten.");
        menu.Items.Add(all);
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        menu.Open(ViewButton);
    }

    private bool CanCalculateSizes => _tab is { IsTrash: false, IsArchive: false, IsStartPage: false } t && t.Items.Any(i => i.IsDirectory);

    private static MenuItem SizesItem(TabViewModel tab)
    {
        var m = Item("Calculate folder sizes", () => _ = tab.CalculateFolderSizes());
        ToolTip.SetTip(m, "Adds up what's in each folder here and shows it in the Size column. Big folders take a while.");
        return m;
    }

    private static IEnumerable<SortColumn> Columns(TabViewModel tab) =>
        Enum.GetValues<SortColumn>().Where(c => c != SortColumn.Attribute && (c != SortColumn.Location || tab.ShowLocation));

    private static MenuItem SortMenu(TabViewModel tab)
    {
        var m = new MenuItem { Header = "Sort by" };
        foreach (var c in Columns(tab))
            m.Items.Add(Check(Grouping.Label(c) + (tab.SortColumn == c ? (tab.SortDescending ? "  ▼" : "  ▲") : ""), tab.SortColumn == c, () => tab.SortBy(c)));
        if (!App.Settings.TagsInOneColumn && TagCatalog.Attributes.Count > 0)
        {
            m.Items.Add(new Separator());
            foreach (var a in TagCatalog.Attributes)
            {
                var id = a.Id;
                var on = tab.SortColumn == SortColumn.Attribute && tab.SortAttribute == id;
                var mi = Check(a.Name + (on ? (tab.SortDescending ? "  ▼" : "  ▲") : ""), on, () => tab.SortByAttribute(id));
                mi.Icon = MainWindow.AttributeGlyph(a.Icon);
                m.Items.Add(mi);
            }
        }
        return m;
    }

    private static MenuItem ThenByMenu(TabViewModel tab)
    {
        var m = new MenuItem { Header = "Then by" };
        m.Items.Add(Check("(None)", tab.ThenBy == null, () => tab.SetThenBy(null)));
        foreach (var c in Columns(tab).Where(c => c != tab.SortColumn))
            m.Items.Add(Check(Grouping.Label(c) + (tab.ThenBy == c ? (tab.ThenDescending ? "  ▼" : "  ▲") : ""), tab.ThenBy == c, () => tab.SetThenBy(c)));
        ToolTip.SetTip(m, "Tip: Shift+click a column header");
        return m;
    }

    private static MenuItem GroupMenu(TabViewModel tab)
    {
        var m = new MenuItem { Header = "Group by" };
        foreach (var g in Enum.GetValues<GroupBy>().Where(g => g != GroupBy.Attribute && (g != GroupBy.Location || tab.ShowLocation)))
            m.Items.Add(Check(Grouping.Label(g), tab.GroupBy == g, () => tab.SetGroupBy(g)));
        // One entry per attribute: groups by its values ("Red", "Blue", "Blue, Red", "No Squad").
        if (TagCatalog.Attributes.Count > 0) m.Items.Add(new Separator());
        foreach (var a in TagCatalog.Attributes)
        {
            var id = a.Id;
            var mi = Check(a.Name, tab.GroupBy == GroupBy.Attribute && tab.GroupAttribute == id, () => tab.SetGroupBy(GroupBy.Attribute, id));
            mi.Icon = MainWindow.AttributeGlyph(a.Icon);
            m.Items.Add(mi);
        }
        return m;
    }

    // ---------- tab strip: click, middle-click, close button, right-click, drag ----------

    private TabViewModel? _pressedTab;
    private Point _pressPoint;
    private bool _dragging;
    private IPointer? _dragPointer;

    private static Border? FindTabBorder(Visual v)
    {
        for (var cur = v; cur != null; cur = cur.GetVisualParent())
            if (cur is Border { } b && b.Classes.Contains("tab")) return b;
        return null;
    }

    private static TabViewModel? TabFromSource(object? source) =>
        source is Visual v ? FindTabBorder(v)?.DataContext as TabViewModel : null;

    private void OnTabPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pane == null || TabFromSource(e.Source) is not { } tab) return;
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) is { Tag: "close" }) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsMiddleButtonPressed)
        {
            Window?.Vm.CloseTab(tab);
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        _pane.SelectedTab = tab;
        _pressedTab = tab;
        _pressPoint = e.GetPosition(Window);
        _dragging = false;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(TabStrip);
        e.Handled = true;
    }

    private void OnTabMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedTab == null || Window == null || e.Pointer != _dragPointer) return;
        var pos = e.GetPosition(Window);
        if (!_dragging)
        {
            if (Math.Abs(pos.X - _pressPoint.X) < 6 && Math.Abs(pos.Y - _pressPoint.Y) < 6) return;
            _dragging = true;
        }
        Window.DragTabOver(_pressedTab, pos);
    }

    private void OnTabReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedTab == null || e.Pointer != _dragPointer) return;
        var tab = _pressedTab;
        var wasDragging = _dragging;
        var pos = Window != null ? e.GetPosition(Window) : default;
        EndTabDrag();
        e.Pointer.Capture(null);
        if (wasDragging && Window != null) Window.DropTab(tab, pos);
        else FocusList();
    }

    private void EndTabDrag()
    {
        _pressedTab = null;
        _dragging = false;
        _dragPointer = null;
    }

    /// <summary>Where a tab dropped at <paramref name="windowPoint"/> would go in this strip, or null when it's not over the strip.</summary>
    public int? TabIndexAt(Point windowPoint, TabViewModel dragged)
    {
        if (_pane == null || Window == null || this.TranslatePoint(new Point(0, 0), Window) is not { } origin) return null;
        var strip = TabScroller.TranslatePoint(new Point(0, 0), Window);
        if (strip is not { } s) return null;
        // Generous vertically, so a slightly sloppy drag along the strip still counts.
        if (windowPoint.X < origin.X || windowPoint.X > origin.X + Bounds.Width) return null;
        if (windowPoint.Y < s.Y - 12 || windowPoint.Y > s.Y + TabScroller.Bounds.Height + 16) return null;
        var index = 0;
        foreach (var t in _pane.Tabs)
        {
            if (t == dragged) continue;
            if (TabStrip.ContainerFromItem(t) is not Control c || c.TranslatePoint(new Point(c.Bounds.Width / 2, 0), Window) is not { } mid) continue;
            if (windowPoint.X > mid.X) index++;
        }
        return index;
    }

    private void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: "close" } b && b.DataContext is TabViewModel tab)
        {
            Window?.Vm.CloseTab(tab);
            e.Handled = true;
        }
    }

    private void OnTabContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Window?.Vm is not { } w || TabFromSource(e.Source) is not { } tab || _pane == null) return;
        _pane.SelectedTab = tab;
        var cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        var idx = _pane.Tabs.IndexOf(tab);
        var menu = new ContextMenu();
        menu.Items.Add(Item("New tab", () => { w.ActivePane = _pane; w.NewTab(); }, gesture: cmd + "T"));
        menu.Items.Add(Item("Duplicate tab", () => w.DuplicateTab(tab)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Close tab", () => w.CloseTab(tab), gesture: cmd + "W"));
        menu.Items.Add(Item("Close other tabs", () => w.CloseOtherTabs(tab), enabled: _pane.Tabs.Count > 1));
        menu.Items.Add(Item("Close tabs to the right", () => w.CloseOtherTabs(tab, onlyToTheRight: true), enabled: idx < _pane.Tabs.Count - 1));
        var pane = _pane;
        menu.Items.Add(Item(w.IsSplit ? "Close all tabs (closes this pane)" : "Close all tabs", () => w.CloseAllTabs(pane)));
        menu.Items.Add(Item("Reopen closed tab", w.ReopenClosedTab, enabled: w.CanReopenTab, gesture: (OperatingSystem.IsMacOS() ? "⇧⌘" : "Ctrl+Shift+") + "T"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(w.IsSplit ? "Move to other pane" : "Move to a second pane", () => w.MoveTabToOtherPane(tab), enabled: w.IsSplit || _pane.Tabs.Count > 1));
        menu.Items.Add(Item("Move to new window", () => w.MoveTabToNewWindow(tab), enabled: w.IsSplit || _pane.Tabs.Count > 1));
        menu.Placement = PlacementMode.Pointer;
        menu.Open(TabStrip);
        e.Handled = true;
    }

    // ---------- item and background context menus ----------

    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_tab == null) return;
        var item = ItemAt(e.Source);
        ContextMenu menu;
        if (item != null)
        {
            // Right-click on an unselected item selects just that item, as Finder and Explorer do.
            if (!SelectedList.Contains(item)) { SelectedList.Clear(); SelectedList.Add(item); }
            menu = _tab.IsTrash ? BuildTrashItemMenu(SelectedItems()) : _tab.IsArchive ? BuildArchiveItemMenu(SelectedItems()) : BuildItemMenu(SelectedItems());
        }
        else
        {
            SelectedList.Clear();
            menu = _tab.IsTrash ? BuildTrashBackgroundMenu() : _tab.IsArchive ? BuildArchiveBackgroundMenu() : BuildBackgroundMenu();
        }
        menu.Placement = PlacementMode.Pointer;
        menu.Open(IsIconView ? IconList : Grid);
        e.Handled = true;
    }

    private ContextMenu BuildItemMenu(List<ItemViewModel> items)
    {
        var tab = _tab!;
        var owner = Window!;
        var shell = App.Shell;
        var first = items[0];
        var paths = items.Select(i => i.FullPath).ToList();
        var menu = new ContextMenu();
        var list = menu.Items;

        list.Add(Item("Open", () => OpenItems(items)));
        if (items.Count == 1 && IsArchiveFile(first)) list.Add(Item("Open as folder", () => tab.Navigate(Location.ForArchive(first.FullPath))));
        if (items.Any(i => TabLocation(tab, i) != null))
        {
            list.Add(Item("Open in new tab", () => OpenInNewTabs(items)));
            list.Add(Item("Open in other pane", () => OpenInOtherPane(items)));
        }
        if (items.Count == 1 && tab.ShowLocation) list.Add(Item("Open file location", () => ShowInFolder(first.FullPath)));

        if (items.Count == 1 && first.IsFile)
        {
            var openWith = new MenuItem { Header = "Open With" };
            var apps = shell.GetOpenWithApps(first.FullPath);
            foreach (var app in apps)
                openWith.Items.Add(Item(app.IsDefault ? $"{app.Name} (default)" : app.Name, () => shell.OpenWith(first.FullPath, app)));
            if (apps.Count == 0) openWith.Items.Add(new MenuItem { Header = OperatingSystem.IsMacOS() ? "No apps found" : "Not available yet", IsEnabled = false });
            list.Add(openWith);
        }
        list.Add(new Separator());

        list.Add(AttributesMenu(owner, tab, items));
        list.Add(new Separator());

        if (items.Any(IsArchiveFile))
        {
            list.Add(Item("Extract here", () => ExtractHere(), gesture: ShiftCmd + "E"));
            list.Add(Item(items.Count == 1 ? $"Extract to \"{Archives.StemOf(first.Name)}/\"" : "Extract each to its own folder", () => ExtractHere(newFolder: true)));
        }
        var compress = new MenuItem { Header = "Compress" };
        compress.Items.Add(Item("To ZIP", () => CompressSelection("zip")));
        compress.Items.Add(Item("To 7z", () => CompressSelection("7z")));
        list.Add(compress);
        list.Add(new Separator());

        list.Add(Item("Rename…", () => AskRename(first), enabled: items.Count == 1, gesture: "F2"));
        list.Add(Item(items.Count == 1 ? "Copy path" : "Copy paths", () => _ = CopyText(string.Join(Environment.NewLine, paths)), gesture: Mac ? "⌥⌘C" : "Ctrl+Shift+C"));
        list.Add(Item("Duplicate", () => DuplicateSelection(), gesture: CmdLabel + "D"));
        list.Add(Item($"Show in {shell.FileManagerName}", () => shell.Reveal(first.FullPath)));
        if (shell.SupportsQuickLook) list.Add(Item("Quick Look", QuickLookSelection));
        list.Add(Item("Open in Terminal", () => shell.OpenTerminal(first.IsDirectory ? first.FullPath : Path.GetDirectoryName(first.FullPath)!)));
        list.Add(new Separator());
        list.Add(Item($"Move to {shell.TrashName}", () => tab.MoveToTrash(items)));
        return menu;
    }

    private static string CmdLabel => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";

    /// <summary>
    /// The Attributes submenu for a selection, as the WPF app's TagMenu: each attribute a submenu of its values, checked when
    /// every item has the value ("(some)" when only some do), then New value…. Clicking toggles the value on the whole
    /// selection and the menu stays open for more.
    /// </summary>
    private static MenuItem AttributesMenu(MainWindow owner, TabViewModel tab, List<ItemViewModel> items)
    {
        var root = new MenuItem { Header = "Attributes" };
        var itemTags = items.Select(i => App.Tags.GetTagIds(i.Entry).ToHashSet()).ToList();
        int Have(long id) => itemTags.Count(ids => ids.Contains(id));

        foreach (var attr in TagCatalog.Attributes)
        {
            var values = TagCatalog.ValuesOf(attr.Id).ToList();
            var sub = new MenuItem { Header = attr.Name, Icon = MainWindow.AttributeGlyph(attr.Icon) };
            void RefreshHeader()
            {
                var have = itemTags.Count(ids => values.Any(v => ids.Contains(v.Id)));
                sub.Header = have == 0 ? attr.Name : have == items.Count ? $"{attr.Name}  ✓" : $"{attr.Name}  –";
            }
            foreach (var v in values)
            {
                var tagId = v.Id;
                var mi = new MenuItem
                {
                    ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true,
                    Icon = new TagGlyph { Icon = v.Icon, Fill = TagLook.Brush(v.Color), Width = 14, Height = 14 },
                };
                void Refresh()
                {
                    var have = Have(tagId);
                    mi.Header = have > 0 && have < items.Count ? $"{v.Name}  (some)" : v.Name;
                    mi.IsChecked = have == items.Count;
                }
                Refresh();
                mi.Click += (_, _) =>
                {
                    var all = Have(tagId) == items.Count;
                    tab.ToggleTag(items, tagId);
                    foreach (var ids in itemTags) { if (all) ids.Remove(tagId); else ids.Add(tagId); }
                    Refresh();
                    RefreshHeader();
                };
                sub.Items.Add(mi);
            }
            if (values.Count > 0) sub.Items.Add(new Separator());
            var attrId = attr.Id;
            sub.Items.Add(Item($"New {attr.Name} value…", async () =>
            {
                if (await TagDialog.CreateValue(owner, attrId) is { } t) tab.AddTag(items, t.Id);
            }));
            RefreshHeader();
            root.Items.Add(sub);
        }
        if (root.Items.Count > 0) root.Items.Add(new Separator());
        root.Items.Add(Item("New value…", async () =>
        {
            if (await TagDialog.CreateValue(owner) is { } t) tab.AddTag(items, t.Id);
        }));
        if (itemTags.Any(ids => ids.Count > 0)) root.Items.Add(Item("Remove all values", () => tab.RemoveAllTags(items)));
        return root;
    }

    /// <summary>Duplicate (Cmd+D): copies next to the originals with the same values; the copies are selected.</summary>
    public async void DuplicateSelection()
    {
        if (_tab is not { IsTrash: false } tab) return;
        var sel = SelectedItems();
        if (sel.Count == 0) return;
        var copies = await tab.DuplicateAsync(sel);
        SelectPaths(copies);
    }

    // ---------- Trash ----------

    private string PutBackLabel => OperatingSystem.IsMacOS() ? "Put Back" : "Restore";

    private ContextMenu BuildTrashItemMenu(List<ItemViewModel> items)
    {
        var menu = new ContextMenu();
        var known = items.Where(i => i.Trashed?.OriginalPath != null).ToList();
        var put = Item(PutBackLabel, PutBackSelection, enabled: known.Count > 0, gesture: OperatingSystem.IsMacOS() ? "⌘⌫" : "Ctrl+R");
        if (known.Count < items.Count)
            ToolTip.SetTip(put, $"Orbit can only put back what Orbit or {App.Shell.FileManagerName} moved to the {App.Shell.TrashName}.");
        menu.Items.Add(put);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete Immediately…", DeleteSelectionForever, gesture: OperatingSystem.IsMacOS() ? "⌥⌘⌫" : "Del"));
        if (items.Count == 1)
            menu.Items.Add(Item($"Show in {App.Shell.FileManagerName}", () => App.Shell.Reveal(items[0].FullPath)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"Empty {App.Shell.TrashName}…", EmptyTrash, enabled: _tab?.Items.Count > 0));
        return menu;
    }

    private ContextMenu BuildTrashBackgroundMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item($"Empty {App.Shell.TrashName}…", EmptyTrash, enabled: _tab?.Items.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Refresh", () => _tab?.Refresh()));
        return menu;
    }

    /// <summary>Puts the selected items back where they came from, and selects them there in a new tab... no: just reloads.</summary>
    public void PutBackSelection()
    {
        if (_tab is not { IsTrash: true } tab) return;
        var sel = SelectedItems().Where(i => i.Trashed?.OriginalPath != null).ToList();
        if (sel.Count > 0) tab.RestoreFromTrash(sel);
    }

    public async void DeleteSelectionForever()
    {
        if (_tab is not { IsTrash: true } tab || Window is not { } owner) return;
        var sel = SelectedItems();
        if (sel.Count == 0) return;
        var what = sel.Count == 1 ? $"\"{sel[0].Name}\"" : $"these {sel.Count} items";
        if (!await MessageWindow.Confirm(owner, "Delete Immediately", $"Delete {what} immediately?", "You can't undo this action.", "Delete", destructive: true)) return;
        tab.DeleteForever(sel);
    }

    public async void EmptyTrash()
    {
        if (_tab is not { IsTrash: true } tab || Window is not { } owner) return;
        if (OperatingSystem.IsWindows())
        {
            // Windows asks itself (and empties every drive's Recycle Bin).
            TrashItems.EmptyRecycleBin(owner.TryGetPlatformHandle()?.Handle ?? 0);
            tab.Refresh();
            return;
        }
        var n = tab.Items.Count;
        if (n == 0) return;
        if (!await MessageWindow.Confirm(owner, $"Empty {App.Shell.TrashName}",
                $"Are you sure you want to permanently erase the {n} item{(n == 1 ? "" : "s")} in the {App.Shell.TrashName}?",
                "You can't undo this action.", $"Empty {App.Shell.TrashName}", destructive: true)) return;
        tab.DeleteForever(tab.Items.ToList());
    }

    private ContextMenu BuildBackgroundMenu()
    {
        var tab = _tab!;
        var owner = Window!;
        var shell = App.Shell;
        var folder = tab.Current.Folder;
        var menu = new ContextMenu();
        var list = menu.Items;
        list.Add(Item("New folder", AskNewFolder, enabled: folder != null, gesture: ShiftCmd + "N"));
        list.Add(Item("New file…", AskNewFile, enabled: folder != null));
        list.Add(new Separator());
        list.Add(SortMenu(tab));
        list.Add(GroupMenu(tab));
        list.Add(new Separator());
        if (folder != null)
        {
            list.Add(Item("Open in Terminal", () => shell.OpenTerminal(folder)));
            list.Add(Item($"Show in {shell.FileManagerName}", () => shell.Reveal(folder)));
            list.Add(Item("Copy path", async () => { if (owner.Clipboard is { } cb) await cb.SetTextAsync(folder); }));
            list.Add(new Separator());
        }
        if (CanCalculateSizes) list.Add(SizesItem(tab));
        list.Add(Item("Refresh", tab.Refresh));
        return menu;
    }

    /// <summary>Selects a just-created item once the list has reloaded.</summary>
    private async void SelectAfterLoad(string? path)
    {
        if (path == null || _tab == null) return;
        await _tab.LoadAsync();
        SelectPath(path);
    }

    private static MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) mi.Header = new Avalonia.Controls.Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock { Text = header },
                new TextBlock { Text = gesture, Opacity = 0.55, Margin = new Thickness(24, 0, 0, 0), [Avalonia.Controls.Grid.ColumnProperty] = 1 },
            },
        };
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Item(string header, Func<Task> action, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += async (_, _) => await action();
        return mi;
    }

    private static MenuItem Check(string header, bool isChecked, Action action, string? gesture = null)
    {
        var mi = Item(header, action, gesture: gesture);
        mi.ToggleType = MenuItemToggleType.CheckBox;
        mi.IsChecked = isChecked;
        return mi;
    }
}
