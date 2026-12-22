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

/// <summary>One pane: its tab strip, the selected tab's path bar, an Orbit's header, and the details list or icon view (or the Home or Welcome page).</summary>
public partial class PaneView : UserControl
{
    /// <summary>Icon view tile sizes, smallest to largest. Cmd+mouse wheel steps through them (and below the first, to details).</summary>
    public static readonly int[] IconSizes = [48, 72, 96, 128, 176, 224];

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
        MoreButton.Click += (_, _) => Window?.ShowMoreMenu(MoreButton);
        PreviewButton.Click += (_, _) => Window?.TogglePreview();
        ToolTip.SetTip(PreviewButton, $"Show or hide the preview pane ({(Mac ? "Option" : "Alt")}+P)");
        // The tab row is the title bar: what isn't a tab or a button drags the window.
        TabRow.AddHandler(PointerPressedEvent, (_, e) => { if (!e.Handled) Window?.TitleBarPressed(e); }, RoutingStrategies.Bubble);
        TabRow.SizeChanged += (_, _) => FitTabStrip();
        TagCatalog.Changed += OnTagsChanged;
        Orbits.Changed += UpdateOrbitHeader;
        Rules.Changed += UpdateRulesColumn;
        DetachedFromVisualTree += (_, _) => { TagCatalog.Changed -= OnTagsChanged; Orbits.Changed -= UpdateOrbitHeader; Rules.Changed -= UpdateRulesColumn; };
        AttachedToVisualTree += (_, _) =>
        {
            TagCatalog.Changed -= OnTagsChanged; TagCatalog.Changed += OnTagsChanged;
            Orbits.Changed -= UpdateOrbitHeader; Orbits.Changed += UpdateOrbitHeader;
            Rules.Changed -= UpdateRulesColumn; Rules.Changed += UpdateRulesColumn;
        };
        OrbitEdit.Click += (_, _) => { if (_tab?.Current.OrbitId is { } id) Window?.EditOrbit(id); };
        Grid.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) is { Tag: "rules", DataContext: ItemViewModel i } && Window != null) _ = RulesDialog.Show(Window, i.FullPath);
        });

        // Address bar
        PathBox.AddHandler(KeyDownEvent, OnPathKeyDown, RoutingStrategies.Tunnel);
        PathBox.LostFocus += (_, _) => { _tab?.ResetPathText(); EditPath(false); };
        AddressField.PointerPressed += (_, e) =>
        {
            if (!PathBox.IsVisible && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { FocusPathBar(); e.Handled = true; }
        };
        CrumbList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { DataContext: TabViewModel.Crumb c }) { _tab?.Navigate(c.Target); FocusList(); }
        });
        // A long path keeps its end in view.
        CrumbScroller.ScrollChanged += (_, e) => { if (e.ExtentDelta != default || e.ViewportDelta != default) CrumbScroller.Offset = new Vector(CrumbScroller.Extent.Width, 0); };

        // Command bar
        NewFolderButton.Click += (_, _) => AskNewFolder();
        CutButton.Click += (_, _) => CopySelection(cut: true);
        CopyButton.Click += (_, _) => CopySelection(cut: false);
        PasteButton.Click += (_, _) => Paste();
        RenameButton.Click += (_, _) => { if (SelectedItems() is [var one]) AskRename(one); };
        DeleteButton.Click += (_, _) => { if (_tab?.IsTrash == true) DeleteSelectionForever(); else if (SelectedItems() is { Count: > 0 } sel) _tab?.MoveToTrash(sel); };
        AttributesButton.Click += (_, _) => ShowAttributesMenu(AttributesButton);
        SortButton.Click += (_, _) => ShowSortMenu();
        ViewButton.Click += (_, _) => ShowViewMenu();

        // Search box. Tunnel: before the text box takes the keys itself.
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        ClearSearch.Click += (_, _) => { if (_tab != null) _tab.SearchText = ""; FocusList(); };

        // Home page
        StartPage.NavigateRequested += (loc, background) =>
        {
            if (background) _pane?.AddTab(loc, select: false);
            else { _tab?.Navigate(loc); FocusList(); }
        };
        StartPage.RevealRequested += ShowInFolder;

        WelcomePage.NavigateRequested += loc => { _tab?.Navigate(loc); FocusList(); };
        WelcomePage.WindowRequested += () => Window;

        // Details list
        Grid.SelectionChanged += (_, _) => SyncSelection();
        Grid.DoubleTapped += OnDoubleTapped;
        Grid.ContextRequested += OnListContextRequested;
        Grid.Sorting += OnGridSorting;
        Grid.LoadingRow += (_, e) =>
        {
            (e.Row.DataContext as ItemViewModel)?.EnsureIcon();
            e.Row.Bind(OpacityProperty, new Avalonia.Data.Binding(nameof(ItemViewModel.ItemOpacity)));
        };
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
        IconList.SizeChanged += (_, _) => { foreach (var c in IconList.GetRealizedContainers()) if (c.Classes.Contains("header")) c.Width = HeadingWidth; };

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
    private static double TrafficLights => OperatingSystem.IsMacOS() ? 72 : 0;
    private static double CaptionButtons => OperatingSystem.IsWindows() ? 140 : 0;
    /// <summary>Empty space kept free at the end of the tab row, to drag the window by.</summary>
    private const double DragGap = 40;

    /// <summary>This pane's part in the title bar: the first shows the Orbit icon after the traffic lights.</summary>
    public void SetTitleBar(bool first, bool last)
    {
        AppIcon.IsVisible = first;
        TabRowGrid.Margin = new Thickness(first ? TrafficLights + 2 : 6, 6, 6 + (last ? CaptionButtons : 0), 0);
        FitTabStrip();
    }

    /// <summary>Keeps the list, its frame and the status bar clear of the sidebar (the first pane spans it, under its header) and of the preview.</summary>
    public void SetInset(double left, double right)
    {
        BodyFrame.Margin = new Thickness(left, 6, right, 8);
        ListHost.Margin = new Thickness(left + 1, 7, right + 1, 0);
        StatusBar.Margin = new Thickness(left + 12, 4, right + 12, 14);
    }

    /// <summary>How far down the header (tabs, navigation, commands) goes: the sidebar and preview start below it.</summary>
    public double HeaderHeight => 82 + (CommandBar.IsVisible ? 39 : 0);
    public event Action? HeaderHeightChanged;

    /// <summary>One of two panes: the active one gets an accent frame.</summary>
    public void SetDual(bool dual) => Classes.Set("dual", dual);

    public void ShowPreviewState(bool on) => PreviewButton.IsChecked = on;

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
        UpdateRulesColumn();
        UpdateColumns();
        UpdateOrbitHeader();
        UpdateCommands();
        ShowError();
        EditPath(false);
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
                UpdateRulesColumn();
                UpdateColumns();
                UpdateOrbitHeader();
                break;
            case nameof(TabViewModel.IconSize):
                ApplyViewMode();
                ShowItems();
                break;
            case nameof(TabViewModel.GroupBy):
            case nameof(TabViewModel.GroupAttributes):
                UpdateOrbitHeader();
                break;
            case nameof(TabViewModel.Current):
                UpdateOrbitHeader();
                UpdateCommands();
                EditPath(false);
                Window?.PreviewSelection(this);
                break;
            case nameof(TabViewModel.IsPage):
                ApplyViewMode();
                break;
            case nameof(TabViewModel.IsLoading):
                ShowEmptyText();
                UpdateCommands();
                break;
            case nameof(TabViewModel.Error):
                ShowError();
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
        var page = _tab?.IsPage == true;
        Grid.IsVisible = size == 0 && !page;
        IconList.IsVisible = size > 0 && !page;
        StartPage.IsVisible = _tab?.IsStartPage == true;
        WelcomePage.IsVisible = _tab?.IsWelcomePage == true;
        SortButton.IsEnabled = ViewButton.IsEnabled = !page;
        // The Welcome page has no use for the commands.
        var bar = _tab?.IsWelcomePage != true;
        if (CommandBar.IsVisible != bar) { CommandBar.IsVisible = bar; HeaderHeightChanged?.Invoke(); }
        UpdateCommands();
        if (size > 0)
        {
            IconList.Resources["TileSize"] = (double)size;
            IconList.Resources["TileWidth"] = (double)Math.Max(size + 24, 104);
        }
        ViewIcon.Kind = size == 0 ? "details" : "icons";
        if (hadFocus) Dispatcher.UIThread.Post(FocusList, DispatcherPriority.Input);
        if (sel.Count > 0) Dispatcher.UIThread.Post(() => Reselect(sel));
    }

    /// <summary>Puts the tab's items in the visible list: grouped in the details list, with headings in the icon view.</summary>
    private void ShowItems()
    {
        var items = _tab?.Items;
        ShowEmptyText();
        var levels = items is { Count: > 0 } ? items[0].Groups.Count : 0;
        var grouped = levels > 0;
        Grid.Classes.Set("group1", levels == 1);
        Grid.Classes.Set("group2", levels > 1);
        ShowError();
        if (IsIconView)
        {
            Grid.ItemsSource = null;
            if (items == null) { IconList.ItemsSource = null; return; }
            if (!grouped) IconList.ItemsSource = items;
            else
            {
                // The items come sorted by group: a heading wherever a level's group changes (and then for the levels inside it).
                var list = new List<object>();
                for (var n = 0; n < items.Count; n++)
                {
                    var groups = items[n].Groups;
                    var from = n == 0 ? 0 : Same(items[n - 1].Groups, groups);
                    for (var level = from; level < levels; level++)
                    {
                        var end = n + 1;
                        while (end < items.Count && Same(groups, items[end].Groups) > level) end++;
                        list.Add(new GroupHeader(groups[level], end - n));
                    }
                    list.Add(items[n]);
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
                for (var level = 0; level < levels; level++) view.GroupDescriptions.Add(new GroupLevel(level));
                Grid.ItemsSource = view;
            }
        }
    }

    /// <summary>How many levels, from the outside, two rows share a group on.</summary>
    private static int Same(IReadOnlyList<GroupKey> a, IReadOnlyList<GroupKey> b)
    {
        var n = 0;
        while (n < a.Count && n < b.Count && a[n].Equals(b[n])) n++;
        return n;
    }

    /// <summary>One level of the details list's groups: rows know theirs.</summary>
    private sealed class GroupLevel(int level) : DataGridGroupDescription
    {
        public override object GroupKeyFromItem(object item, int _, System.Globalization.CultureInfo culture) => ((ItemViewModel)item).Groups[level];
    }

    private void ShowEmptyText()
    {
        var loading = _tab is { IsLoading: true, IsPage: false };
        LoadingBar.IsVisible = loading;
        var text = _tab switch
        {
            null or { Error: not null } or { IsLoading: true } or { IsPage: true } or { Items.Count: > 0 } => null,
            { SearchText: var t } when t.Trim().Length > 0 => _tab.Current.Folder != null ? "No results in this folder." : "No results.",
            { Current.IsSearch: true } => "No results.",
            { IsTrash: true } => $"The {App.Shell.TrashName} is empty.",
            { Current.IsEmptyTagView: true } => "Pick one or more values or attributes in the sidebar.",
            { IsTagView: true } => $"Nothing is tagged with {TabViewModel.TitleOf(_tab.Current)} yet.\nRight-click files or folders and choose Attributes to set them.",
            _ => "This folder is empty.",
        };
        EmptyText.Text = text;
        EmptyText.IsVisible = text != null;
    }

    /// <summary>What went wrong: in place of the list when it couldn't be read, over it when something else failed.</summary>
    private void ShowError()
    {
        var error = _tab?.Error;
        var instead = error != null && _tab is { Items.Count: 0, IsPage: false };
        ErrorPanel.IsVisible = instead;
        ErrorBar.IsVisible = error != null && !instead;
        ErrorPanelText.Text = ErrorBarText.Text = error;
        if (error != null) EmptyText.IsVisible = false;
    }

    /// <summary>The command bar follows the selection and the place; the status bar says what is selected.</summary>
    private void UpdateCommands()
    {
        var sel = _tab is null or { IsPage: true } ? [] : SelectedItems();
        var n = sel.Count;
        var change = n > 0 && _tab!.AllowsFileActions;
        var folder = _tab is { Current.Folder: not null, IsPage: false };
        NewFolderButton.IsEnabled = PasteButton.IsEnabled = folder;
        CutButton.IsEnabled = AttributesButton.IsEnabled = change;
        CopyButton.IsEnabled = n > 0 && !_tab!.IsArchive;
        DeleteButton.IsEnabled = n > 0 && !_tab!.IsArchive;
        RenameButton.IsEnabled = change && n == 1;
        var bytes = sel.Sum(i => Math.Max(0, i.Size));
        SelectionText.Text = n == 0 ? "" : $"{n:N0} selected" + (bytes > 0 ? "  ·  " + ItemViewModel.FormatSize(bytes) : "");
    }

    private double HeadingWidth => Math.Max(100, IconList.Bounds.Width - 24);

    private void OnIconContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ListBoxItem li) return;
        if (li.DataContext is GroupHeader)
        {
            li.Classes.Add("header");
            // A heading takes a whole row of the wrap panel.
            li.Width = HeadingWidth;
        }
        else
        {
            li.Classes.Remove("header");
            li.ClearValue(WidthProperty);
            if (li.DataContext is ItemViewModel item && _tab != null) item.EnsureThumbnail(_tab.IconSize);
        }
    }

    // ---------- an Orbit's header ----------

    /// <summary>
    /// Over an Orbit: its name, what it shows, and "Group by" with a chip for each attribute its items have. Chips can be combined:
    /// Team, then Feature within each team.
    /// </summary>
    private void UpdateOrbitHeader()
    {
        GroupBar.Children.Clear();
        OrbitShows.Children.Clear();
        OrbitHeader.IsVisible = _tab?.ShownOrbit != null && !_tab.IsSearching;
        if (_tab is not { ShownOrbit: { } orbit } tab) return;
        OrbitGlyph.Fill = Orbits.BrushOf(orbit);
        OrbitTitle.Text = orbit.Name;
        TextBlock Quiet(string text, double right) => new()
        {
            Text = text, FontSize = 12.5, Classes = { "secondary" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, right, 0),
        };
        StackPanel Row(string icon, IBrush color, string text, double glyph, double gap, double font) => new()
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children =
            {
                new TagGlyph { Icon = icon, Fill = color, Width = glyph, Height = glyph, Margin = new Thickness(0, 0, gap, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                new TextBlock { Text = text, FontSize = font, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            },
        };

        // What it shows: "All of  [Team: Red]  [any Feature]  ·  3 items"
        var loc = tab.Current;
        var pills = loc.TagIds.Select(id => App.Tags.GetTag(id)).OfType<Orbit.Core.Tag>().Select(v => Row(v.Icon, TagLook.Brush(v.Color), v.FullName, 12, 5, 12))
            .Concat(loc.AttributeIds.Select(id => App.Tags.GetAttribute(id)).OfType<Orbit.Core.TagAttribute>().Select(a => Row(a.Icon, TagLook.Brush(a.Color), "any " + a.Name, 12, 5, 12))).ToList();
        if (pills.Count > 1) OrbitShows.Children.Add(Quiet(loc.Match == Orbit.Core.TagMatch.All ? "All of" : "Any of", 8));
        foreach (var p in pills)
        {
            var pill = new Border { Child = p, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 9, 3), Margin = new Thickness(0, 0, 6, 0) };
            pill[!Border.BackgroundProperty] = pill.GetResourceObservable("SubtleFillColorSecondaryBrush").ToBinding();
            OrbitShows.Children.Add(pill);
        }
        var count = tab.AllItems.Count;
        OrbitShows.Children.Add(Quiet((pills.Count > 0 ? "·  " : "") + (count == 1 ? "1 item" : $"{count:N0} items"), 0));
        OrbitShows.Children[^1].Margin = new Thickness(2, 0, 0, 0);

        // Group by: only attributes something in the Orbit has a value of.
        var used = tab.AllItems.SelectMany(i => i.Tags).Select(c => c.AttributeId ?? 0).ToHashSet();
        var levels = tab.GroupBy == GroupBy.Attribute ? tab.GroupAttributes.ToList() : [];
        var choices = tab.OrbitAttributes.Concat(TagCatalog.Attributes.Select(a => a.Id)).Distinct().Where(a => used.Contains(a) || levels.Contains(a))
            .Select(a => App.Tags.GetAttribute(a)).OfType<Orbit.Core.TagAttribute>().ToList();
        GroupBar.Children.Add(Quiet(choices.Count > 0 ? "Group by" : "Nothing here has attributes to group by yet.", 10));
        foreach (var a in choices)
        {
            var level = levels.IndexOf(a.Id);
            var content = Row(a.Icon, TagLook.Brush(a.Color), a.Name, 13, 6, 12.5);
            if (level >= 0 && levels.Count > 1) content.Children.Add(new TextBlock { Text = (level + 1).ToString(), FontSize = 11, Classes = { "accent" }, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var chip = new ToggleButton { Classes = { "chip" }, Content = content, IsChecked = level >= 0 };
            ToolTip.SetTip(chip, level >= 0 ? $"Stop grouping by {a.Name}" : levels.Count > 0 ? $"Also group by {a.Name}, inside the groups above" : $"Group by {a.Name}");
            chip.Click += (_, _) => _tab?.ToggleGroupLevel(a.Id);
            GroupBar.Children.Add(chip);
        }
    }

    // ---------- columns ----------

    /// <summary>The Rules column shows when a folder in the list has rules.</summary>
    private void UpdateRulesColumn() =>
        Grid.Columns.First(c => c.Tag is "Rules").IsVisible = _tab is { IsTrash: false, IsArchive: false } t && Rules.All.Count > 0 && t.Items.Any(i => i.HasRules);

    /// <summary>The attribute columns come after Name and Rules.</summary>
    private const int FirstAttributeColumn = 2;

    /// <summary>A column per attribute (by id), kept so it keeps the width it was dragged to while hidden.</summary>
    private readonly Dictionary<long, DataGridTemplateColumn> _attributeColumns = new();

    private void OnTagsChanged()
    {
        UpdateTagColumns();
        UpdateColumns();
        UpdateOrbitHeader();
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
            if (!cols.Contains(col)) cols.Insert(FirstAttributeColumn, col);
            var at = cols.IndexOf(col);
            if (at != FirstAttributeColumn + i) { cols.RemoveAt(at); cols.Insert(FirstAttributeColumn + i, col); }
            // The grid keeps its own display order: put the column right after the earlier attributes.
            col.DisplayIndex = FirstAttributeColumn + i;
        }
        var tagsColumn = cols.First(c => c.Tag is "Tags");
        tagsColumn.IsVisible = oneColumn && used.Count > 0;
    }

    /// <summary>A cell with the chips of one attribute's values.</summary>
    private IDataTemplate ChipsTemplate(long attributeId) => new FuncDataTemplate<ItemViewModel>((_, _) =>
    {
        var list = new ItemsControl
        {
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, ClipToBounds = true,
            ItemTemplate = (IDataTemplate)this.FindResource("ChipTemplate")!,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal }),
        };
        list.Bind(ItemsControl.ItemsSourceProperty, new Avalonia.Data.Binding(nameof(ItemViewModel.Tags))
        {
            Converter = new FuncValueConverter<IReadOnlyList<TagChip>?, List<TagChip>>(chips => chips?.Where(c => c.AttributeId == attributeId).ToList() ?? []),
        });
        return list;
    });

    /// <summary>Header texts, the attribute columns' icons, and the Folder column in tag views and the Trash.</summary>
    private void UpdateColumns()
    {
        var trash = _tab?.IsTrash == true;
        foreach (var col in Grid.Columns)
        {
            if (col.Tag is string attrKey && attrKey.StartsWith("attr:") && long.TryParse(attrKey[5..], out var attrId))
            {
                var a = App.Tags.GetAttribute(attrId);
                var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5 };
                var glyph = MainWindow.AttributeGlyph(a?.Icon ?? TagIcons.Default);
                glyph.Width = glyph.Height = 13;
                header.Children.Add(glyph);
                header.Children.Add(new TextBlock { Text = a?.Name ?? "?", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                ToolTip.SetTip(header, $"{a?.Name}: its values. Click to sort.");
                col.Header = header;
                continue;
            }
            if (col.Tag is not string key || !Enum.TryParse<SortColumn>(key, out var sc)) continue;
            var label = sc switch
            {
                SortColumn.Modified when trash => "Date deleted",
                SortColumn.Location when trash => "Original location",
                SortColumn.Modified => "Date modified",
                _ => Grouping.Label(sc),
            };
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

    /// <summary>The selected items, each once: grouped, an item can have a row in several groups.</summary>
    public List<ItemViewModel> SelectedItems() => SelectedList.OfType<ItemViewModel>().DistinctBy(i => i.FullPath).ToList();

    private void SyncSelection()
    {
        if (_tab != null) _tab.Selection = SelectedItems();
        UpdateCommands();
        Window?.PreviewSelection(this);
    }

    private void Reselect(IReadOnlyList<ItemViewModel> rows)
    {
        // Items are rebuilt on each load: match by path, and in the same group if it's still there.
        var wanted = new Dictionary<string, ItemViewModel>();
        foreach (var r in rows) wanted.TryAdd(r.FullPath, r);
        var found = new Dictionary<string, ItemViewModel>();
        foreach (var i in _tab?.Items ?? [])
            if (wanted.TryGetValue(i.FullPath, out var w) && (!found.ContainsKey(i.FullPath) || i.Groups.SequenceEqual(w.Groups))) found[i.FullPath] = i;
        var list = SelectedList;
        list.Clear();
        foreach (var r in found.Values) list.Add(r);
    }

    /// <summary>Selects these paths once the list has them (after a reload).</summary>
    public void SelectPaths(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0 || _tab == null) return;
        var set = paths.ToHashSet(Orbit.Core.FileIdentity.PathComparer);
        var rows = _tab.Items.Where(i => set.Contains(i.FullPath)).DistinctBy(i => i.FullPath).ToList();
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
        else if (_tab?.IsWelcomePage == true) WelcomePage.Focus();
        else if (IsIconView) IconList.Focus();
        else Grid.Focus();
    }

    /// <summary>Focuses the list with something selected, so the arrow keys work at once.</summary>
    private void FocusFirstItem()
    {
        if (_tab is { IsPage: false, Items: { Count: > 0 } items } && SelectedList.Count == 0)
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
        EditPath(true);
        PathBox.Focus();
        PathBox.SelectAll();
    }

    /// <summary>The address bar shows the way here as buttons, or a box to type in.</summary>
    private void EditPath(bool on)
    {
        PathBox.IsVisible = on;
        CrumbBar.IsVisible = !on;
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
        if (_tab is not { IsTrash: false } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || ItemAt(e.Source) is not { } item
            || (e.Source as Visual)?.FindAncestorOfType<Button>(true) != null) return;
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
        if (cmd && e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control && e.Key is Key.X or Key.C or Key.V)
        {
            if (e.Key == Key.V) Paste();
            else CopySelection(cut: e.Key == Key.X);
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

    /// <summary>The View menu's sizes, as the WPF app's.</summary>
    private static readonly (int Size, string Name, string Icon)[] Views =
        [(0, "Details", "DetailsIcon"), (72, "Medium icons", "IconsIcon"), (128, "Large icons", "IconsIcon"), (224, "Extra large icons", "IconsIcon")];

    private void ShowViewMenu()
    {
        if (_tab is not { IsPage: false } tab) return;
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (size, name, icon) in Views)
            menu.Items.Add(Check(name, tab.IconSize == size, () => tab.SetIconSize(size), size == 0 ? CmdLabel + "2" : size == App.Settings.LastIconSize ? CmdLabel + "1" : null, icon));
        menu.Items.Add(new Separator());
        menu.Items.Add(GroupMenu(tab));
        menu.Items.Add(Check("All attributes in one column", App.Settings.TagsInOneColumn, ToggleTagColumns, icon: "DetailsIcon",
            tip: "Off: each attribute gets its own column in the details view."));
        menu.Items.Add(SizesItem(tab, CanCalculateSizes));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Use this view for all folders", () => tab.UseViewEverywhere(), icon: "FolderIcon",
            tip: "Every folder without its own view gets this view, sort and grouping. Folder-specific views are forgotten."));
        menu.Open(ViewButton);
    }

    private void ShowSortMenu()
    {
        if (_tab is not { IsPage: false } tab) return;
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var i in SortItems(tab)) menu.Items.Add(i);
        menu.Items.Add(ThenByMenu(tab));
        menu.Items.Add(GroupMenu(tab));
        menu.Open(SortButton);
    }

    private bool CanCalculateSizes => _tab is { IsTrash: false, IsArchive: false, IsPage: false } t && t.Items.Any(i => i.IsDirectory);

    private static MenuItem SizesItem(TabViewModel tab, bool enabled = true) =>
        Item("Calculate folder sizes", () => _ = tab.CalculateFolderSizes(), enabled, icon: "SizeIcon",
            tip: "Adds up what's in each folder here and shows it in the Size column. Big folders take a while.");

    private static IEnumerable<SortColumn> Columns(TabViewModel tab) =>
        Enum.GetValues<SortColumn>().Where(c => c != SortColumn.Attribute && (c != SortColumn.Location || tab.ShowLocation));

    private static MenuItem SortMenu(TabViewModel tab)
    {
        var m = Menus.Sub("Sort by", "SortIcon");
        foreach (var i in SortItems(tab)) m.Items.Add(i);
        return m;
    }

    private static IEnumerable<Control> SortItems(TabViewModel tab)
    {
        foreach (var c in Columns(tab)) yield return Check(Grouping.Label(c), tab.SortColumn == c, () => tab.SortBy(c));
        if (!App.Settings.TagsInOneColumn)
            foreach (var a in TagCatalog.Attributes)
            {
                var mi = Check(a.Name, tab.SortColumn == SortColumn.Attribute && tab.SortAttribute == a.Id, () => tab.SortByAttribute(a.Id));
                mi.Icon = MainWindow.AttributeGlyph(a.Icon);
                yield return mi;
            }
        yield return new Separator();
        yield return Item(tab.SortDescending ? "Descending" : "Ascending", () => tab.SortBy(tab.SortColumn), icon: tab.SortDescending ? "DownIcon" : "UpIcon");
    }

    private static MenuItem ThenByMenu(TabViewModel tab)
    {
        var m = new MenuItem { Header = "Then by" };
        m.Items.Add(Check("(None)", tab.ThenBy == null, () => tab.SetThenBy(null)));
        foreach (var c in Columns(tab).Where(c => c != tab.SortColumn))
            m.Items.Add(Check(Grouping.Label(c) + (tab.ThenBy == c ? (tab.ThenDescending ? "  ↓" : "  ↑") : ""), tab.ThenBy == c, () => tab.SetThenBy(c)));
        ToolTip.SetTip(m, "Tip: Shift+click a column header");
        return m;
    }

    private static MenuItem GroupMenu(TabViewModel tab)
    {
        var m = Menus.Sub("Group by", "GroupIcon");
        foreach (var g in Enum.GetValues<GroupBy>().Where(g => g != GroupBy.Attribute && (g != GroupBy.Location || tab.ShowLocation)))
            m.Items.Add(Check(Grouping.Label(g), tab.GroupBy == g, () => tab.SetGroupBy(g)));
        // One entry per attribute: groups by its values ("Red", "Blue", "No Squad"); an item with several is in the group of each.
        if (TagCatalog.Attributes.Count > 0) m.Items.Add(new Separator());
        foreach (var a in TagCatalog.Attributes)
        {
            var id = a.Id;
            var mi = Check(a.Name, tab.GroupBy == GroupBy.Attribute && tab.GroupAttributes.Contains(id), () => tab.SetGroupBy(GroupBy.Attribute, id));
            mi.Icon = MainWindow.AttributeGlyph(a.Icon);
            m.Items.Add(mi);
        }
        // Groups inside groups: Team, then Feature within each team.
        if (tab.GroupBy == GroupBy.Attribute && TagCatalog.Attributes.Count > 1)
        {
            var also = new MenuItem { Header = "Also group by" };
            ToolTip.SetTip(also, "Groups inside groups: Team, then Feature within each team.");
            void Refresh()
            {
                foreach (var i in also.Items.OfType<MenuItem>()) i.IsChecked = tab.GroupBy == GroupBy.Attribute && tab.GroupAttributes.Contains((long)i.Tag!);
            }
            foreach (var a in TagCatalog.Attributes)
            {
                var mi = Check(a.Name, false, () => { tab.ToggleGroupLevel(a.Id); Refresh(); });
                mi.Tag = a.Id;
                mi.StaysOpenOnClick = true;
                mi.Icon = MainWindow.AttributeGlyph(a.Icon);
                also.Items.Add(mi);
            }
            Refresh();
            m.Items.Add(new Separator());
            m.Items.Add(also);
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
        if (tab.Current.OrbitId is { } orbitId) menu.Items.Add(Item("Edit Orbit…", () => Window.EditOrbit(orbitId)));
        else if (tab.Current is { IsTagView: true, IsEmptyTagView: false } view) menu.Items.Add(Item("Save as Orbit…", () => Window.NewOrbit(view)));
        if (tab.Current.Folder is { } folder)
        {
            menu.Items.Add(Item(QuickAccess.MenuText(folder), () => QuickAccess.Toggle(folder)));
            menu.Items.Add(Item(Rules.MenuText(folder), () => _ = RulesDialog.Show(Window, folder)));
        }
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

        var single = items.Count == 1;
        list.Add(Item("Open", () => OpenItems(items), gesture: Mac ? "⌘↓" : "Enter", icon: "OpenIcon", bold: true));
        if (items.Any(i => TabLocation(tab, i) != null))
        {
            list.Add(Item("Open in new tab", () => OpenInNewTabs(items), icon: "PlusIcon"));
            if (owner.Vm.IsSplit) list.Add(Item("Open in other pane", () => OpenInOtherPane(items), icon: "SplitIcon"));
            list.Add(Item("Open in new window", () =>
            {
                foreach (var l in items.Select(i => TabLocation(tab, i)).OfType<Location>().ToList()) App.OpenWindow(new WindowViewModel(start: l));
            }, icon: "WindowIcon"));
        }
        if (single && first.IsFile)
        {
            var openWith = Menus.Sub("Open with", "WindowIcon");
            var apps = shell.GetOpenWithApps(first.FullPath);
            foreach (var app in apps)
                openWith.Items.Add(Item(app.IsDefault ? $"{app.Name} (default)" : app.Name, () => shell.OpenWith(first.FullPath, app)));
            if (apps.Count == 0) openWith.Items.Add(Item(Mac ? "No apps found" : "Not available yet", () => { }, enabled: false));
            list.Add(openWith);
        }
        if (items.Any(IsArchiveFile))
        {
            list.Add(new Separator());
            if (single) list.Add(Item("Open as folder", () => tab.Navigate(Location.ForArchive(first.FullPath)), icon: "FolderIcon"));
            list.Add(Item("Extract here", () => ExtractHere(), gesture: ShiftCmd + "E", icon: "ExtractIcon"));
            list.Add(Item(single ? $"Extract to \"{Archives.StemOf(first.Name)}{Path.DirectorySeparatorChar}\"" : "Extract each to its own folder", () => ExtractHere(newFolder: true), icon: "FolderIcon"));
        }
        if (single && tab.ShowLocation) list.Add(Item("Open file location", () => ShowInFolder(first.FullPath), icon: "FolderIcon"));
        list.Add(new Separator());
        list.Add(AttributesMenu(owner, tab, items));
        list.Add(new Separator());

        list.Add(Item("Cut", () => CopySelection(cut: true), gesture: CmdLabel + "X", icon: "CutIcon"));
        list.Add(Item("Copy", () => CopySelection(cut: false), gesture: CmdLabel + "C", icon: "CopyIcon"));
        if (single && first.IsDirectory) list.Add(Item("Paste into folder", () => Paste(first.FullPath), icon: "PasteIcon"));
        list.Add(Item("Duplicate", DuplicateSelection, gesture: CmdLabel + "D", icon: "CopyIcon"));
        var compress = Menus.Sub("Compress to", "ArchiveIcon");
        compress.Items.Add(Item("ZIP file", () => CompressSelection("zip"), icon: "ArchiveIcon"));
        compress.Items.Add(Item("7z file", () => CompressSelection("7z"), icon: "ArchiveIcon"));
        list.Add(compress);
        list.Add(Item("Copy as path", () => _ = CopyText(string.Join(Environment.NewLine, paths)), gesture: Mac ? "⌥⌘C" : "Ctrl+Shift+C", icon: "CopyIcon"));
        if (single) list.Add(Item("Rename", () => AskRename(first), gesture: "F2", icon: "EditIcon"));
        list.Add(Item("Delete", () => tab.MoveToTrash(items), gesture: Mac ? "⌘⌫" : "Del", icon: "TrashIcon"));
        list.Add(new Separator());

        if (single && first.IsDirectory)
        {
            list.Add(Item(QuickAccess.MenuText(first.FullPath), () => QuickAccess.Toggle(first.FullPath), icon: "PinIcon"));
            list.Add(Item(Rules.MenuText(first.FullPath), () => _ = RulesDialog.Show(owner, first.FullPath), icon: "RuleIcon"));
            list.Add(Item("Open in Terminal", () => shell.OpenTerminal(first.FullPath), icon: "TerminalIcon"));
        }
        if (shell.SupportsQuickLook) list.Add(Item("Quick Look", QuickLookSelection, gesture: "Space", icon: "EyeIcon"));
        list.Add(Item($"Show in {shell.FileManagerName}", () => shell.Reveal(first.FullPath), icon: "FolderIcon"));
        return menu;
    }

    // ---------- cut, copy, paste ----------

    public async void CopySelection(bool cut)
    {
        if (_tab is not { IsPage: false, IsArchive: false } tab || cut && !tab.AllowsFileActions || Window is not { Clipboard: { } clipboard } w) return;
        var sel = SelectedItems();
        if (sel.Count == 0) return;
        try { await FileClipboard.Put(clipboard, w.StorageProvider, sel.Select(i => (i.FullPath, i.IsDirectory)).ToList(), cut); }
        catch (Exception ex) { tab.Error = ex.Message; }
    }

    /// <summary>Pastes the clipboard's files into this folder (or one in it), and selects them.</summary>
    public async void Paste(string? into = null)
    {
        if (_tab is not { Current.Folder: { } here } tab && into == null || Window?.Clipboard is not { } clipboard) return;
        var target = _tab!;
        try
        {
            var (paths, move) = await FileClipboard.Get(clipboard);
            if (paths.Count == 0) return;
            var made = await target.PasteAsync(paths, move, into);
            if (move && made.Count > 0) await FileClipboard.Moved(clipboard);
            if (_tab == target && into == null) SelectPaths(made);
        }
        catch (Exception ex) { target.Error = ex.Message; }
    }

    /// <summary>Cmd+G (Ctrl+G): the Attributes menu for the selection.</summary>
    public void ShowAttributesMenu(Control? under = null)
    {
        if (_tab is not { AllowsFileActions: true } tab || Window is not { } owner || SelectedItems() is not { Count: > 0 } items) return;
        var root = AttributesMenu(owner, tab, items);
        var entries = root.Items.ToList();
        root.Items.Clear();
        var menu = new ContextMenu { Placement = under == null ? PlacementMode.Center : PlacementMode.BottomEdgeAlignedLeft };
        foreach (var i in entries) menu.Items.Add(i);
        menu.Open(under ?? ListHost);
    }

    private static string CmdLabel => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";

    /// <summary>
    /// The Attributes submenu for a selection, as the WPF app's TagMenu: each attribute a submenu of its values, checked when
    /// every item has the value ("(some)" when only some do), then New value…. Clicking toggles the value on the whole
    /// selection and the menu stays open for more.
    /// </summary>
    private static MenuItem AttributesMenu(MainWindow owner, TabViewModel tab, List<ItemViewModel> items)
    {
        var root = Menus.Sub("Attributes", "TagIcon");
        var itemTags = items.Select(i => App.Tags.GetTagIds(i.Entry).ToHashSet()).ToList();
        int Have(long id) => itemTags.Count(ids => ids.Contains(id));

        foreach (var attr in TagCatalog.Attributes)
        {
            var values = TagCatalog.ValuesOf(attr.Id).ToList();
            var sub = Menus.Sub(attr.Name);
            void RefreshHeader()
            {
                var have = itemTags.Count(ids => values.Any(v => ids.Contains(v.Id)));
                sub.Icon = Menus.AttributeIcon(attr.Icon, have == 0 ? null : have == items.Count);
            }
            foreach (var v in values)
            {
                var tagId = v.Id;
                var mi = new MenuItem { Header = v.Name, StaysOpenOnClick = true };
                void Refresh()
                {
                    var have = Have(tagId);
                    mi.Icon = Menus.ValueIcon(v.Color, have == 0 ? null : have == items.Count);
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
            }, icon: "PlusIcon"));
            RefreshHeader();
            root.Items.Add(sub);
        }
        if (root.Items.Count > 0) root.Items.Add(new Separator());
        root.Items.Add(Item("New value…", async () =>
        {
            if (await TagDialog.CreateValue(owner) is { } t) tab.AddTag(items, t.Id);
        }, icon: "PlusIcon"));
        if (itemTags.Any(ids => ids.Count > 0)) root.Items.Add(Item("Remove all values", () => tab.RemoveAllTags(items), icon: "CancelIcon"));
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
        var put = Item(PutBackLabel, PutBackSelection, enabled: known.Count > 0, gesture: OperatingSystem.IsMacOS() ? "⌘⌫" : "Ctrl+R", icon: "UndoIcon", bold: true);
        if (known.Count < items.Count)
            ToolTip.SetTip(put, $"Orbit can only put back what Orbit or {App.Shell.FileManagerName} moved to the {App.Shell.TrashName}.");
        menu.Items.Add(put);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete Immediately…", DeleteSelectionForever, gesture: OperatingSystem.IsMacOS() ? "⌥⌘⌫" : "Del", icon: "TrashIcon"));
        if (items.Count == 1)
            menu.Items.Add(Item($"Show in {App.Shell.FileManagerName}", () => App.Shell.Reveal(items[0].FullPath), icon: "FolderIcon"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"Empty {App.Shell.TrashName}…", EmptyTrash, enabled: _tab?.Items.Count > 0, icon: "TrashIcon"));
        return menu;
    }

    private ContextMenu BuildTrashBackgroundMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item($"Empty {App.Shell.TrashName}…", EmptyTrash, enabled: _tab?.Items.Count > 0, icon: "TrashIcon"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Refresh", () => _tab?.Refresh(), gesture: CmdLabel + "R", icon: "RefreshIcon"));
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
        var n = tab.AllItems.Count;
        if (n == 0) return;
        if (!await MessageWindow.Confirm(owner, $"Empty {App.Shell.TrashName}",
                $"Are you sure you want to permanently erase the {n} item{(n == 1 ? "" : "s")} in the {App.Shell.TrashName}?",
                "You can't undo this action.", $"Empty {App.Shell.TrashName}", destructive: true)) return;
        tab.DeleteForever(tab.AllItems.ToList());
    }

    private ContextMenu BuildBackgroundMenu()
    {
        var tab = _tab!;
        var owner = Window!;
        var shell = App.Shell;
        var folder = tab.Current.Folder;
        var menu = new ContextMenu();
        var list = menu.Items;
        if (folder != null)
        {
            list.Add(Item("New folder", AskNewFolder, gesture: ShiftCmd + "N", icon: "FolderIcon"));
            list.Add(Item("New file…", AskNewFile, icon: "FileIcon"));
            list.Add(Item("Paste", () => Paste(), gesture: CmdLabel + "V", icon: "PasteIcon"));
            list.Add(new Separator());
        }
        if (tab.Current.OrbitId is { } orbitId) list.Add(Item("Edit this Orbit…", () => owner.EditOrbit(orbitId), icon: "EditIcon"));
        else if (tab.Current is { IsTagView: true, IsEmptyTagView: false } view) list.Add(Item("Save as Orbit…", () => owner.NewOrbit(view), icon: "PlusIcon"));
        list.Add(Item("Refresh", tab.Refresh, gesture: CmdLabel + "R", icon: "RefreshIcon"));
        if (CanCalculateSizes) list.Add(SizesItem(tab));
        list.Add(Check("Show hidden items", App.Settings.ShowHidden, MainWindow.ToggleHidden, Mac ? "⇧⌘." : "Ctrl+H", "EyeIcon"));
        if (folder != null)
        {
            list.Add(new Separator());
            list.Add(Item(QuickAccess.MenuText(folder), () => QuickAccess.Toggle(folder), icon: "PinIcon"));
            list.Add(Item(Rules.MenuText(folder), () => _ = RulesDialog.Show(owner, folder), icon: "RuleIcon"));
            list.Add(Item("Open in Terminal", () => shell.OpenTerminal(folder), icon: "TerminalIcon"));
            list.Add(Item($"Open in {shell.FileManagerName}", () => shell.Open(folder), icon: "FolderIcon"));
        }
        return menu;
    }

    /// <summary>Selects a just-created item once the list has reloaded.</summary>
    private async void SelectAfterLoad(string? path)
    {
        if (path == null || _tab == null) return;
        await _tab.LoadAsync();
        SelectPath(path);
    }

    private static MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null, string? icon = null, bool bold = false, string? tip = null) =>
        Menus.Item(header, action, enabled, gesture, icon, bold, tip);

    private static MenuItem Item(string header, Func<Task> action, bool enabled = true, string? icon = null) =>
        Menus.Item(header, async () => await action(), enabled, icon: icon);

    private static MenuItem Check(string header, bool isChecked, Action action, string? gesture = null, string? icon = null, string? tip = null) =>
        Menus.Check(header, isChecked, action, gesture, icon, tip);
}
