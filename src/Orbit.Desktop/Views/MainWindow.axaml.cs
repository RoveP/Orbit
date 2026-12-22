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
        MacTitleBar.Attach(this, 46); // the tab row: 6 above it, 34 high, and room to look centered
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        MatchButton.Click += (_, _) => Vm.MatchAll = !Vm.MatchAll;
        ExpandAllButton.Click += (_, _) => WindowViewModel.SetAllAttributesExpanded(!Vm.AnyExpanded);
        SidebarGrip.PointerPressed += (_, e) => { e.Pointer.Capture(SidebarGrip); e.Handled = true; };
        SidebarGrip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != SidebarGrip) return;
            App.Settings.SidebarWidth = Math.Clamp(e.GetPosition(this).X - SidebarGrip.Width / 2, 170, 480);
            LayoutPreview();
        };
        SidebarGrip.PointerReleased += (_, e) => { e.Pointer.Capture(null); App.Settings.Save(); };
        TagsList.AddHandler(PointerPressedEvent, OnTagRowPressed, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerMovedEvent, OnTagRowMoved, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerReleasedEvent, OnTagRowReleased, RoutingStrategies.Bubble);
        TagsList.AddHandler(PointerCaptureLostEvent, (_, _) => EndTagDrag(), RoutingStrategies.Bubble);
        TagsList.ContextRequested += OnTagRowContextRequested;
        OrbitsList.AddHandler(PointerPressedEvent, OnOrbitPressed, RoutingStrategies.Bubble);
        OrbitsList.AddHandler(PointerMovedEvent, OnOrbitMoved, RoutingStrategies.Bubble);
        OrbitsList.AddHandler(PointerReleasedEvent, OnOrbitReleased, RoutingStrategies.Bubble);
        OrbitsList.AddHandler(PointerCaptureLostEvent, (_, _) => EndTagDrag(), RoutingStrategies.Bubble);
        OrbitsSection.ContextRequested += OnOrbitsContextRequested;
        foreach (var list in new[] { PlacesList, CloudList, DrivesList }) list.ContextRequested += OnPlacesContextRequested;
        TagsSection.ContextRequested += OnTagsSectionContextRequested;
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
        ShowExpandAll();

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
        if (e.PropertyName == nameof(WindowViewModel.AnyExpanded)) ShowExpandAll();
        if (e.PropertyName == nameof(WindowViewModel.ActivePane) && ActivePaneView is { } active) PreviewSelection(active);
        if (e.PropertyName == nameof(WindowViewModel.ActivePane) && Vm.ActivePane is { } p && _views.TryGetValue(p, out var v)
            && !v.IsKeyboardFocusWithin)
            v.FocusList();
    }

    private void ShowExpandAll()
    {
        ExpandAllGlyph.Key = Vm.AnyExpanded ? "ChevronsUp" : "ChevronsDown";
        ToolTip.SetTip(ExpandAllButton, Vm.AnyExpanded ? "Collapse all attributes" : "Expand all attributes");
    }

    /// <summary>Width of the sidebar and the gap beside it: the first pane keeps its list clear of them.</summary>
    private double SidebarWidth => App.Settings.SidebarWidth + SidebarGrip.Width;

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
                PanesHost.ColumnDefinitions.Add(new ColumnDefinition(8, GridUnitType.Pixel));
                var splitter = new GridSplitter { Background = Avalonia.Media.Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
                Grid.SetColumn(splitter, PanesHost.ColumnDefinitions.Count - 1);
                PanesHost.Children.Add(splitter);
            }
            var pane = Vm.Panes[i];
            if (!_views.TryGetValue(pane, out var view))
            {
                _views[pane] = view = new PaneView { DataContext = pane, Window = this };
                view.HeaderHeightChanged += LayoutPreview;
            }
            view.SetDual(Vm.Panes.Count > 1);
            PanesHost.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 300 });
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
            case Key.G when cmd && !shift: pane?.ShowAttributesMenu(); break;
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
            case Key.OemPeriod when cmd && shift && OperatingSystem.IsMacOS(): ToggleHidden(); break;
            case Key.H when cmd && !OperatingSystem.IsMacOS(): ToggleHidden(); break;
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

    // ---------- the … menu ----------

    /// <summary>Hidden files show in every window, or in none.</summary>
    public static void ToggleHidden()
    {
        App.Settings.ShowHidden = !App.Settings.ShowHidden;
        App.Settings.Save();
        foreach (var w in App.Windows)
            foreach (var t in w.Vm.Panes.SelectMany(p => p.Tabs)) t.Refresh();
    }

    public void ShowMoreMenu(Control anchor)
    {
        var mac = OperatingSystem.IsMacOS();
        var (cmd, shiftCmd) = mac ? ("⌘", "⇧⌘") : ("Ctrl+", "Ctrl+Shift+");
        var m = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedRight };
        m.Items.Add(Menus.Item("New window", () => App.OpenNewWindow(this), gesture: cmd + "N", icon: "WindowIcon"));
        m.Items.Add(Menus.Item("New tab", () => Vm.NewTab(), gesture: cmd + "T", icon: "PlusIcon"));
        m.Items.Add(Menus.Check("Two panes", Vm.IsSplit, () => Vm.ToggleSplit(), cmd + "\\", "SplitIcon"));
        m.Items.Add(Menus.Check("Show hidden items", App.Settings.ShowHidden, ToggleHidden, mac ? "⇧⌘." : "Ctrl+H", "EyeIcon"));
        m.Items.Add(new Separator());
        m.Items.Add(Menus.Item(mac ? "Search this Mac…" : "Search this PC…", () => ActivePaneView?.FocusPathBar(), gesture: cmd + "L", icon: "SearchIcon"));
        m.Items.Add(Menus.Item("Rules…", () => _ = RulesDialog.Show(this, null), icon: "RuleIcon"));
        if (Vm.ActiveTab?.Current.Folder is { } folder)
        {
            m.Items.Add(Menus.Item("Copy folder path", () => { if (Clipboard is { } c) _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, folder); }, icon: "CopyIcon"));
            m.Items.Add(Menus.Item($"Open in {App.Shell.FileManagerName}", () => App.Shell.Open(folder), icon: "FolderIcon"));
        }
        m.Items.Add(new Separator());
        m.Items.Add(Menus.Item("Command palette", ShowPalette, gesture: shiftCmd + "P", icon: "TerminalIcon"));
        m.Items.Add(Menus.Item("Keyboard shortcuts", ShowShortcuts, icon: "KeyboardIcon"));
        m.Items.Add(new Separator());
        m.Items.Add(Menus.Item("Quit Orbit", () => (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.TryShutdown(),
            gesture: mac ? "⌘Q" : null, icon: "QuitIcon"));
        m.Open(anchor);
    }

    private void ShowShortcuts()
    {
        var mac = OperatingSystem.IsMacOS();
        var (c, s, a) = mac ? ("⌘", "⇧⌘", "⌥") : ("Ctrl+", "Ctrl+Shift+", "Alt+");
        _ = MessageWindow.Show(this, "Keyboard shortcuts", string.Join("\n",
            $"{s}P  Command palette: find any command, value or folder",
            $"{c}T, {c}W  New tab, close tab ({s}T reopens)",
            $"{c}N  New window",
            $"{c}\\  One or two panes; F6 switches pane",
            $"{c}L  Type a path (or text to search the computer)",
            $"{c}F  Search here",
            $"{c}[, {c}], {(mac ? "⌘↑" : "Ctrl+Up")}  Back, forward, up",
            $"{c}G  Attributes of the selection",
            $"F2, {(mac ? "⌘⌫" : "Del")}  Rename, delete",
            $"{c}X, {c}C, {c}V  Cut, copy, paste; {(mac ? "⌥⌘C" : "Ctrl+Shift+C")} copies paths",
            $"{c}D  Duplicate",
            $"{s}N  New folder",
            $"{s}E  Extract the selected archive here",
            $"{c}1, {c}2  Icons, details; {c}+ and {c}- change the size",
            $"{(mac ? "⇧⌘." : "Ctrl+H")}  Show hidden items",
            $"{a}P  Preview pane",
            "Shift+click a column  Sort by it second",
            "",
            $"Sidebar: click a value to see everything with it, {(mac ? "Cmd" : "Ctrl")}+click to combine values, {(mac ? "Option" : "Alt")}+click to hide items with one. Drop files on a value to give it to them."));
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
        yield return new(Vm.IsSplit ? "One pane" : "Two panes", "SplitIcon", () => Vm.ToggleSplit(), cmd + "\\", W);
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

        yield return new("Welcome to Orbit", "HomeIcon", () => Vm.ActiveTab?.Navigate(ViewModels.Location.Welcome), null, G);
        foreach (var o in Orbits.All) yield return new("Orbit: " + o.Name, "OrbitIcon", () => Vm.ActiveTab?.Navigate(Orbits.ViewOf(o)), null, G);
        if (tab.Current.OrbitId is { } orbitId) yield return new("Edit this Orbit…", "EditIcon", () => EditOrbit(orbitId), null, G);
        else if (Vm.SelectedView is { } view) yield return new("Save this view as an Orbit…", "PlusIcon", () => NewOrbit(view), null, G);
        yield return new("New Orbit…", "PlusIcon", () => NewOrbit(null), null, G);
        yield return new("Rules…", "RuleIcon", () => _ = RulesDialog.Show(this, null), null, G);
        if (tab.Current.Folder is { } here)
        {
            yield return new("New rule for this folder…", "RuleIcon", () => _ = RuleDialog.Create(this, here), null, G);
            yield return new(QuickAccess.IsPinned(here) ? "Unpin this folder from Quick access" : "Pin this folder to Quick access", "PinIcon", () => QuickAccess.Toggle(here), null, G);
        }
        foreach (var p in Vm.Places.Concat(Vm.CloudFolders).Concat(Vm.Volumes))
            yield return new(p.Kind is "start" or "trash" ? p.Name : "Go to " + p.Name, p.IconKey, () => Vm.NavigatePlace(p), null, G);
    }

    // ---------- sidebar: places ----------

    private void OnPlaceTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PlaceViewModel p) Vm.NavigatePlace(p);
    }
}
