using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

public enum OpenTarget { Here, NewTab, BackgroundTab, OtherPane, NewWindow }

public partial class PaneView : UserControl
{
    private Point _dragStart;
    private ItemViewModel? _dragItem;
    private ItemViewModel? _pendingSingleSelect;
    private TabViewModel? _hookedTab;
    private PaneViewModel? _hookedPane;
    private bool _committingRename;

    public PaneView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookPane();
        PreviewMouseDown += (_, e) =>
        {
            Main?.SetActivePane(this);
            // Clicking a pane makes it the one the keyboard talks to (Ctrl+V, Del, F2…), even where the click itself doesn't take focus.
            if (e.OriginalSource is DependencyObject d && FindParent<TextBox>(d) != null) return;
            Dispatcher.BeginInvoke(() => { if (!IsKeyboardFocusWithin) FocusList(); }, System.Windows.Threading.DispatcherPriority.Input);
        };
        PreviewGotKeyboardFocus += (_, _) => Main?.SetActivePane(this);
        PreviewKeyDown += List_PreviewKeyDown; // file shortcuts work wherever focus is in this pane, except text boxes
        DetailsList.PreviewMouseLeftButtonUp += List_PreviewMouseLeftButtonUp;
        DetailsList.LostMouseCapture += (_, _) => EndMarquee(clearIfClick: false);
        WelcomePage.NavigateRequested += loc => GoTo(loc, OpenTarget.Here);
        StartPage.NavigateRequested += (loc, target) =>
        {
            GoTo(loc, target);
            if (StartPage.SelectAfterNavigate is { } sel && Tab != null) { StartPage.SelectAfterNavigate = null; SelectWhenLoaded(Tab, sel); }
        };
        IconList.SizeChanged += (_, _) => GroupPanelWidth = Math.Max(100, IconList.ActualWidth - IconList.Padding.Left - SystemParameters.VerticalScrollBarWidth - 4);
        IconList.LostMouseCapture += (_, _) => EndMarquee(clearIfClick: false);
        IconList.PreviewMouseLeftButtonUp += List_PreviewMouseLeftButtonUp;
        DetailsList.PreviewMouseWheel += List_PreviewMouseWheel;
        IconList.PreviewMouseWheel += List_PreviewMouseWheel;
        Loaded += (_, _) => Rules.Changed += OnRulesChanged;
        Unloaded += (_, _) => Rules.Changed -= OnRulesChanged;
        Loaded += (_, _) => { AppEvents.TagsChanged += QueueTagColumns; AppEvents.TagsChanged += UpdateGroupBar; AppEvents.OrbitsChanged += UpdateGroupBar; UpdateTagColumns(); UpdateGroupBar(); };
        Unloaded += (_, _) => { AppEvents.TagsChanged -= QueueTagColumns; AppEvents.TagsChanged -= UpdateGroupBar; AppEvents.OrbitsChanged -= UpdateGroupBar; };
    }

    // ---------- tag columns ----------

    private readonly Dictionary<long, GridViewColumn> _attributeColumns = [];
    private static ItemsPanelTemplate? _chipPanel;
    private bool _tagColumnsQueued;
    private System.Collections.Specialized.INotifyCollectionChanged? _watchedItems;

    /// <summary>Updates the attribute columns once things settle (after a batch of list or tag changes).</summary>
    private void QueueTagColumns()
    {
        if (_tagColumnsQueued) return;
        _tagColumnsQueued = true;
        Dispatcher.BeginInvoke(() => { _tagColumnsQueued = false; UpdateTagColumns(); UpdateGroupBar(); UpdateRulesColumn(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Follows the shown items, so columns appear and disappear with the values in the list.</summary>
    private void WatchItems()
    {
        if (_watchedItems != null) _watchedItems.CollectionChanged -= Items_CollectionChanged;
        _watchedItems = Tab?.Items;
        if (_watchedItems != null) _watchedItems.CollectionChanged += Items_CollectionChanged;
        QueueTagColumns();
    }

    private void Items_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => QueueTagColumns();

    /// <summary>
    /// The details list's attribute columns: one per attribute that an item in the list has a value of; or, with
    /// <see cref="AppSettings.TagsInOneColumn"/>, one Attributes column (when any item has a value). Columns keep the width
    /// they were dragged to, also while hidden.
    /// </summary>
    private void UpdateTagColumns()
    {
        var cols = DetailsGrid.Columns;
        var oneColumn = App.Settings?.TagsInOneColumn == true;
        var used = (Tab?.Items ?? []).SelectMany(i => i.Tags).Select(c => c.AttributeId ?? 0).ToHashSet();
        var all = Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).ToList();
        foreach (var (id, c) in _attributeColumns.ToList())
            if (!all.Any(a => a.Id == id)) { cols.Remove(c); _attributeColumns.Remove(id); }
        var attrs = oneColumn ? [] : all.Where(a => used.Contains(a.Id)).ToList();
        foreach (var (id, c) in _attributeColumns)
            if (!attrs.Any(a => a.Id == id)) cols.Remove(c);
        for (var i = 0; i < attrs.Count; i++)
        {
            var a = attrs[i];
            if (!_attributeColumns.TryGetValue(a.Id, out var col))
            {
                col = new GridViewColumn { Width = 130, CellTemplate = ChipsTemplate(a.Id) };
                _attributeColumns[a.Id] = col;
            }
            if (!cols.Contains(col)) cols.Insert(2, col); // after Name and Rules
            var header = new GridViewColumnHeader { Tag = "attr:" + a.Id, ToolTip = $"{a.Name}: its values. Click to sort." };
            header.Click += Header_Click;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TagGlyph { Icon = a.Icon, Fill = TagBrushes.AttributeIcon, Width = 13, Height = 13, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            header.Content = content;
            col.Header = header;
            var at = cols.IndexOf(col);
            if (at != 2 + i) cols.Move(at, 2 + i);
        }
        // The one column with every value: when asked for and an item has a value.
        var showAll = oneColumn && used.Count > 0;
        if (showAll && !cols.Contains(TagsColumn)) cols.Insert(2, TagsColumn);
        else if (!showAll) cols.Remove(TagsColumn);
    }

    /// <summary>A cell with chips (see <see cref="ChipsOfConverter"/> for <paramref name="which"/>).</summary>
    private DataTemplate ChipsTemplate(object? which)
    {
        if (_chipPanel == null)
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            _chipPanel = new ItemsPanelTemplate(panel);
            _chipPanel.Seal();
        }
        var items = new FrameworkElementFactory(typeof(ItemsControl));
        items.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(ItemViewModel.Tags)) { Converter = ChipsOfConverter.Instance, ConverterParameter = which });
        items.SetValue(ItemsControl.ItemTemplateProperty, FindResource("TagChipTemplate"));
        items.SetValue(ItemsControl.ItemsPanelProperty, _chipPanel);
        items.SetValue(ClipToBoundsProperty, true);
        var t = new DataTemplate(typeof(ItemViewModel)) { VisualTree = items };
        t.Seal();
        return t;
    }

    /// <summary>Switches between a column per attribute and one Tags column (in every pane).</summary>
    public static void ToggleTagColumns()
    {
        App.Settings.TagsInOneColumn = !App.Settings.TagsInOneColumn;
        App.Settings.Save();
        AppEvents.RaiseTagsChanged();
    }

    // ---------- view: details or icons ----------

    public static readonly DependencyProperty TileSizeProperty = DependencyProperty.Register(
        nameof(TileSize), typeof(double), typeof(PaneView), new PropertyMetadata(96.0, (d, _) => ((PaneView)d).OnPropertyChangedTileWidth()));
    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(nameof(TileWidth), typeof(double), typeof(PaneView), new PropertyMetadata(124.0));

    public double TileSize { get => (double)GetValue(TileSizeProperty); set => SetValue(TileSizeProperty, value); }
    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }
    private void OnPropertyChangedTileWidth() => TileWidth = Math.Max(TileSize + 24, 104);

    /// <summary>The views on offer: 0 = details, then icon sizes.</summary>
    public static readonly (int Size, string Name, string Glyph, string Keys)[] Views =
    [
        (0, "Details", "\uE8FD", "Ctrl+Shift+6"),
        (72, "Medium icons", "\uE80A", "Ctrl+Shift+3"),
        (128, "Large icons", "\uE91B", "Ctrl+Shift+2"),
        (224, "Extra large icons", "\uE740", "Ctrl+Shift+1"),
    ];

    private bool IsIconView => Tab?.IconSize > 0;
    private ListView List => IsIconView ? IconList : DetailsList;
    private ListView? _shownList;

    private void ApplyViewMode()
    {
        var size = Tab?.IconSize ?? 0;
        var target = size > 0 ? IconList : DetailsList;
        if (size > 0) TileSize = size;
        ViewIcon.Kind = size == 0 ? "details" : "icons";
        // The Home page covers the lists; hide them so the column headers don't show through.
        var listsHidden = Tab?.IsStartPage == true || Tab?.IsWelcomePage == true;
        if (listsHidden)
        {
            DetailsList.Visibility = IconList.Visibility = Visibility.Collapsed;
            return;
        }
        if (_shownList == target && target.Visibility == Visibility.Visible) return;
        var hadFocus = _shownList?.IsKeyboardFocusWithin == true;
        var sel = _shownList?.SelectedItems.Cast<ItemViewModel>().ToList() ?? [];
        DetailsList.Visibility = target == DetailsList ? Visibility.Visible : Visibility.Collapsed;
        IconList.Visibility = target == IconList ? Visibility.Visible : Visibility.Collapsed;
        _shownList = target;
        target.SelectedItems.Clear();
        foreach (var i in sel) if (target.Items.Contains(i)) target.SelectedItems.Add(i);
        if (sel.Count > 0) target.ScrollIntoView(sel[0]);
        if (hadFocus) Dispatcher.BeginInvoke(FocusList, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Changes this tab's view; it's remembered for the folder shown.</summary>
    public void SetView(int size)
    {
        if (Tab == null) return;
        Tab.IconSize = size;
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var v in Views)
        {
            var mi = new MenuItem { Header = v.Name, Icon = TagMenu.Glyph(v.Glyph), InputGestureText = v.Keys, IsChecked = (Tab?.IconSize ?? 0) == v.Size };
            mi.Click += (_, _) => SetView(v.Size);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(GroupMenu());
        var oneCol = Add(menu, "All attributes in one column", "\uE8A4", ToggleTagColumns);
        oneCol.IsCheckable = true;
        oneCol.IsChecked = App.Settings.TagsInOneColumn;
        oneCol.ToolTip = "Off: each attribute gets its own column in the details view.";
        Add(menu, "Calculate folder sizes", "\uE9F9", () => _ = CalculateFolderSizes()).IsEnabled = Tab?.Items.Any(i => i.IsDirectory) == true;
        menu.Items.Add(new Separator());
        Add(menu, "Use this view for all folders", "\uE8A9", () => Tab?.UseViewEverywhere()).ToolTip =
            "Every folder without its own view gets this view, sort and grouping. Folder-specific views are forgotten.";
        menu.IsOpen = true;
    }

    private MenuItem GroupMenu()
    {
        var group = new MenuItem { Header = "Group by", Icon = TagMenu.Glyph("\uF168") };
        foreach (var g in Enum.GetValues<GroupBy>())
        {
            if (g == GroupBy.Location && Tab?.ShowLocationColumn != true) continue;
            if (g == GroupBy.Attribute) continue; // one entry per attribute, below
            var mi = new MenuItem { Header = Grouping.Label(g), IsChecked = Tab?.GroupBy == g };
            mi.Click += (_, _) => Tab?.SetGroupBy(g);
            group.Items.Add(mi);
        }
        var attrs = Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).ToList();
        if (attrs.Count > 0) group.Items.Add(new Separator());
        foreach (var a in attrs)
        {
            var id = a.Id;
            var mi = new MenuItem
            {
                Header = a.Name.Replace("_", "__"),
                IsChecked = Tab?.GroupBy == GroupBy.Attribute && Tab.GroupAttribute == id,
                Icon = new TagGlyph { Icon = a.Icon, Fill = TagBrushes.AttributeIcon, Width = 16, Height = 16 },
            };
            mi.Click += (_, _) => Tab?.SetGroupBy(GroupBy.Attribute, id);
            group.Items.Add(mi);
        }
        if (Tab?.GroupBy == GroupBy.Attribute && attrs.Count > 1)
        {
            var also = new MenuItem { Header = "Also group by", ToolTip = "Groups inside groups: Team, then Feature within each team." };
            foreach (var a in attrs.Where(a => a.Id != Tab.GroupAttribute))
            {
                var id = a.Id;
                var mi = new MenuItem
                {
                    Header = a.Name.Replace("_", "__"), IsChecked = Tab.GroupAttributes.Contains(id), StaysOpenOnClick = true,
                    Icon = new TagGlyph { Icon = a.Icon, Fill = TagBrushes.AttributeIcon, Width = 16, Height = 16 },
                };
                mi.Click += (_, _) => { Tab?.ToggleGroupLevel(id); mi.IsChecked = Tab?.GroupAttributes.Contains(id) == true; };
                also.Items.Add(mi);
            }
            group.Items.Add(new Separator());
            group.Items.Add(also);
        }
        return group;
    }

    public static readonly DependencyProperty GroupPanelWidthProperty = DependencyProperty.Register(
        nameof(GroupPanelWidth), typeof(double), typeof(PaneView), new PropertyMetadata(600.0));

    /// <summary>Width each group's tiles wrap at in a grouped icon view.</summary>
    public double GroupPanelWidth { get => (double)GetValue(GroupPanelWidthProperty); set => SetValue(GroupPanelWidthProperty, value); }

    private ItemsPanelTemplate? _wrapPanel;
    private static readonly ItemsPanelTemplate GroupWrapTemplate = MakeGroupWrap();

    /// <summary>Tiles inside one group: a plain WrapPanel as wide as the list (the virtualizing one can't live inside groups).</summary>
    private static ItemsPanelTemplate MakeGroupWrap()
    {
        var f = new FrameworkElementFactory(typeof(WrapPanel));
        f.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        f.SetBinding(WidthProperty, new Binding(nameof(GroupPanelWidth)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(PaneView), 1) });
        var t = new ItemsPanelTemplate(f);
        t.Seal();
        return t;
    }

    private ICollectionView? _groupedView;
    private string _groupedAs = "";

    /// <summary>
    /// Groups both lists' shared view when the tab groups: a level per grouping (attributes nest), an item in each group
    /// it belongs to. Live, so renames and attribute changes move items between groups.
    /// </summary>
    private void ApplyGrouping()
    {
        if (Tab == null) return;
        var tab = Tab;
        var grouped = tab.GroupLevels > 0;
        var view = CollectionViewSource.GetDefaultView(tab.Items);
        if (view == null) return;
        if (!ReferenceEquals(view, _groupedView) || _groupedAs != tab.GroupSignature)
        {
            _groupedView = view;
            _groupedAs = tab.GroupSignature;
            view.GroupDescriptions.Clear();
            for (var level = 0; level < tab.GroupLevels; level++) view.GroupDescriptions.Add(new LevelGroup(level, tab.GroupRank));
            if (view is ICollectionViewLiveShaping live && live.CanChangeLiveGrouping)
            {
                live.LiveGroupingProperties.Clear();
                if (grouped) live.LiveGroupingProperties.Add(nameof(ItemViewModel.GroupKeys));
                live.IsLiveGrouping = grouped;
            }
        }
        _wrapPanel ??= IconList.ItemsPanel;
        var panel = grouped ? GroupWrapTemplate : _wrapPanel;
        if (IconList.ItemsPanel != panel) IconList.ItemsPanel = panel;
    }

    private void List_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Tab == null) return;
        var i = Array.FindIndex(Views, v => v.Size == Tab.IconSize);
        if (i < 0) i = 0;
        i = Math.Clamp(i + (e.Delta > 0 ? 1 : -1), 0, Views.Length - 1);
        SetView(Views[i].Size);
        e.Handled = true;
    }

    public PaneViewModel? Vm => DataContext as PaneViewModel;
    public TabViewModel? Tab => Vm?.SelectedTab;
    private MainWindow? Main => Window.GetWindow(this) as MainWindow;
    private List<ItemViewModel> Selected => List.SelectedItems.Cast<ItemViewModel>().ToList();
    private List<string> SelectedPaths => Selected.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
    private bool IsFileOpsLocation => Tab?.Current is not HomeLocation and not ArchiveLocation and not RecycleBinLocation;
    private bool InRecycleBin => Tab?.Current is RecycleBinLocation;

    /// <summary>Height of the tabs, address bar and command bar; the window lines the sidebar up below it.</summary>
    public double HeaderHeight => IsLoaded ? ListArea.TranslatePoint(new Point(0, 0), this).Y - ListArea.Margin.Top : 0;
    public event Action? HeaderHeightChanged;
    private void Header_SizeChanged(object sender, SizeChangedEventArgs e) => Dispatcher.BeginInvoke(() => HeaderHeightChanged?.Invoke(), System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>Keeps the files clear of the sidebar (left) and preview (right), which sit over this pane's edges.</summary>
    public void SetInsets(double left, double right)
    {
        var body = new Thickness(left, 6, right, 8);
        if (BodyFrame.Margin == body) return;
        BodyFrame.Margin = body;
        ListArea.Margin = new Thickness(left + 1, 7, right + 1, 0);
        StatusBar.Margin = new Thickness(left + 12, 4, right + 12, 14);
        DropOverlay.Margin = new Thickness(left + 6, 6, right + 6, 6);
    }

    public void SetActiveLook(bool active) =>
        BodyFrame.BorderBrush = (System.Windows.Media.Brush)FindResource(active && Main?.IsDualPane == true
            ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");

    public void FocusList()
    {
        if (List.SelectedItem != null && List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListViewItem c) c.Focus();
        else List.Focus();
    }

    public void FocusAddress() => CrumbPanel_Click(this, null!);
    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }

    // ---------- view model hookup ----------

    private void HookPane()
    {
        if (_hookedPane != null) _hookedPane.PropertyChanged -= Pane_PropertyChanged;
        _hookedPane = Vm;
        if (_hookedPane != null) _hookedPane.PropertyChanged += Pane_PropertyChanged;
        HookTab();
    }

    private void Pane_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.SelectedTab)) { HookTab(); Main?.OnActiveTabChanged(this); }
    }

    private void HookTab()
    {
        if (_hookedTab != null) _hookedTab.PropertyChanged -= Tab_PropertyChanged;
        _hookedTab = Tab;
        if (_hookedTab != null) _hookedTab.PropertyChanged += Tab_PropertyChanged;
        ApplyViewMode();
        ApplyGrouping();
        UpdateGroupBar();
        UpdateCommandStates();
        UpdateColumnsAndEmptyState();
        WatchItems();
    }

    /// <summary>
    /// An Orbit's dashboard header: its icon and name, what it shows (as value pills), and "Group by" with a chip per
    /// attribute that its items have a value of (the Orbit's own first). Clicking a chip adds it as a level of groups or takes
    /// it away; the numbers show the order of the levels.
    /// </summary>
    private void UpdateGroupBar()
    {
        var tab = Tab;
        GroupBar.Children.Clear();
        OrbitShows.Children.Clear();
        if (tab?.Current is not TagLocation { Orbit: { } orbitId } loc || Services.Orbits.Get(orbitId) is not { } orbit)
        {
            OrbitHeader.Visibility = Visibility.Collapsed;
            return;
        }
        OrbitHeader.Visibility = Visibility.Visible;
        var (icon, brush) = Services.Orbits.IconOf(orbit);
        OrbitGlyph.Icon = icon;
        OrbitGlyph.Fill = brush;
        OrbitTitle.Text = orbit.Name;
        var secondary = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");

        // What it shows: "All of  [Team: Red]  [Feature]  ·  3 items"
        var pills = loc.Include.Select(id => App.Tags.GetTag(id)).OfType<Orbit.Core.Tag>()
            .Select(v => (Icon: v.Icon, Color: v.Color, Text: v.AttributeName is { } an ? $"{an}: {v.Name}" : v.Name))
            .Concat((loc.Attributes ?? []).Select(App.Tags.GetAttribute).OfType<Orbit.Core.TagAttribute>()
                .Select(a => (Icon: a.Icon, Color: a.Color, Text: $"any {a.Name}")))
            .ToList();
        if (pills.Count > 1)
            OrbitShows.Children.Add(new TextBlock { Text = loc.Match == Orbit.Core.TagMatch.All ? "All of" : "Any of", Foreground = secondary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        foreach (var p in pills)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TagGlyph { Icon = p.Icon, Fill = TagBrushes.For(p.Color), Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = p.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var pill = new Border { Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 9, 3), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            pill.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            OrbitShows.Children.Add(pill);
        }
        var count = tab.Items.Count;
        OrbitShows.Children.Add(new TextBlock { Text = (pills.Count > 0 ? "·  " : "") + (count == 1 ? "1 item" : $"{count:N0} items"), Foreground = secondary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) });

        // Group by: only attributes something in the Orbit has a value of.
        var used = tab.Items.SelectMany(i => i.Tags).Select(c => c.AttributeId ?? 0).ToHashSet();
        var levels = tab.GroupBy == GroupBy.Attribute ? tab.GroupAttributes.ToList() : [];
        var own = tab.OrbitAttributes;
        var choices = own.Concat(Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).Select(a => a.Id))
            .Distinct().Where(a => used.Contains(a) || levels.Contains(a))
            .Select(App.Tags.GetAttribute).OfType<Orbit.Core.TagAttribute>().ToList();
        GroupBar.Children.Add(new TextBlock
        {
            Text = choices.Count > 0 ? "Group by" : "Nothing here has attributes to group by yet.",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 12.5, Foreground = secondary,
        });
        foreach (var attr in choices)
        {
            var level = levels.IndexOf(attr.Id);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TagGlyph { Icon = attr.Icon, Fill = TagBrushes.For(attr.Color), Width = 13, Height = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = attr.Name, VerticalAlignment = VerticalAlignment.Center });
            if (level >= 0 && levels.Count > 1)
                content.Children.Add(new TextBlock { Text = (level + 1).ToString(), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (System.Windows.Media.Brush)FindResource("AccentTextFillColorPrimaryBrush") });
            var chip = new ToggleButton
            {
                Style = (Style)FindResource("GroupChip"), Content = content, IsChecked = level >= 0, Tag = attr.Id,
                ToolTip = level >= 0 ? $"Stop grouping by {attr.Name}" : levels.Count > 0 ? $"Also group by {attr.Name}, inside the groups above" : $"Group by {attr.Name}",
            };
            chip.Click += (_, _) => Tab?.ToggleGroupLevel(attr.Id);
            GroupBar.Children.Add(chip);
        }
    }

    private void OrbitEdit_Click(object sender, RoutedEventArgs e)
    {
        if (Tab?.Current is TagLocation { Orbit: { } id }) Main?.EditOrbit(id);
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.ShowLocationColumn) or nameof(TabViewModel.Items) or nameof(TabViewModel.IsLoading)
                or nameof(TabViewModel.StatusText) or nameof(TabViewModel.HasError):
                UpdateColumnsAndEmptyState();
                if (e.PropertyName == nameof(TabViewModel.Items)) { ApplyGrouping(); WatchItems(); }
                break;
            case nameof(TabViewModel.Current):
                Main?.OnActiveTabChanged(this);
                UpdateGroupBar();
                break;
            case nameof(TabViewModel.IconSize):
                ApplyViewMode();
                break;
            case nameof(TabViewModel.GroupBy):
                ApplyGrouping();
                UpdateGroupBar();
                break;
            case nameof(TabViewModel.IsStartPage) or nameof(TabViewModel.IsWelcomePage):
                UpdateCommandStates();
                ApplyViewMode();
                break;
        }
    }

    private void UpdateColumnsAndEmptyState()
    {
        var t = Tab;
        LocationColumn.Width = t?.ShowLocationColumn == true ? 260 : 0;
        ModifiedHeader.Content = t?.Current is RecycleBinLocation ? "Date deleted" : "Date modified";
        if (t == null || t.IsLoading || t.HasError || t.Items.Count > 0) { EmptyText.Visibility = Visibility.Collapsed; return; }
        EmptyText.Text = t.Current switch
        {
            TagLocation { IsEmpty: true } => "Pick one or more values or attributes in the sidebar.",
            TagLocation tl => $"Nothing is tagged with {ViewModels.TabViewModel.TagTitle(tl)} yet.\nRight-click files or folders and choose Attributes to set them.",
            SearchLocation => "No results.",
            FolderLocation when t.IsSearching => "No results in this folder.",
            StartLocation when t.IsSearching => "No results.",
            StartLocation or WelcomeLocation => "",
            RecycleBinLocation => "The Recycle Bin is empty.",
            _ => "This folder is empty.",
        };
        EmptyText.Visibility = Visibility.Visible;
        UpdateSelectionText();
    }

    // ---------- opening ----------

    public void Open(ItemViewModel item, OpenTarget target = OpenTarget.Here)
    {
        if (item.IsMissing) return;
        if (item is RecycledItemViewModel)
        {
            // Files open as they are (read only, like Explorer's preview); folders have to be restored first.
            if (!item.IsDirectory) Shell.Open(item.FullPath);
            return;
        }
        Location loc;
        if (Tab?.Current is ArchiveLocation a)
        {
            if (!item.IsDirectory) { _ = OpenFromArchive(a, [item]); return; }
            loc = a with { Inner = a.InnerOf(item.FullPath) };
        }
        else if (item.IsDirectory) loc = new FolderLocation(item.FullPath);
        else if (Path.GetExtension(item.FullPath).Equals(".zip", StringComparison.OrdinalIgnoreCase)) loc = new ArchiveLocation(item.FullPath, "");
        else
        {
            Shell.Open(item.FullPath);
            return;
        }
        GoTo(loc, target);
    }

    private void GoTo(Location loc, OpenTarget target)
    {
        switch (target)
        {
            case OpenTarget.Here: Tab?.Navigate(loc); break;
            case OpenTarget.NewTab: Vm?.AddTab(loc); break;
            case OpenTarget.BackgroundTab: Vm?.AddTab(loc, select: false); break;
            case OpenTarget.OtherPane: Main?.OpenInOtherPane(this, loc); break;
            case OpenTarget.NewWindow: App.OpenWindow(null).NavigateActive(loc); break;
        }
    }

    private void OpenSelection(OpenTarget target = OpenTarget.Here)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        if (sel.Count == 1) { Open(sel[0], target == OpenTarget.Here ? OpenTarget.Here : target); return; }
        var dirs = sel.Where(i => i.IsDirectory).ToList();
        var files = sel.Where(i => !i.IsDirectory).Take(15).ToList();
        if (Tab?.Current is ArchiveLocation arc) { if (files.Count > 0) _ = OpenFromArchive(arc, files); }
        else foreach (var f in files) Shell.Open(f.FullPath);
        if (dirs.Count == 1 && target == OpenTarget.Here) Open(dirs[0]);
        else foreach (var d in dirs) Open(d, target == OpenTarget.Here ? OpenTarget.BackgroundTab : target);
    }

    private void OpenLocation(ItemViewModel item)
    {
        var parent = item.Location;
        if (string.IsNullOrEmpty(parent)) return;
        Vm?.AddTab(new FolderLocation(parent));
        SelectWhenLoaded(Tab, item.FullPath);
    }

    private async void SelectWhenLoaded(TabViewModel? tab, string path)
    {
        if (tab == null) return;
        for (var i = 0; i < 40 && (tab.IsLoading || tab.Items.Count == 0); i++) await Task.Delay(50);
        var target = tab.Items.FirstOrDefault(x => x.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (target == null || Tab != tab) return;
        List.SelectedItem = target;
        List.ScrollIntoView(target);
        FocusList();
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is not ListViewItem { Content: ItemViewModel item }) return;
        if (item.IsRenaming) return;
        Open(item, Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? OpenTarget.BackgroundTab : OpenTarget.Here);
    }

    private void List_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // Mouse back/forward buttons; middle-click a folder opens it in a new tab.
        if (e.ChangedButton == MouseButton.XButton1) { Tab?.GoBack(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { Tab?.GoForward(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Middle &&
                 ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is ListViewItem { Content: ItemViewModel { IsDirectory: true } item })
        {
            Open(item, OpenTarget.BackgroundTab);
            e.Handled = true;
        }
    }

    // ---------- tabs ----------

    private void NewTab_Click(object sender, RoutedEventArgs e) => Vm?.AddTab(new WelcomeLocation());

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TabViewModel t) Main?.CloseTab(this, t);
        e.Handled = true;
    }

    private void TabStrip_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle &&
            ItemsControl.ContainerFromElement(TabStrip, e.OriginalSource as DependencyObject) is ListBoxItem { Content: TabViewModel t })
        {
            Main?.CloseTab(this, t);
            e.Handled = true;
        }
    }

    private void TabStrip_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(TabDrag.Format) is TabDrag)
        {
            ShowTabMarker(TabInsertIndex(e));
            HideDropOverlay();
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }
        // Hovering a tab while dragging files switches to it, like browsers.
        if (ItemsControl.ContainerFromElement(TabStrip, e.OriginalSource as DependencyObject) is ListBoxItem { Content: TabViewModel t } && Vm != null)
            Vm.SelectedTab = t;
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void TabStrip_Drop(object sender, DragEventArgs e)
    {
        TabMarker.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(TabDrag.Format) is not TabDrag drag || Main == null) return;
        e.Handled = true;
        drag.Done = true;
        Main.MoveTabHere(drag.Tab, drag.From, this, TabInsertIndex(e));
    }

    private void TabStrip_DragLeave(object sender, DragEventArgs e) => TabMarker.Visibility = Visibility.Collapsed;

    /// <summary>Tabs take the room they need, leaving space for the + button right after the last one.</summary>
    private void TabHeader_SizeChanged(object sender, SizeChangedEventArgs e) => FitTabStrip();

    /// <summary>Tabs get the row minus the icon, the new-tab button and a gap that's always free for dragging the window.</summary>
    private void FitTabStrip()
    {
        var icon = AppIcon.Visibility == Visibility.Visible ? AppIcon.Width + AppIcon.Margin.Left + AppIcon.Margin.Right : 0;
        TabStrip.MaxWidth = Math.Max(0, TabHeader.ActualWidth - icon - NewTabButton.Width - NewTabButton.Margin.Left - DragGap);
    }

    private const double DragGap = 40;

    /// <summary>
    /// This pane's part in the title bar: <paramref name="first"/> shows the Orbit icon; <paramref name="captionButtons"/> is the
    /// width kept free on the right for Windows' minimize/maximize/close (0 except in the rightmost pane).
    /// </summary>
    public void SetTitleBar(bool first, double captionButtons)
    {
        AppIcon.Visibility = first ? Visibility.Visible : Visibility.Collapsed;
        var m = new Thickness(first ? 2 : 6, 6, 6 + captionButtons, 0);
        if (TabRow.Margin != m) TabRow.Margin = m;
        FitTabStrip();
    }

    /// <summary>Bottom of the tab row: the height of the window's title bar area.</summary>
    public double TabRowBottom => TabRow.Margin.Top + TabRow.ActualHeight;

    private void AppIcon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Like a title bar icon: click shows the window menu (move, size, minimize...), double-click closes.
        if (Main == null) return;
        if (e.ClickCount == 2) { Main.Close(); return; }
        var p = AppIcon.PointToScreen(new Point(0, AppIcon.ActualHeight + 4));
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(AppIcon);
        SystemCommands.ShowSystemMenu(Main, new Point(p.X / dpi.DpiScaleX, p.Y / dpi.DpiScaleY));
        e.Handled = true;
    }

    /// <summary>Index a dropped tab goes to: before the first tab whose middle is right of the mouse.</summary>
    private int TabInsertIndex(DragEventArgs e)
    {
        var x = e.GetPosition(TabStrip).X;
        for (var i = 0; i < TabStrip.Items.Count; i++)
        {
            if (TabStrip.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            var left = c.TranslatePoint(new Point(0, 0), TabStrip).X;
            if (x < left + c.ActualWidth / 2) return i;
        }
        return TabStrip.Items.Count;
    }

    private void ShowTabMarker(int index)
    {
        double x;
        var count = TabStrip.Items.Count;
        if (count == 0) x = 0;
        else if (index < count && TabStrip.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement c)
            x = c.TranslatePoint(new Point(0, 0), TabMarkerCanvas).X - 2;
        else if (TabStrip.ItemContainerGenerator.ContainerFromIndex(count - 1) is FrameworkElement last)
            x = last.TranslatePoint(new Point(last.ActualWidth, 0), TabMarkerCanvas).X;
        else x = 0;
        Canvas.SetLeft(TabMarker, x);
        TabMarker.Visibility = Visibility.Visible;
    }

    // ---------- tab drag (reorder, other pane, split, new window) ----------

    private Point _tabDragStart;
    private TabViewModel? _tabDragTab;

    private void TabStrip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _tabDragTab = null;
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return; // close button
        if (ItemsControl.ContainerFromElement(TabStrip, e.OriginalSource as DependencyObject) is ListBoxItem { Content: TabViewModel t })
        {
            // Tab headers can't take focus (so the keyboard stays in the file list), and WPF only selects
            // list items that can, so select the tab here.
            if (Vm != null && Vm.SelectedTab != t) Vm.SelectedTab = t;
            _tabDragTab = t;
            _tabDragStart = e.GetPosition(this);
        }
    }

    private void TabStrip_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _tabDragTab == null) { _tabDragTab = null; return; }
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(p.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        var drag = new TabDrag(_tabDragTab, this);
        _tabDragTab = null;
        if (Vm != null) Vm.SelectedTab = drag.Tab;
        QueryContinueDragEventHandler onQuery = (_, q) => { if (q.EscapePressed) drag.Cancelled = true; };
        DragDrop.AddQueryContinueDragHandler(TabStrip, onQuery);
        try { DragDrop.DoDragDrop(TabStrip, new DataObject(TabDrag.Format, drag), DragDropEffects.Move); }
        finally { DragDrop.RemoveQueryContinueDragHandler(TabStrip, onQuery); }
        foreach (var pane in AllPanes()) pane.HideDragHints();
        // Dropped outside every Orbit window: the tab becomes a window of its own.
        if (!drag.Done && !drag.Cancelled && !NativeMouse.IsOverAppWindow(out var screen))
            MainWindow.TearOffTab(this, drag.Tab, screen);
    }

    private static IEnumerable<PaneView> AllPanes() =>
        Application.Current.Windows.OfType<MainWindow>().SelectMany(w => FindAll<PaneView>(w));

    private static IEnumerable<T> FindAll<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) yield return t;
            else foreach (var x in FindAll<T>(c)) yield return x;
        }
    }

    private void HideDragHints()
    {
        TabMarker.Visibility = Visibility.Collapsed;
        HideDropOverlay();
    }

    private enum PaneZone { None, Here, Left, Right }

    private PaneZone ZoneFor(DragEventArgs e, TabDrag drag)
    {
        if (Main == null || Vm == null) return PaneZone.None;
        var alone = drag.From == this && Vm.Tabs.Count == 1;
        if (!Main.IsDualPane && !alone)
        {
            var x = e.GetPosition(Frame).X;
            if (x < Frame.ActualWidth * 0.3) return PaneZone.Left;
            if (x > Frame.ActualWidth * 0.7) return PaneZone.Right;
        }
        return drag.From == this ? PaneZone.None : PaneZone.Here;
    }

    private void Pane_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(TabDrag.Format) is not TabDrag drag)
        {
            if (!e.Handled) { e.Effects = DragDropEffects.None; e.Handled = true; }
            return;
        }
        TabMarker.Visibility = Visibility.Collapsed;
        var zone = ZoneFor(e, drag);
        if (zone == PaneZone.None) HideDropOverlay();
        else
        {
            DropOverlay.HorizontalAlignment = zone switch { PaneZone.Left => HorizontalAlignment.Left, PaneZone.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Stretch };
            DropOverlay.Width = zone == PaneZone.Here ? double.NaN : Math.Max(0, Frame.ActualWidth / 2 - 12);
            DropOverlayText.Text = zone switch { PaneZone.Left => "Split: open on the left", PaneZone.Right => "Split: open on the right", _ => "Move tab here" };
            DropOverlay.Visibility = Visibility.Visible;
        }
        e.Effects = zone == PaneZone.None ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void Pane_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also fires when moving between child elements; only hide when the mouse really left the pane.
        var p = e.GetPosition(Frame);
        if (p.X < 0 || p.Y < 0 || p.X > Frame.ActualWidth || p.Y > Frame.ActualHeight) HideDragHints();
    }

    private void Pane_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(TabDrag.Format) is not TabDrag drag || Main == null) return;
        var zone = ZoneFor(e, drag);
        HideDragHints();
        e.Handled = true;
        if (zone == PaneZone.None) return;
        drag.Done = true;
        if (zone == PaneZone.Here) Main.MoveTabHere(drag.Tab, drag.From, this);
        else Main.SplitWithTab(drag.Tab, drag.From, this, left: zone == PaneZone.Left);
    }

    private void HideDropOverlay() => DropOverlay.Visibility = Visibility.Collapsed;

    // ---------- tab right-click menu ----------

    private void TabStrip_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Main is not { } main || Vm is not { } vm ||
            ItemsControl.ContainerFromElement(TabStrip, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: TabViewModel tab })
        {
            e.Handled = true;
            return;
        }
        var m = new ContextMenu();
        var index = vm.Tabs.IndexOf(tab);
        var solo = vm.Tabs.Count == 1;
        Add(m, "New tab", "\uE710", () => vm.AddTab(new WelcomeLocation()), "Ctrl+T");
        Add(m, "Duplicate tab", "\uE8C8", () => vm.AddTab(tab.Current, index: index + 1));
        if (tab.Current is FolderLocation)
        {
            var pinned = main.IsPinned(tab.Current);
            Add(m, pinned ? "Unpin from Quick access" : "Pin to Quick access", pinned ? "\uE77A" : "\uE718", () => main.TogglePin(tab.Current));
        }
        else if (tab.Current is TagLocation { Orbit: { } orbitId }) Add(m, "Edit Orbit…", "\uE70F", () => main.EditOrbit(orbitId));
        if (tab.Current is FolderLocation rf) Add(m, RulesMenuText(rf.Path), "\uE9F5", () => RulesDialog.Show(main, rf.Path));
        else if (tab.Current is TagLocation { IsEmpty: false } view) Add(m, "Save as Orbit…", "\uE710", () => main.NewOrbit(view));
        Add(m, "Reopen closed tab", "\uE7A7", () => main.ReopenTab(this), "Ctrl+Shift+T").IsEnabled = main.CanReopenTab;
        m.Items.Add(new Separator());
        if (main.IsDualPane) Add(m, "Move to other pane", "\uE89F", () => main.MoveTabToOtherPane(this, tab));
        else Add(m, "Split: move to a new pane", "\uE89F", () => main.MoveTabToOtherPane(this, tab)).IsEnabled = !solo;
        Add(m, "Move to new window", "\uE8A7", () => MainWindow.TearOffTab(this, tab)).IsEnabled = main.IsDualPane || !solo;
        m.Items.Add(new Separator());
        Add(m, "Close tab", "\uE711", () => main.CloseTab(this, tab), "Ctrl+W");
        Add(m, "Close other tabs", "\uE8BB", () => main.CloseOtherTabs(this, tab)).IsEnabled = !solo;
        Add(m, "Close tabs to the right", "\uE8BB", () => main.CloseOtherTabs(this, tab, onlyToTheRight: true)).IsEnabled = index < vm.Tabs.Count - 1;
        Add(m, main.IsDualPane ? "Close all tabs (closes this pane)" : "Close all tabs", "\uE8BB", () => main.CloseAllTabs(this));
        TabStrip.ContextMenu = m;
    }

    // ---------- navigation bar ----------

    private void Back_Click(object sender, RoutedEventArgs e) => Tab?.GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => Tab?.GoForward();
    private void Up_Click(object sender, RoutedEventArgs e) => Tab?.GoUp();
    private void Refresh_Click(object sender, RoutedEventArgs e) => Tab?.Refresh();

    private void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Crumb c) Tab?.Navigate(c.Target);
        e.Handled = true;
    }

    private void CrumbPanel_Click(object sender, MouseButtonEventArgs e)
    {
        if (e != null && e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
        AddressBox.Text = Tab?.AddressText ?? "";
        CrumbPanel.Visibility = Visibility.Hidden;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void CrumbScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Long paths: keep the end (current folder) visible.
        if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) CrumbScroll.ScrollToRightEnd();
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { EndAddressEdit(); FocusList(); }
        else if (e.Key == Key.Enter)
        {
            var text = Environment.ExpandEnvironmentVariables(AddressBox.Text.Trim().Trim('"'));
            EndAddressEdit();
            if (text.Length == 0) return;
            if (Directory.Exists(text)) Tab?.Navigate(new FolderLocation(Path.GetFullPath(text)));
            else if (Archives.IsArchive(text)) Tab?.Navigate(new ArchiveLocation(Path.GetFullPath(text), ""));
            else if (ArchivePathOf(text) is { } ap) Tab?.Navigate(ap);
            else if (File.Exists(text)) Shell.Open(text);
            else if (text.Equals("this pc", StringComparison.OrdinalIgnoreCase)) Tab?.Navigate(new HomeLocation());
            else if (text.Equals("home", StringComparison.OrdinalIgnoreCase)) Tab?.Navigate(new StartLocation());
            else Tab?.Navigate(new SearchLocation(text)); // not a path: search the whole PC
            FocusList();
        }
    }

    /// <summary>"C:\x\a.zip\docs" → inside a.zip at "docs".</summary>
    private static ArchiveLocation? ArchivePathOf(string text)
    {
        for (var p = Path.GetDirectoryName(text); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if (Archives.IsArchive(p)) return new ArchiveLocation(Path.GetFullPath(p), Archives.Normalize(text[p.Length..]));
        return null;
    }

    private void AddressBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndAddressEdit();

    private void EndAddressEdit()
    {
        AddressBox.Visibility = Visibility.Collapsed;
        CrumbPanel.Visibility = Visibility.Visible;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { if (Tab != null) Tab.SearchText = ""; FocusList(); }
        else if (e.Key == Key.Down || e.Key == Key.Enter) { FocusList(); if (List.Items.Count > 0 && List.SelectedIndex < 0) List.SelectedIndex = 0; }
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (sender is GridViewColumnHeader { Tag: string a } && a.StartsWith("attr:") && long.TryParse(a[5..], out var attr)) { Tab?.SortByAttribute(attr); return; }
        if (sender is not GridViewColumnHeader { Tag: string s } || !Enum.TryParse<SortColumn>(s, out var col)) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Tab?.SetThenBy(col); // Shift+click: sort by this second
        else Tab?.SortBy(col);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var col in Enum.GetValues<SortColumn>())
        {
            if (col == SortColumn.Attribute || (col == SortColumn.Location && Tab?.ShowLocationColumn != true)) continue;
            var mi = new MenuItem { Header = ColumnName(col), IsChecked = Tab?.SortColumn == col };
            mi.Click += (_, _) => Tab?.SortBy(col);
            menu.Items.Add(mi);
        }
        if (App.Settings.TagsInOneColumn != true)
            foreach (var a in Services.TagSort.SortedAttributes(App.Tags.GetAttributes()))
            {
                var id = a.Id;
                var mi = new MenuItem
                {
                    Header = a.Name.Replace("_", "__"),
                    IsChecked = Tab?.SortColumn == SortColumn.Attribute && Tab.SortAttribute == id,
                    Icon = new TagGlyph { Icon = a.Icon, Fill = TagBrushes.AttributeIcon, Width = 16, Height = 16 },
                };
                mi.Click += (_, _) => Tab?.SortByAttribute(id);
                menu.Items.Add(mi);
            }
        menu.Items.Add(new Separator());
        var dir = new MenuItem { Header = Tab?.SortDescending == true ? "Descending" : "Ascending", Icon = TagMenu.Glyph(Tab?.SortDescending == true ? "\uE74B" : "\uE74A") };
        dir.Click += (_, _) => { if (Tab != null) Tab.SortBy(Tab.SortColumn); };
        menu.Items.Add(dir);
        var then = new MenuItem { Header = "Then by" };
        var none = new MenuItem { Header = "(None)", IsChecked = Tab?.ThenBy == null };
        none.Click += (_, _) => Tab?.SetThenBy(null);
        then.Items.Add(none);
        foreach (var col in Enum.GetValues<SortColumn>())
        {
            if (col == Tab?.SortColumn || col == SortColumn.Attribute || (col == SortColumn.Location && Tab?.ShowLocationColumn != true)) continue;
            var mi = new MenuItem { Header = ColumnName(col) + (Tab?.ThenBy == col ? (Tab.ThenDescending ? "  ↓" : "  ↑") : ""), IsChecked = Tab?.ThenBy == col };
            mi.Click += (_, _) => Tab?.SetThenBy(col);
            then.Items.Add(mi);
        }
        then.ToolTip = "Tip: Shift+click a column header";
        menu.Items.Add(then);
        menu.Items.Add(GroupMenu());
        menu.IsOpen = true;
    }

    private string ColumnName(SortColumn c) => c switch
    {
        SortColumn.Modified => InRecycleBin ? "Date deleted" : "Date modified",
        SortColumn.Tags => "Attributes",
        _ => c.ToString(),
    };

    private void OnRulesChanged()
    {
        foreach (var i in Tab?.Items ?? []) i.RefreshRules();
        UpdateRulesColumn();
    }

    /// <summary>The Rules column shows when a folder in the list has rules.</summary>
    private void UpdateRulesColumn()
    {
        var any = Rules.All.Count > 0 && (Tab?.Items ?? []).Any(i => i.HasRules);
        if (any && RulesColumn.Width == 0) RulesColumn.Width = 80;
        else if (!any) RulesColumn.Width = 0;
    }

    private void RulesCell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ItemViewModel item } && Main is { } w) RulesDialog.Show(w, item.FullPath);
        e.Handled = true;
    }

    /// <summary>"Rules…" for a folder: "New rule…" where none apply yet, else how many.</summary>
    private static string RulesMenuText(string folder) =>
        Rules.For(folder).Concat(Rules.On(folder)).Distinct().Count() is var n && n > 0 ? $"Rules ({n})…" : "New rule for this folder…";

    private void More_Click(object sender, RoutedEventArgs e) => Main?.ShowMoreMenu((UIElement)sender);

    // ---------- selection / status ----------

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionText();
        Main?.OnSelectionChanged(this);
    }

    public IReadOnlyList<ItemViewModel> SelectedItems => Selected;

    public void UpdatePreviewButton(bool on) => PreviewToggle.IsChecked = on;

    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => Main?.TogglePreview();

    /// <summary>
    /// The toolbar's file operations only work on a selection: without one (or on a page like Welcome or Home, which has
    /// nothing to select) they're greyed out. Rename takes one item; nothing in the Recycle Bin can be renamed or tagged.
    /// </summary>
    private void UpdateCommandStates()
    {
        var count = Tab is { IsStartPage: false, IsWelcomePage: false } ? Selected.Count : 0;
        var recycled = Tab?.Current is RecycleBinLocation;
        // The Welcome page has nothing to act on: no toolbar. A collapsed bar raises no SizeChanged, so tell the window
        // (the sidebar sits just below the header) once the new layout is done.
        var bar = Tab?.IsWelcomePage == true ? Visibility.Collapsed : Visibility.Visible;
        if (CommandBar.Visibility != bar)
        {
            CommandBar.Visibility = bar;
            Dispatcher.BeginInvoke(() => HeaderHeightChanged?.Invoke(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        CutButton.IsEnabled = count > 0 && !recycled;
        CopyButton.IsEnabled = count > 0;
        RenameButton.IsEnabled = count == 1 && !recycled;
        DeleteButton.IsEnabled = count > 0;
        TagButton.IsEnabled = count > 0 && !recycled;
    }

    private void UpdateSelectionText()
    {
        UpdateCommandStates();
        var sel = Selected;
        if (sel.Count == 0) { SelectionText.Text = ""; return; }
        var bytes = sel.Where(i => !i.IsDirectory && i.Size > 0).Sum(i => i.Size);
        SelectionText.Text = $"{sel.Count:N0} selected" + (bytes > 0 ? "  ·  " + ItemViewModel.FormatSize(bytes) : "");
    }

    // ---------- keyboard ----------

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // rename box handles its own keys
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Enter when alt: Shell.ShowProperties(SelectedPaths); break;
            case Key.Enter: OpenSelection(ctrl ? OpenTarget.BackgroundTab : OpenTarget.Here); break;
            case Key.Back: Tab?.GoBack(); break;
            case Key.F2: StartRename(); break;
            case Key.Delete when InRecycleBin: DeleteRecycledForever(); break;
            case Key.R when ctrl && InRecycleBin: RestoreRecycled(); break;
            case Key.Delete: _ = DeleteSelection(permanent: shift); break;
            case Key.C when ctrl && shift: CopyPaths(); break;
            case Key.C when ctrl: Copy(cut: false); break;
            case Key.X when ctrl: Copy(cut: true); break;
            case Key.V when ctrl: _ = Paste(null); break;
            case Key.N when ctrl && shift: _ = NewFolder(); break;
            case Key.N when ctrl && alt: _ = NewFile(); break;
            case Key.G when ctrl: ShowTagFlyout(); break;
            case Key.E when ctrl && shift: _ = ExtractSelected(); break;
            case Key.D1 when ctrl && shift: SetView(224); break;
            case Key.D2 when ctrl && shift: SetView(128); break;
            case Key.D3 when ctrl && shift: SetView(72); break;
            case Key.D6 when ctrl && shift: SetView(0); break;
            case Key.Apps: return; // context menu key: handled by WPF
            default: return;
        }
        e.Handled = true;
    }

    // ---------- rename (inline) ----------

    public void StartRename()
    {
        if (!IsFileOpsLocation || List.SelectedItems.Count != 1 || List.SelectedItem is not ItemViewModel item || item.IsMissing) return;
        if (Path.GetPathRoot(item.FullPath) == item.FullPath) return; // drives
        List.ScrollIntoView(item);
        item.EditName = item.Name;
        item.IsRenaming = true;
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox tb || !(bool)e.NewValue) return;
        Dispatcher.BeginInvoke(() =>
        {
            tb.Focus();
            var name = tb.Text;
            var dot = (tb.DataContext as ItemViewModel)?.IsDirectory == true ? -1 : name.LastIndexOf('.');
            tb.Select(0, dot > 0 ? dot : name.Length);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ItemViewModel item }) return;
        if (e.Key == Key.Enter) { CommitRename(item); e.Handled = true; FocusList(); }
        else if (e.Key == Key.Escape) { item.IsRenaming = false; e.Handled = true; FocusList(); }
    }

    private void RenameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: ItemViewModel { IsRenaming: true } item }) CommitRename(item);
    }

    private void CommitRename(ItemViewModel item)
    {
        if (_committingRename || !item.IsRenaming) return;
        _committingRename = true;
        try
        {
            var newName = item.EditName.Trim();
            item.IsRenaming = false;
            if (newName.Length == 0 || newName == item.Name) return;
            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(Main!, "A file name can't contain any of these characters:  \\ / : * ? \" < > |", "Rename");
                return;
            }
            var dir = item.Location;
            var dest = Path.Combine(dir, newName);
            var caseOnly = dest.Equals(item.FullPath, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && Path.Exists(dest))
            {
                MessageBox.Show(Main!, $"There is already an item named \"{newName}\" here.", "Rename");
                return;
            }
            if (item.IsDirectory)
            {
                if (caseOnly)
                {
                    var tmp = dest + ".~rename";
                    Directory.Move(item.FullPath, tmp);
                    Directory.Move(tmp, dest);
                }
                else Directory.Move(item.FullPath, dest);
            }
            else File.Move(item.FullPath, dest);
            if (!Undo.FollowNewFolderRename(item.FullPath, dest)) Undo.Push(new RenameAction(item.FullPath, dest));
            AppEvents.RaiseFoldersChanged([dir]);
            SelectWhenLoaded(Tab, dest);
        }
        catch (Exception ex) { MessageBox.Show(Main!, ex.Message, "Rename"); }
        finally { _committingRename = false; }
    }

    // ---------- clipboard & file operations ----------

    private void Copy(bool cut)
    {
        if (Tab?.Current is ArchiveLocation arc)
        {
            if (!cut) _ = CopyFromArchive(arc);
            return;
        }
        var paths = SelectedPaths;
        if (paths.Count == 0 || !IsFileOpsLocation) return;
        Shell.SetClipboardFiles(paths, cut);
        Main?.MarkCut(cut ? paths : []);
    }

    private void CopyPaths()
    {
        var paths = SelectedPaths;
        if (paths.Count > 0) Shell.CopyText(string.Join(Environment.NewLine, paths));
    }

    private string? CurrentFolder => Tab?.FolderPath;

    public async Task Paste(string? intoFolder)
    {
        var dest = intoFolder ?? CurrentFolder;
        if (dest == null || Main == null) return;
        var clip = Shell.GetClipboardFiles();
        if (clip == null) return;
        var (files, cut) = clip.Value;
        var ok = await Undo.CopyOrMoveAsync(files, dest, move: cut, Main);
        if (cut && ok) { Clipboard.Clear(); Main.MarkCut([]); }
    }

    private async Task DeleteSelection(bool permanent)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0 || !IsFileOpsLocation || Main == null) return;
        if (paths.Any(p => Path.GetPathRoot(p) == p)) return;
        var index = List.SelectedIndex;
        if (permanent)
        {
            await Shell.DeleteAsync(paths, permanent: true, Main);
            AppEvents.RaiseFoldersChanged(paths.Select(Path.GetDirectoryName));
        }
        else await Undo.RecycleAsync(paths, Main);
        await Task.Delay(150);
        if (List.Items.Count > 0) { List.SelectedIndex = Math.Min(index, List.Items.Count - 1); FocusList(); }
    }

    public Task NewFolder() => NewItem("New folder", isFile: false);

    /// <summary>
    /// A new empty file, then rename it in place. With no extension ("New file") the whole name is selected, so you type
    /// any name and extension ("notes.md"); with one ("New file.txt") only the name part is.
    /// </summary>
    public Task NewFile(string extension = "") => NewItem("New file" + extension, isFile: true);

    /// <summary>Extensions offered under New → File. "Other" (any extension) is always there too.</summary>
    public static readonly (string Label, string Extension)[] NewFileTypes =
    [
        ("Text document", ".txt"), ("Markdown", ".md"), ("JSON", ".json"), ("PowerShell script", ".ps1"),
    ];

    private async Task NewItem(string name, bool isFile)
    {
        var folder = CurrentFolder;
        if (folder == null || Tab == null) return;
        try
        {
            var path = Shell.UniqueName(folder, name);
            if (isFile) new FileStream(path, FileMode.CreateNew).Dispose();
            else Directory.CreateDirectory(path);
            Undo.Push(new NewFolderAction(path, isFile));
            if (!string.IsNullOrEmpty(Tab.SearchText)) Tab.SearchText = "";
            await Tab.RefreshAsync();
            var item = Tab.Items.FirstOrDefault(i => i.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (item == null) return;
            List.SelectedItem = item;
            List.ScrollIntoView(item);
            StartRename();
        }
        catch (Exception ex) { MessageBox.Show(Main!, ex.Message, isFile ? "New file" : "New folder"); }
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e) => _ = NewFolder();
    private void Cut_Click(object sender, RoutedEventArgs e) => Copy(cut: true);
    private void Copy_Click(object sender, RoutedEventArgs e) => Copy(cut: false);
    private void Paste_Click(object sender, RoutedEventArgs e) => _ = Paste(null);
    private void Rename_Click(object sender, RoutedEventArgs e) => StartRename();
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (InRecycleBin) DeleteRecycledForever();
        else _ = DeleteSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    // ---------- tagging ----------

    private void TagButton_Click(object sender, RoutedEventArgs e)
    {
        if (Tab?.Current is ArchiveLocation) return;
        var sel = Selected;
        if (sel.Count == 0)
        {
            MessageBox.Show(Main!, "Select the files or folders first.", "Attributes");
            return;
        }
        var menu = TagMenu.BuildStandalone(Main!, sel);
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    public void ShowTagFlyout()
    {
        if (Tab?.Current is ArchiveLocation) return;
        var sel = Selected;
        if (sel.Count == 0 || Main == null) return;
        var menu = TagMenu.BuildStandalone(Main, sel);
        if (List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListViewItem c)
        {
            menu.PlacementTarget = c;
            menu.Placement = PlacementMode.Bottom;
            menu.HorizontalOffset = 30;
        }
        else menu.PlacementTarget = List;
        menu.IsOpen = true;
    }

    // ---------- context menu ----------

    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is ListViewItem c)
        {
            if (!c.IsSelected) { List.SelectedItems.Clear(); c.IsSelected = true; }
            c.Focus();
        }
        else if (e.OriginalSource is DependencyObject d && FindParent<ScrollBar>(d) == null && FindParent<GridViewColumnHeader>(d) == null)
            List.SelectedItems.Clear();
    }

    private void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Main == null || Tab == null) { e.Handled = true; return; }
        if (e.OriginalSource is DependencyObject d && (FindParent<GridViewColumnHeader>(d) != null || FindParent<ScrollBar>(d) != null))
        {
            e.Handled = true;
            return;
        }
        var sel = Selected;
        var screen = List.PointToScreen(Mouse.GetPosition(List));

        // Shift+right-click: straight to the Windows menu, like Explorer's extended menu.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            if (sel.Count > 0) ShellContextMenu.ShowForItems(Main, SelectedPaths, screen, extended: true);
            else if (CurrentFolder != null) ShellContextMenu.ShowForFolderBackground(Main, CurrentFolder, screen);
            return;
        }

        List.ContextMenu = InRecycleBin ? (sel.Count > 0 ? BuildRecycledItemMenu(sel) : BuildRecycleBinBackgroundMenu())
            : Tab.Current is ArchiveLocation arc
            ? (sel.Count > 0 ? BuildArchiveItemMenu(arc, sel) : BuildArchiveBackgroundMenu(arc))
            : sel.Count > 0 ? BuildItemMenu(sel, screen) : BuildBackgroundMenu(screen);
        if (List.ContextMenu.Items.Count == 0) e.Handled = true;
    }

    private ContextMenu BuildItemMenu(List<ItemViewModel> sel, Point screen)
    {
        var m = new ContextMenu();
        var first = sel[0];
        var anyDir = sel.Any(i => i.IsDirectory);
        var single = sel.Count == 1;
        var fileOps = IsFileOpsLocation;

        Add(m, "Open", "\uE8E5", () => OpenSelection(), "Enter").FontWeight = FontWeights.SemiBold;
        if (anyDir)
        {
            Add(m, "Open in new tab", "\uEC6C", () => OpenSelection(OpenTarget.BackgroundTab), "Ctrl+Enter");
            if (Main!.IsDualPane) Add(m, "Open in other pane", "\uE89F", () => OpenSelection(OpenTarget.OtherPane));
            Add(m, "Open in new window", "\uE8A7", () => OpenSelection(OpenTarget.NewWindow));
        }
        if (single && !first.IsDirectory) Add(m, "Open with…", "\uE7AC", () => Shell.OpenWith(first.FullPath));
        if (single && Archives.IsArchive(first.FullPath))
        {
            m.Items.Add(new Separator());
            if (!Path.GetExtension(first.FullPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                Add(m, "Open as folder", "\uE838", () => Tab?.Navigate(new ArchiveLocation(first.FullPath, "")));
            Add(m, "Extract here", "\uE8B7", () => _ = ExtractArchive(first.FullPath, newFolder: false), "Ctrl+Shift+E");
            Add(m, $"Extract to \"{Archives.StemOf(first.FullPath)}\\\"", "\uE8F4", () => _ = ExtractArchive(first.FullPath, newFolder: true));
        }
        if (Tab?.ShowLocationColumn == true && single) Add(m, "Open file location", "\uE838", () => OpenLocation(first));

        m.Items.Add(new Separator());
        m.Items.Add(TagMenu.Build(Main!, sel));
        m.Items.Add(new Separator());

        if (fileOps)
        {
            Add(m, "Cut", "\uE8C6", () => Copy(true), "Ctrl+X");
            Add(m, "Copy", "\uE8C8", () => Copy(false), "Ctrl+C");
            if (single && first.IsDirectory && Shell.GetClipboardFiles() != null)
                Add(m, "Paste into folder", "\uE77F", () => _ = Paste(first.FullPath));
            var compress = new MenuItem { Header = "Compress to", Icon = TagMenu.Glyph("\uE7B8") };
            Add(compress, "ZIP file", "\uE7B8", () => _ = CompressSelection("zip"));
            Add(compress, "7z file", "\uE7B8", () => _ = CompressSelection("7z"));
            m.Items.Add(compress);
        }
        Add(m, "Copy as path", "\uE62F", CopyPaths, "Ctrl+Shift+C");
        if (fileOps)
        {
            if (single) Add(m, "Rename", "\uE8AC", StartRename, "F2");
            Add(m, "Delete", "\uE74D", () => _ = DeleteSelection(false), "Del");
        }
        m.Items.Add(new Separator());

        if (single && first.IsDirectory)
        {
            var pinned = App.Settings.Pinned.Any(p => p.Equals(first.FullPath, StringComparison.OrdinalIgnoreCase));
            Add(m, pinned ? "Unpin from Quick access" : "Pin to Quick access", pinned ? "\uE77A" : "\uE718", () => Main!.TogglePin(first.FullPath));
            Add(m, RulesMenuText(first.FullPath), "\uE9F5", () => RulesDialog.Show(Main!, first.FullPath));
            Add(m, "Open in Terminal", "\uE756", () => Shell.OpenTerminal(first.FullPath));
        }
        var propPaths = SelectedPaths;
        Add(m, "Properties", "\uE946", () => Shell.ShowProperties(propPaths), "Alt+Enter");

        var sameParent = sel.Select(i => i.Location).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        if (sameParent && !sel.Any(i => i.IsMissing))
        {
            m.Items.Add(new Separator());
            var paths = SelectedPaths;
            Add(m, "Show more options", "\uE712", () => ShellContextMenu.ShowForItems(Main!, paths, screen), "Shift+Right-click");
        }
        return m;
    }

    private ContextMenu BuildBackgroundMenu(Point screen)
    {
        var m = new ContextMenu();
        var folder = CurrentFolder;
        if (folder != null)
        {
            Add(m, "New folder", "\uE8F4", () => _ = NewFolder(), "Ctrl+Shift+N");
            var newFile = new MenuItem { Header = "New file", Icon = TagMenu.Glyph("\uE8A5") };
            Add(newFile, "Any type… (type name and extension)", "\uE8AC", () => _ = NewFile(), "Ctrl+Alt+N");
            newFile.Items.Add(new Separator());
            foreach (var (label, ext) in NewFileTypes) Add(newFile, $"{label} ({ext})", "\uE8A5", () => _ = NewFile(ext));
            m.Items.Add(newFile);
            if (Shell.GetClipboardFiles() != null) Add(m, "Paste", "\uE77F", () => _ = Paste(null), "Ctrl+V");
            m.Items.Add(new Separator());
        }
        if (Undo.UndoText is { } undo) Add(m, undo, "\uE7A7", () => _ = Undo.UndoAsync(Main!), "Ctrl+Z");
        if (Undo.RedoText is { } redo) Add(m, redo, "\uE7A6", () => _ = Undo.RedoAsync(Main!), "Ctrl+Y");
        if (Undo.UndoText != null || Undo.RedoText != null) m.Items.Add(new Separator());
        Add(m, "Refresh", "\uE72C", () => Tab?.Refresh(), "F5");
        if (Tab?.Items.Any(i => i.IsDirectory) == true) Add(m, "Calculate folder sizes", "\uE9F9", () => _ = CalculateFolderSizes());
        var hidden = Add(m, "Show hidden items", "\uE7B3", () => Main!.ToggleHidden(), "Ctrl+H");
        hidden.IsChecked = App.Settings.ShowHidden;
        if (folder != null)
        {
            m.Items.Add(new Separator());
            var pinned = App.Settings.Pinned.Any(p => p.Equals(folder, StringComparison.OrdinalIgnoreCase));
            Add(m, pinned ? "Unpin from Quick access" : "Pin to Quick access", "\uE718", () => Main!.TogglePin(folder));
            Add(m, RulesMenuText(folder), "\uE9F5", () => RulesDialog.Show(Main!, folder));
            Add(m, "Open in Terminal", "\uE756", () => Shell.OpenTerminal(folder));
            Add(m, "Open in Windows Explorer", "\uEC50", () => Shell.OpenInWindowsExplorer(folder));
            Add(m, "Properties", "\uE946", () => Shell.ShowProperties(folder));
            m.Items.Add(new Separator());
            Add(m, "Show more options", "\uE712", () => ShellContextMenu.ShowForFolderBackground(Main!, folder, screen));
        }
        return m;
    }

    // ---------- Recycle Bin ----------

    private List<RecycledItemViewModel> SelectedRecycled => Selected.OfType<RecycledItemViewModel>().ToList();

    private ContextMenu BuildRecycledItemMenu(List<ItemViewModel> sel)
    {
        var m = new ContextMenu();
        Add(m, "Restore", "\uE777", RestoreRecycled, "Ctrl+R").FontWeight = FontWeights.SemiBold;
        if (sel.Count == 1 && !sel[0].IsDirectory) Add(m, "Open", "\uE8E5", () => OpenSelection(), "Enter");
        m.Items.Add(new Separator());
        m.Items.Add(TagMenu.Build(Main!, sel));
        m.Items.Add(new Separator());
        Add(m, "Delete permanently", "\uE74D", DeleteRecycledForever, "Del");
        m.Items.Add(new Separator());
        Add(m, "Refresh", "\uE72C", () => Tab?.Refresh(), "F5");
        if (Tab?.Items.Count > 0) Add(m, "Empty Recycle Bin", "\uE74D", EmptyRecycleBin);
        return m;
    }

    private ContextMenu BuildRecycleBinBackgroundMenu()
    {
        var m = new ContextMenu();
        Add(m, "Refresh", "\uE72C", () => Tab?.Refresh(), "F5");
        if (Tab?.Items.Count > 0) Add(m, "Empty Recycle Bin", "\uE74D", EmptyRecycleBin);
        return m;
    }

    /// <summary>Puts the selected items back where they were deleted from; then shows where they went.</summary>
    public void RestoreRecycled()
    {
        var sel = SelectedRecycled;
        if (sel.Count == 0 || Main == null) return;
        var failed = new List<string>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in sel)
        {
            try { folders.Add(Path.GetDirectoryName(RecycleBinItems.Restore(r.Item))!); }
            catch (Exception ex) { failed.Add($"{r.Name}: {ex.Message}"); }
        }
        AppEvents.RaiseFoldersChanged(folders);
        AppEvents.RaiseTagsChanged(); // restored items count towards their tags again
        Tab?.Refresh();
        if (failed.Count > 0) MessageBox.Show(Main, "Couldn't restore:\n" + string.Join("\n", failed), "Restore", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void DeleteRecycledForever()
    {
        var sel = SelectedRecycled;
        if (sel.Count == 0 || Main == null) return;
        var what = sel.Count == 1 ? $"\"{sel[0].Name}\"" : $"these {sel.Count} items";
        if (!App.IsTestRun && MessageBox.Show(Main, $"Delete {what} permanently? This can't be undone.", "Delete permanently",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var index = List.SelectedIndex;
        var failed = new List<string>();
        foreach (var r in sel)
        {
            try { RecycleBinItems.DeleteForever(r.Item); }
            catch (Exception ex) { failed.Add($"{r.Name}: {ex.Message}"); }
        }
        _ = RefreshAndSelect(index);
        if (failed.Count > 0) MessageBox.Show(Main, "Couldn't delete:\n" + string.Join("\n", failed), "Delete", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task RefreshAndSelect(int index)
    {
        if (Tab == null) return;
        await Tab.RefreshAsync();
        if (List.Items.Count > 0) { List.SelectedIndex = Math.Min(Math.Max(index, 0), List.Items.Count - 1); FocusList(); }
    }

    /// <summary>Empties the Recycle Bin on every drive (Windows asks first).</summary>
    public void EmptyRecycleBin()
    {
        if (Main == null) return;
        RecycleBinItems.Empty(new System.Windows.Interop.WindowInteropHelper(Main).Handle);
        Tab?.Refresh();
    }

    // ---------- command palette ----------

    /// <summary>What this pane offers the command palette, given its location and selection.</summary>
    public IEnumerable<PaletteCommand> PaletteCommands()
    {
        var sel = Selected;
        var any = sel.Count > 0;
        var files = IsFileOpsLocation;
        var arc = Tab?.Current as ArchiveLocation;
        const string F = "File", V = "View", N = "Go";

        yield return new("Open", "\uE8E5", () => OpenSelection(), "Enter", F, any);
        yield return new("Restore from Recycle Bin", "\uE777", RestoreRecycled, "Ctrl+R", F, any && InRecycleBin);
        yield return new("Empty Recycle Bin", "\uE74D", EmptyRecycleBin, null, F, InRecycleBin);
        yield return new("Open in new tab", "\uEC6C", () => OpenSelection(OpenTarget.BackgroundTab), "Ctrl+Enter", F, sel.Any(i => i.IsDirectory));
        yield return new("Open in the other pane", "\uE89F", () => OpenSelection(OpenTarget.OtherPane), null, F, sel.Any(i => i.IsDirectory));
        yield return new("New folder", "\uE8F4", () => _ = NewFolder(), "Ctrl+Shift+N", F, files);
        yield return new("New file (any type)", "\uE8A5", () => _ = NewFile(), "Ctrl+Alt+N", F, files);
        foreach (var (label, ext) in NewFileTypes)
            yield return new($"New file: {label} ({ext})", "\uE8A5", () => _ = NewFile(ext), null, F, files);
        yield return new("Rename", "\uE8AC", StartRename, "F2", F, files && sel.Count == 1);
        yield return new("Cut", "\uE8C6", () => Copy(true), "Ctrl+X", F, files && any);
        yield return new("Copy", "\uE8C8", () => Copy(false), "Ctrl+C", F, any);
        yield return new("Paste", "\uE77F", () => _ = Paste(null), "Ctrl+V", F, files && Shell.GetClipboardFiles() != null);
        yield return new("Copy path", "\uE62F", CopyPaths, "Ctrl+Shift+C", F, any);
        yield return new("Delete (to Recycle Bin)", "\uE74D", () => _ = DeleteSelection(false), "Del", F, files && any);
        yield return new("Delete permanently", "\uE74D", () => _ = DeleteSelection(true), "Shift+Del", F, files && any);
        yield return new("Properties", "\uE946", () => Shell.ShowProperties(SelectedPaths), "Alt+Enter", F, any && arc == null);
        yield return new("Select all", "\uE8B3", () => { FocusList(); List.SelectAll(); }, "Ctrl+A", F);
        yield return new("Set attributes on the selection…", "\uE8EC", ShowTagFlyout, "Ctrl+G", F, any && arc == null);
        yield return new("Compress to ZIP", "\uE7B8", () => _ = CompressSelection("zip"), null, F, files && any);
        yield return new("Compress to 7z", "\uE7B8", () => _ = CompressSelection("7z"), null, F, files && any);
        yield return new("Extract here", "\uE8B7", () => _ = ExtractSelected(), "Ctrl+Shift+E", F, sel.Any(i => !i.IsDirectory && Archives.IsArchive(i.FullPath)));
        if (arc != null) yield return new("Extract all", "\uE8B7", () => _ = ExtractArchive(arc.Archive, newFolder: false), null, F);
        yield return new("Calculate folder sizes", "\uE9F9", () => _ = CalculateFolderSizes(), null, F, Tab?.Current is FolderLocation or SearchLocation or TagLocation);

        foreach (var v in Views) yield return new("View: " + v.Name, v.Glyph, () => SetView(v.Size), v.Keys, V);
        foreach (var g in Enum.GetValues<GroupBy>().Where(g => g != GroupBy.Attribute))
            yield return new("Group by: " + Grouping.Label(g), "\uF168", () => Tab?.SetGroupBy(g), null, V, g != GroupBy.Location || Tab?.ShowLocationColumn == true);
        if (Tab?.GroupBy == GroupBy.Attribute)
            foreach (var a in Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).Where(a => a.Id != Tab.GroupAttribute))
            {
                var id = a.Id;
                yield return new((Tab.GroupAttributes.Contains(id) ? "Stop grouping by: " : "Also group by: ") + a.Name, "\uF168", () => Tab?.ToggleGroupLevel(id), null, V);
            }
        foreach (var a in Services.TagSort.SortedAttributes(App.Tags.GetAttributes()))
        {
            var id = a.Id;
            yield return new("Group by: " + a.Name, "\uF168", () => Tab?.SetGroupBy(GroupBy.Attribute, id), null, V);
        }
        foreach (var c in Enum.GetValues<SortColumn>().Where(c => c != SortColumn.Attribute))
            yield return new("Sort by: " + ColumnName(c), "\uE8CB", () => Tab?.SortBy(c), null, V, c != SortColumn.Location || Tab?.ShowLocationColumn == true);
        if (!App.Settings.TagsInOneColumn)
            foreach (var a in Services.TagSort.SortedAttributes(App.Tags.GetAttributes()))
            {
                var id = a.Id;
                yield return new("Sort by: " + a.Name, "\uE8CB", () => Tab?.SortByAttribute(id), null, V);
            }
        yield return new(App.Settings.TagsInOneColumn ? "Give each attribute its own column" : "Show all attributes in one column", "\uE8A4", ToggleTagColumns, null, V);
        yield return new("Use this view for all folders", "\uE8A9", () => Tab?.UseViewEverywhere(), null, V);

        yield return new("Back", "\uE72B", () => Tab?.GoBack(), "Alt+Left", N, Tab?.CanGoBack == true);
        yield return new("Forward", "\uE72A", () => Tab?.GoForward(), "Alt+Right", N, Tab?.CanGoForward == true);
        yield return new("Up", "\uE74A", () => Tab?.GoUp(), "Alt+Up", N, Tab?.CanGoUp == true);
        yield return new("Refresh", "\uE72C", () => Tab?.Refresh(), "F5", N);
        yield return new("Type a path", "\uE8DA", FocusAddress, "Ctrl+L", N);
        yield return new("Search here", "\uE721", FocusSearch, "Ctrl+F", N);
        if (Tab?.FolderPath is { } folder)
        {
            yield return new("Open in Windows Explorer", "\uEC50", () => Shell.OpenInWindowsExplorer(folder), null, N);
            yield return new("Open terminal here", "\uE756", () => Shell.OpenTerminal(folder), null, N);
        }
    }

    // ---------- folder sizes ----------

    private CancellationTokenSource? _sizesCts;

    public async Task CalculateFolderSizes()
    {
        if (Tab == null || Main == null) return;
        _sizesCts?.Cancel();
        var cts = _sizesCts = new CancellationTokenSource();
        var tab = Tab;
        var folders = tab.Items.Where(i => i.IsDirectory && !i.IsMissing && Path.GetPathRoot(i.FullPath) != i.FullPath).ToList();
        if (folders.Count == 0) return;
        var byPath = folders.GroupBy(i => i.FullPath.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        await Main.RunBusy($"Calculating {folders.Count} folder size{(folders.Count == 1 ? "" : "s")}…", () =>
        {
            FolderSizes.CalculateAsync(byPath.Keys.ToList(), (path, size) =>
                Dispatcher.BeginInvoke(() =>
                {
                    foreach (var i in byPath[path]) i.SetFolderSize(size);
                }), cts.Token).Wait();
            return true;
        });
        if (!cts.IsCancellationRequested && (tab.SortColumn == SortColumn.Size || tab.ThenBy == SortColumn.Size)) tab.Resort();
    }

    // ---------- archives ----------

    private ContextMenu BuildArchiveItemMenu(ArchiveLocation arc, List<ItemViewModel> sel)
    {
        var m = new ContextMenu();
        Add(m, "Open", "\uE8E5", () => OpenSelection(), "Enter").FontWeight = FontWeights.SemiBold;
        if (sel.Count == 1 && sel[0].IsDirectory) Add(m, "Open in new tab", "\uEC6C", () => OpenSelection(OpenTarget.BackgroundTab));
        m.Items.Add(new Separator());
        var archiveDir = Path.GetDirectoryName(arc.Archive)!;
        Add(m, $"Extract to \"{Path.GetFileName(archiveDir.TrimEnd('\\'))}\"", "\uE8B7", () => _ = ExtractFromArchive(arc, sel, archiveDir));
        if (Main?.OtherPane(this)?.Tab?.FolderPath is { } other)
            Add(m, "Extract to the other pane", "\uE89F", () => _ = ExtractFromArchive(arc, sel, other));
        Add(m, "Copy", "\uE8C8", () => Copy(false), "Ctrl+C");
        return m;
    }

    private ContextMenu BuildArchiveBackgroundMenu(ArchiveLocation arc)
    {
        var m = new ContextMenu();
        Add(m, "Extract all here", "\uE8B7", () => _ = ExtractArchive(arc.Archive, newFolder: false));
        Add(m, $"Extract all to \"{Archives.StemOf(arc.Archive)}\\\"", "\uE8F4", () => _ = ExtractArchive(arc.Archive, newFolder: true));
        m.Items.Add(new Separator());
        Add(m, "Refresh", "\uE72C", () => Tab?.Refresh(), "F5");
        return m;
    }

    private async Task OpenFromArchive(ArchiveLocation arc, List<ItemViewModel> items)
    {
        var inner = items.Select(i => arc.InnerOf(i.FullPath)).ToList();
        var paths = await Main!.RunBusy("Opening…", () => Archives.ExtractToTemp(arc.Archive, inner, arc.Inner));
        foreach (var p in paths ?? []) Shell.Open(p);
    }

    private async Task CopyFromArchive(ArchiveLocation arc)
    {
        var inner = Selected.Select(i => arc.InnerOf(i.FullPath)).ToList();
        if (inner.Count == 0) return;
        var paths = await Main!.RunBusy("Extracting…", () => Archives.ExtractToTemp(arc.Archive, inner, arc.Inner));
        if (paths is { Count: > 0 }) Shell.SetClipboardFiles(paths, cut: false);
    }

    private async Task ExtractFromArchive(ArchiveLocation arc, List<ItemViewModel> items, string destDir)
    {
        var inner = items.Select(i => arc.InnerOf(i.FullPath)).ToList();
        List<string> Work() => Archives.Extract(arc.Archive, inner, destDir, arc.Inner);
        var created = await Main!.RunBusy($"Extracting from {Path.GetFileName(arc.Archive)}…", Work);
        if (created is not { Count: > 0 }) return;
        Undo.Push(new CreatedAction($"extract from \"{Path.GetFileName(arc.Archive)}\"", created, Work));
        AppEvents.RaiseFoldersChanged([destDir]);
    }

    /// <summary>Ctrl+Shift+E: extract every selected archive "here".</summary>
    private async Task ExtractSelected()
    {
        foreach (var a in Selected.Where(i => !i.IsDirectory && Archives.IsArchive(i.FullPath)).ToList())
            await ExtractArchive(a.FullPath, newFolder: false);
    }

    public async Task ExtractArchive(string archive, bool newFolder)
    {
        var name = Path.GetFileName(archive);
        List<string> Work() => newFolder ? Archives.ExtractToNewFolder(archive) : Archives.ExtractSmart(archive);
        var created = await Main!.RunBusy($"Extracting {name}…", Work);
        if (created is not { Count: > 0 }) return;
        Undo.Push(new CreatedAction($"extract of \"{name}\"", created, Work));
        AppEvents.RaiseFoldersChanged([Path.GetDirectoryName(archive)]);
        if (Tab?.Current is FolderLocation) SelectWhenLoaded(Tab, created[0]);
    }

    public async Task CompressSelection(string format)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0 || !IsFileOpsLocation) return;
        var dest = await Main!.RunBusy($"Compressing {paths.Count} item{(paths.Count == 1 ? "" : "s")}…", () => Archives.Compress(paths, format));
        if (dest == null) return;
        Undo.Push(new CreatedAction($"compress to \"{Path.GetFileName(dest)}\"", [dest], () => [Archives.Compress(paths, format)]));
        AppEvents.RaiseFoldersChanged([Path.GetDirectoryName(dest)]);
        if (Tab?.Current is FolderLocation f && string.Equals(f.Path.TrimEnd('\\'), Path.GetDirectoryName(dest), StringComparison.OrdinalIgnoreCase))
            SelectWhenLoaded(Tab, dest);
    }

    private static MenuItem Add(ItemsControl menu, string header, string glyph, Action action, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, Icon = TagMenu.Glyph(glyph), InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => action();
        menu.Items.Add(mi);
        return mi;
    }

    // ---------- drag and drop ----------

    private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(List);
        _dragItem = null;
        _pendingSingleSelect = null;
        if (e.OriginalSource is DependencyObject d && FindParent<TextBox>(d) != null) return;
        if (ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is not ListViewItem { Content: ItemViewModel item } c)
        {
            // Empty space: start a box selection (not on scroll bars or column headers).
            if (e.OriginalSource is DependencyObject o && (FindParent<ScrollBar>(o) != null || FindParent<GridViewColumnHeader>(o) != null)) return;
            if (e.ClickCount != 1 || Tab?.Current is HomeLocation) return; // box selection works in the Recycle Bin too
            _marquee = new Marquee(List, e.GetPosition(List), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            List.Focus();
            List.CaptureMouse();
            e.Handled = true;
            return;
        }
        _dragItem = item;
        // Clicking an already-selected item in a multi-selection: keep the selection so it can be dragged.
        if (c.IsSelected && List.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
        {
            _pendingSingleSelect = item;
            c.Focus();
            e.Handled = true;
        }
    }

    private Marquee? _marquee;

    private void EndMarquee(bool clearIfClick)
    {
        if (_marquee == null) return;
        var m = _marquee;
        _marquee = null;
        m.End();
        if (List.IsMouseCaptured) List.ReleaseMouseCapture();
        if (clearIfClick && !m.Moved && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) List.SelectedItems.Clear();
    }

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_marquee != null) { EndMarquee(clearIfClick: true); e.Handled = true; return; }
        if (_pendingSingleSelect != null)
        {
            List.SelectedItems.Clear();
            List.SelectedItem = _pendingSingleSelect;
            _pendingSingleSelect = null;
        }
        _dragItem = null;
    }

    private void List_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_marquee != null)
        {
            if (e.LeftButton != MouseButtonState.Pressed) EndMarquee(clearIfClick: false);
            else _marquee.Update(e.GetPosition(List));
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _dragItem.IsRenaming) return;
        var p = e.GetPosition(List);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var paths = SelectedPaths;
        if (paths.Count == 0 || Tab?.Current is HomeLocation or RecycleBinLocation) return;
        _pendingSingleSelect = null;
        _dragItem = null;
        if (Tab?.Current is ArchiveLocation arc)
        {
            // Dragging out of an archive: extract to a temp folder first, then drag those files (copy only).
            try { paths = Archives.ExtractToTemp(arc.Archive, Selected.Select(i => arc.InnerOf(i.FullPath)).ToList(), arc.Inner); }
            catch (Exception ex) { MessageBox.Show(Main!, ex.Message, "Extract"); return; }
            if (paths.Count > 0) DragDrop.DoDragDrop(List, new DataObject(DataFormats.FileDrop, paths.ToArray()), DragDropEffects.Copy);
            return;
        }
        var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
        // The row under the mouse travels with it (with a count when several are selected).
        var row = ItemsControl.ContainerFromElement(List, Mouse.DirectlyOver as DependencyObject) as FrameworkElement
                  ?? List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) as FrameworkElement;
        using (DragGhost.Start(row, List, paths.Count))
            DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    /// <summary>Folder a drop lands in: the folder under the mouse, else the current folder.</summary>
    private string? DropTarget(DragEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is ListViewItem { Content: ItemViewModel { IsDirectory: true, IsMissing: false } dir })
            return dir.FullPath;
        return CurrentFolder;
    }

    public static DragDropEffects DecideEffect(DragEventArgs e, string? targetDir)
    {
        if (targetDir == null || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return DragDropEffects.None;
        if (files.Any(f => f.TrimEnd('\\').Equals(targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None;
        if (files.All(f => string.Equals(Path.GetDirectoryName(f.TrimEnd('\\')), targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            return e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey)) return DragDropEffects.Copy;
        if (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) return DragDropEffects.Move;
        var sameDrive = string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(targetDir), StringComparison.OrdinalIgnoreCase);
        return sameDrive ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    public static async Task DoDrop(Window owner, DragEventArgs e, string targetDir)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var effect = DecideEffect(e, targetDir);
        if (effect == DragDropEffects.None) return;
        await Undo.CopyOrMoveAsync(files, targetDir, move: effect == DragDropEffects.Move, owner);
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDrag.Format)) return; // tabs are handled by the pane
        e.Effects = DecideEffect(e, DropTarget(e));
        e.Handled = true;
    }

    private void List_DragLeave(object sender, DragEventArgs e) { }

    private async void List_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDrag.Format)) return; // tabs are handled by the pane
        var target = DropTarget(e);
        if (target == null || Main == null) return;
        e.Handled = true;
        await DoDrop(Main, e, target);
    }

    private void Crumb_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDrag.Format)) return; // tabs are handled by the pane
        e.Effects = (sender as FrameworkElement)?.DataContext is Crumb { Target: FolderLocation f } ? DecideEffect(e, f.Path) : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Crumb_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDrag.Format)) return; // tabs are handled by the pane
        if ((sender as FrameworkElement)?.DataContext is Crumb { Target: FolderLocation f } && Main != null)
        {
            e.Handled = true;
            await DoDrop(Main, e, f.Path);
        }
    }

    public static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}

/// <summary>What travels with a dragged tab.</summary>
public sealed class TabDrag(TabViewModel tab, PaneView from)
{
    public const string Format = "Orbit.Tab";
    public TabViewModel Tab { get; } = tab;
    public PaneView From { get; } = from;
    public bool Done { get; set; }
    public bool Cancelled { get; set; }
}

internal static class NativeMouse
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);

    /// <summary>True when the mouse is over one of this app's windows. Gives the cursor position in device pixels.</summary>
    public static bool IsOverAppWindow(out Point screen)
    {
        GetCursorPos(out var p);
        screen = new Point(p.X, p.Y);
        var root = GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */);
        return Application.Current.Windows.OfType<Window>()
            .Any(w => new System.Windows.Interop.WindowInteropHelper(w).Handle == root);
    }
}
