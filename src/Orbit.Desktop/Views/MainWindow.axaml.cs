using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly Dictionary<PaneViewModel, PaneView> _views = new();
    private PixelPoint _normalPos;
    private Size _normalSize;

    public WindowViewModel Vm { get; }

    public MainWindow() : this(new WindowViewModel()) { }

    public MainWindow(WindowViewModel vm)
    {
        Vm = vm;
        DataContext = vm;
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        NewAttributeButton.Click += async (_, _) => await TagDialog.CreateAttribute(this);
        TagsList.AddHandler(PointerPressedEvent, OnTagRowPressed, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerMovedEvent, OnTagRowMoved, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerReleasedEvent, OnTagRowReleased, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerCaptureLostEvent, (_, _) => EndTagDrag(), RoutingStrategies.Bubble);
        TagsList.ContextRequested += OnTagRowContextRequested;
        // Tunnel: the title sits in the section's toggle button, which would otherwise take the click.
        TagsHeader.AddHandler(PointerPressedEvent, OnTagsHeaderPressed, RoutingStrategies.Tunnel);
        TagSearchBox.AddHandler(KeyDownEvent, OnTagSearchKeyDown, RoutingStrategies.Tunnel);
        // On the whole sidebar, not just the rows, so the thin gaps between rows count too.
        DragDrop.AddDragEnterHandler(Sidebar, OnSidebarDragOver);
        DragDrop.AddDragOverHandler(Sidebar, OnSidebarDragOver);
        DragDrop.AddDragLeaveHandler(Sidebar, (_, _) => SetDropTarget(null));
        DragDrop.AddDropHandler(Sidebar, OnSidebarDrop);

        Palette.Closed += () => ActivePaneView?.FocusList();

        vm.Panes.CollectionChanged += OnPanesChanged;
        vm.PropertyChanged += OnVmChanged;
        vm.CloseRequested += Close;
        vm.TearOffRequested += tab => App.OpenTornOffWindow(this, tab, _lastDragPoint);
        LayoutPanes();
        InitPreview();

        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();
        Opened += (_, _) => { RememberNormalBounds(); ActivePaneView?.FocusList(); };
    }

    private void RememberNormalBounds()
    {
        if (WindowState != WindowState.Normal) return;
        _normalPos = Position;
        _normalSize = ClientSize;
    }

    /// <summary>Size, position and tabs, for the session file.</summary>
    public WindowSession ToSession() => Vm.ToSession(new WindowSession
    {
        X = _normalPos.X, Y = _normalPos.Y,
        Width = _normalSize.Width > 0 ? _normalSize.Width : Width,
        Height = _normalSize.Height > 0 ? _normalSize.Height : Height,
        Maximized = WindowState is WindowState.Maximized or WindowState.FullScreen,
    });

    protected override void OnClosed(EventArgs e)
    {
        Vm.Panes.CollectionChanged -= OnPanesChanged;
        ClosePreview();
        Vm.Dispose();
        base.OnClosed(e);
    }

    // ---------- panes ----------

    public IEnumerable<PaneView> PaneViews => Vm.Panes.Select(p => _views.TryGetValue(p, out var v) ? v : null).OfType<PaneView>();
    public PaneView? ActivePaneView => _views.GetValueOrDefault(Vm.ActivePane);

    private void OnPanesChanged(object? sender, NotifyCollectionChangedEventArgs e) => LayoutPanes();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WindowViewModel.ActivePane) && ActivePaneView is { } active) PreviewSelection(active);
        if (e.PropertyName == nameof(WindowViewModel.ActivePane) && Vm.ActivePane is { } p && _views.TryGetValue(p, out var v)
            && !v.IsKeyboardFocusWithin)
            v.FocusList();
    }

    /// <summary>Width of the sidebar and its divider: the first pane keeps its list clear of it.</summary>
    private const double SidebarWidth = 231;

    /// <summary>
    /// Columns: [space under the sidebar] [pane] ([splitter] [pane]). The first pane also covers the sidebar's space, so its
    /// tab row and path bar start at the window's left edge (after the traffic lights); its list starts right of the sidebar.
    /// </summary>
    private void LayoutPanes()
    {
        foreach (var gone in _views.Keys.Where(k => !Vm.Panes.Contains(k)).ToList()) _views.Remove(gone);
        PanesHost.Children.Clear();
        PanesHost.ColumnDefinitions.Clear();
        PanesHost.ColumnDefinitions.Add(new ColumnDefinition(SidebarWidth, GridUnitType.Pixel));
        for (var i = 0; i < Vm.Panes.Count; i++)
        {
            if (i > 0)
            {
                PanesHost.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Pixel));
                var splitter = new GridSplitter { Background = Avalonia.Media.Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
                Grid.SetColumn(splitter, PanesHost.ColumnDefinitions.Count - 1);
                PanesHost.Children.Add(splitter);
            }
            var pane = Vm.Panes[i];
            if (!_views.TryGetValue(pane, out var view))
                _views[pane] = view = new PaneView { DataContext = pane, Window = this };
            PanesHost.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 260 });
            var col = PanesHost.ColumnDefinitions.Count - 1;
            var first = i == 0;
            Grid.SetColumn(view, first ? 0 : col);
            Grid.SetColumnSpan(view, first ? col + 1 : 1);
            view.SetTitleBar(first: first, last: i == Vm.Panes.Count - 1);
            PanesHost.Children.Add(view);
        }
        // Space under the preview: the last pane covers it too.
        PanesHost.ColumnDefinitions.Add(new ColumnDefinition(0, GridUnitType.Pixel));
        if (_views.GetValueOrDefault(Vm.Panes[^1]) is { } last) Grid.SetColumnSpan(last, Grid.GetColumnSpan(last) + 1);
        LayoutPreview();
    }

    /// <summary>Title bar: empty space in a tab row drags the window; a double-click zooms it (maximizes on Windows).</summary>
    public void TitleBarPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else BeginMoveDrag(e);
        e.Handled = true;
    }

    // ---------- tab drag (from a pane's tab strip) ----------

    private Point _lastDragPoint;

    /// <summary>A tab is being dragged over <paramref name="windowPoint"/>: move it live within its strip or into the other pane's.</summary>
    public void DragTabOver(TabViewModel tab, Point windowPoint)
    {
        _lastDragPoint = windowPoint;
        foreach (var view in PaneViews.ToList())
        {
            if (view.Pane is not { } pane || view.TabIndexAt(windowPoint, tab) is not { } index) continue;
            var from = Vm.PaneOf(tab);
            if (from == pane && pane.Tabs.IndexOf(tab) == index) return;
            if (from != pane && from?.Tabs.Count == 1) return; // keep at least one tab behind; a lone tab moves by right-click
            Vm.MoveTab(tab, pane, index);
            return;
        }
    }

    /// <summary>A dragged tab was let go. Outside the window it tears off into a new window there.</summary>
    public void DropTab(TabViewModel tab, Point windowPoint)
    {
        _lastDragPoint = windowPoint;
        var outside = windowPoint.X < 0 || windowPoint.Y < 0 || windowPoint.X > ClientSize.Width || windowPoint.Y > ClientSize.Height;
        if (outside) Vm.MoveTabToNewWindow(tab);
    }

    // ---------- keyboard ----------

    private static bool CommandKey(KeyModifiers m) => m.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Palette.IsOpen) return; // its own keys; the rest is typing
        var cmd = CommandKey(e.KeyModifiers);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var pane = ActivePaneView;
        var tab = Vm.ActiveTab;
        var handled = true;
        switch (e.Key)
        {
            case Key.T when cmd && shift: Vm.ReopenClosedTab(); break;
            case Key.T when cmd: Vm.NewTab(); break;
            case Key.W when cmd && !shift: if (tab != null) Vm.CloseTab(tab); break;
            case Key.N when cmd && shift: pane?.AskNewFolder(); break;
            case Key.P when e.KeyModifiers == KeyModifiers.Alt: TogglePreview(); break;
            case Key.P when cmd && shift: ShowPalette(); break;
            case Key.F when cmd && !shift: pane?.FocusSearch(); break;
            case Key.E when cmd && shift: pane?.ExtractHere(); break;
            case Key.N when cmd && !shift: App.OpenNewWindow(this); break;
            case Key.F6: Vm.SwitchPane(); break;
            case Key.D1 when cmd: tab?.SetIconSize(tab.IconSize > 0 ? tab.IconSize : App.Settings.LastIconSize); break;
            case Key.D2 when cmd: tab?.SetIconSize(0); break;
            case Key.L when cmd: pane?.FocusPathBar(); break;
            case Key.OemOpenBrackets when cmd && shift: CycleTab(-1); break;
            case Key.OemCloseBrackets when cmd && shift: CycleTab(1); break;
            case Key.OemOpenBrackets when cmd: tab?.GoBack(); break;
            case Key.OemCloseBrackets when cmd: tab?.GoForward(); break;
            case Key.R when cmd: tab?.Refresh(); break;
            case Key.OemPlus or Key.Add when cmd: pane?.Zoom(1); break;
            case Key.OemMinus or Key.Subtract when cmd: pane?.Zoom(-1); break;
            // Next/previous tab: Cmd+Shift+] / [ on macOS (as Safari and Finder), Ctrl+Tab / Ctrl+Shift+Tab everywhere.
            case Key.Tab when e.KeyModifiers.HasFlag(KeyModifiers.Control): CycleTab(shift ? -1 : 1); break;
            default:
                if (cmd && (e.Key is Key.OemBackslash or Key.Oem5 || e.KeySymbol == "\\")) Vm.ToggleSplit();
                else handled = false;
                break;
        }
        if (handled) e.Handled = true;
    }

    private void CycleTab(int step)
    {
        var p = Vm.ActivePane;
        if (p.SelectedTab is not { } t || p.Tabs.Count < 2) return;
        p.SelectedTab = p.Tabs[(p.Tabs.IndexOf(t) + step + p.Tabs.Count) % p.Tabs.Count];
    }

    // ---------- command palette ----------

    public void ShowPalette() => Palette.Open(PaletteCommands().ToList());

    private IEnumerable<PaletteCommand> PaletteCommands()
    {
        if (ActivePaneView is not { } pane || Vm.ActiveTab is not { } tab) yield break;
        const string W = "Window", T = "Attribute", G = "Go to";
        var cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        var shiftCmd = OperatingSystem.IsMacOS() ? "⇧⌘" : "Ctrl+Shift+";
        var sel = pane.SelectedItems();
        var taggable = sel.Count > 0 && tab.AllowsFileActions;

        foreach (var c in pane.PaletteCommands()) yield return c;

        yield return new("New tab", "PlusIcon", () => Vm.NewTab(), cmd + "T", W);
        yield return new("Close tab", "CloseIcon", () => Vm.CloseTab(tab), cmd + "W", W);
        yield return new("Reopen closed tab", "RefreshIcon", Vm.ReopenClosedTab, shiftCmd + "T", W, Vm.CanReopenTab);
        yield return new("New window", "WindowIcon", () => App.OpenNewWindow(this), cmd + "N", W);
        yield return new(Vm.IsSplit ? "One pane" : "Two panes", "SplitIcon", Vm.ToggleSplit, cmd + "\\", W);
        yield return new("Switch pane", "SplitIcon", Vm.SwitchPane, "F6", W, Vm.IsSplit);
        yield return new(App.Settings.ShowPreview ? "Hide preview pane" : "Show preview pane", "PreviewIcon", TogglePreview, OperatingSystem.IsMacOS() ? "⌥P" : "Alt+P", W);

        foreach (var t in TagCatalog.Ordered)
        {
            yield return new("Show: " + t.FullName, "AttributeIcon", () => Vm.ActiveTab?.Navigate(new ViewModels.Location([t.Id], TagMatch.All)), null, T);
            if (!taggable) continue;
            yield return new("Add value: " + t.FullName, "PlusIcon", () => tab.AddTag(sel, t.Id), null, T);
            yield return new("Remove value: " + t.FullName, "MinusIcon", () => tab.RemoveTag(sel, t.Id), null, T);
        }
        foreach (var a in TagCatalog.Attributes)
            yield return new("Show attribute: " + a.Name, "AttributeIcon", () => Vm.ActiveTab?.Navigate(new ViewModels.Location([], TagMatch.All, attributeIds: [a.Id])), null, T);
        yield return new("New attribute…", "PlusIcon", () => _ = TagDialog.CreateAttribute(this), null, T);
        yield return new("Turn \"Key: Value\" values into attributes…", "AttributeIcon", ConvertColonTags, null, T, App.Tags.ColonTags().Count > 0);

        foreach (var p in Vm.Places.Concat(Vm.Volumes))
            yield return new(p.Kind is "start" or "trash" ? p.Name : "Go to " + p.Name, p.IconKey, () => Vm.NavigatePlace(p), null, G);
    }

    // ---------- sidebar: places ----------

    private void OnPlaceTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PlaceViewModel p) Vm.NavigatePlace(p);
    }
}
