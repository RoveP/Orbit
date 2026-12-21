using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Orbit.Core;
using Orbit.Services;
using Orbit.ViewModels;
using Orbit.Views;

namespace Orbit;

public partial class MainWindow : Window
{
    private readonly SidebarViewModel _sidebar = new();
    private readonly List<(PaneViewModel Vm, PaneView View)> _panes = [];
    private PaneView? _activePane;
    private bool _syncingTags;
    private readonly Stack<Location> _closedTabs = new();
    private bool _skipSessionSave;
    private Point _tagDragStart;
    private TagViewModel? _draggedTag;

    public DateTime LastActivated { get; private set; } = DateTime.Now;
    public bool IsDualPane => _panes.Count > 1;

    public MainWindow(string? path, bool restoreSession, TabViewModel? tab = null)
    {
        App.Mark("window: creating (sidebar made)");
        InitializeComponent();
        App.Mark("window: XAML loaded");
        Services.HorizontalWheel.Attach(this);
        DataContext = _sidebar;
        var s = App.Settings;
        SidebarColumn.Width = new GridLength(s.SidebarWidth);

        // Size and position: cascade new windows a little from the last one.
        Width = s.Width; Height = s.Height;
        var others = Application.Current.Windows.OfType<MainWindow>().Where(w => w != this && w.IsLoaded).ToList();
        if (others.Count > 0) { Left = others[^1].Left + 30; Top = others[^1].Top + 30; WindowStartupLocation = WindowStartupLocation.Manual; }
        else if (!double.IsNaN(s.Left) && IsOnScreen(s.Left, s.Top)) { Left = s.Left; Top = s.Top; WindowStartupLocation = WindowStartupLocation.Manual; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized && others.Count == 0) WindowState = WindowState.Maximized;

        if (tab != null)
        {
            AddPane().Insert(tab);
        }
        else if (restoreSession && s.PaneTabs.Count > 0 && s.PaneTabs[0].Count > 0)
        {
            for (var p = 0; p < Math.Min(2, s.PaneTabs.Count); p++)
            {
                if (p == 1 && !s.DualPane) break;
                var pane = AddPane();
                foreach (var loc in s.PaneTabs[p]) pane.AddTab(SafeParse(loc), select: false);
                if (pane.Tabs.Count == 0) pane.AddTab(new StartLocation());
                var sel = s.PaneSelectedTab.ElementAtOrDefault(p);
                pane.SelectedTab = pane.Tabs[Math.Clamp(sel, 0, pane.Tabs.Count - 1)];
            }
        }
        else
        {
            AddPane().AddTab(path == null || !Path.Exists(path) ? new StartLocation()
                : Archives.IsArchive(path) ? new ArchiveLocation(Path.GetFullPath(path), "")
                : new FolderLocation(Path.GetFullPath(path)));
            if (s.DualPane && others.Count == 0) AddPane().AddTab(new StartLocation());
        }

        LayoutPanes();
        SetActivePane(_panes[0].View);
        App.Mark("window: panes and tabs made");
        UpdateTagHints();
        _previewDebounce = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(120), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => { _previewDebounce!.Stop(); UpdatePreview(); }, Dispatcher);
        _previewDebounce.Stop();
        if (s.ShowPreview) SetPreviewVisible(true);
        App.Mark("window: preview set up");
        AppEvents.TagsChanged += OnTagsChangedForPreview;
        _sidebar.Tags.CollectionChanged += (_, _) => UpdateTagHints();
        Activated += (_, _) => LastActivated = DateTime.Now;
        Closing += OnClosing;
        Loaded += (_, _) => _activePane?.FocusList();
        SourceInitialized += (_, _) => UpdateTitleBar();
        StateChanged += (_, _) => UpdateTitleBar();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTitleBar, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ---------- title bar ----------

    private double _captionButtons = 138; // Windows 11 at 100%, until DWM tells us

    /// <summary>
    /// The tab row is the title bar: it's the drag area, the first pane shows the Orbit icon, the last keeps room for
    /// Windows' minimize/maximize/close. Maximized windows reach past the screen by the resize border, so pad that back in.
    /// </summary>
    private void UpdateTitleBar()
    {
        if (_panes.Count == 0) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        if (hwnd != IntPtr.Zero && NativeTitleBar.CaptionButtonBounds(hwnd) is { } b && b.Width > 0)
            _captionButtons = b.Width / dpi.DpiScaleX;
        var pad = WindowState == WindowState.Maximized ? NativeTitleBar.MaximizedOverhang(dpi.DpiScaleX) : 0;
        var m = new Thickness(pad, pad, pad, pad);
        if (RootGrid.Margin != m) RootGrid.Margin = m;
        for (var i = 0; i < _panes.Count; i++)
            _panes[i].View.SetTitleBar(first: i == 0, captionButtons: i == _panes.Count - 1 ? _captionButtons : 0);
        var caption = Math.Max(30, _panes[0].View.TabRowBottom);
        if (Math.Abs(Chrome.CaptionHeight - caption) > 0.5) Chrome.CaptionHeight = caption;
    }

    private static Location SafeParse(string s)
    {
        var loc = Location.Parse(s);
        return loc is FolderLocation f && !Directory.Exists(f.Path) ? new StartLocation() : loc;
    }

    private static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50 && top >= SystemParameters.VirtualScreenTop - 50 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    // ---------- panes ----------

    private PaneViewModel AddPane()
    {
        var vm = new PaneViewModel();
        var view = new PaneView { DataContext = vm };
        view.HeaderHeightChanged += UpdateChrome;
        view.UpdatePreviewButton(App.Settings.ShowPreview);
        _panes.Add((vm, view));
        return vm;
    }

    /// <summary>
    /// Columns: [space under the sidebar] [pane] ([splitter] [pane]) [space under the preview]. The first pane also covers the
    /// sidebar's space and the last the preview's, so the panes' headers run the full width; the panes keep their bodies clear of it.
    /// </summary>
    private void LayoutPanes()
    {
        PanesGrid.Children.Clear();
        PanesGrid.ColumnDefinitions.Clear();
        PanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        for (var i = 0; i < _panes.Count; i++)
        {
            if (i > 0)
            {
                PanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var splitter = new GridSplitter { Width = 8, HorizontalAlignment = HorizontalAlignment.Stretch, Background = System.Windows.Media.Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
                Grid.SetColumn(splitter, PanesGrid.ColumnDefinitions.Count - 1);
                PanesGrid.Children.Add(splitter);
            }
            PanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            var col = PanesGrid.ColumnDefinitions.Count - 1;
            var first = i == 0;
            var last = i == _panes.Count - 1;
            Grid.SetColumn(_panes[i].View, first ? 0 : col);
            Grid.SetColumnSpan(_panes[i].View, (first ? col + 1 : 1) + (last ? 1 : 0));
            PanesGrid.Children.Add(_panes[i].View);
        }
        PanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        foreach (var p in _panes) p.View.SetActiveLook(p.View == _activePane);
        UpdateChrome();
    }

    private void Chrome_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChrome();

    /// <summary>Keeps the sidebar and preview below the panes' header, and the panes' bodies beside them.</summary>
    private void UpdateChrome()
    {
        if (_panes.Count == 0 || PanesGrid.ColumnDefinitions.Count < 3) return;
        UpdateTitleBar(); // panes added or removed change which one has the icon and the window buttons
        var header = _panes[0].View.HeaderHeight;
        var lead = SidebarColumn.ActualWidth + SidebarSplitterColumn.ActualWidth;
        var previewOn = PreviewHost.Visibility == Visibility.Visible;
        var trail = previewOn ? PreviewSplitterColumn.ActualWidth + PreviewColumn.ActualWidth : 0;
        PanesGrid.ColumnDefinitions[0].Width = new GridLength(lead);
        PanesGrid.ColumnDefinitions[^1].Width = new GridLength(trail);
        for (var i = 0; i < _panes.Count; i++)
            _panes[i].View.SetInsets(i == 0 ? lead : 0, i == _panes.Count - 1 ? (previewOn ? trail : 8) : 0);
        var top = new Thickness(0, header, 0, 0);
        if (Sidebar.Margin != top) Sidebar.Margin = top;
        if (SidebarSplitter.Margin != top) SidebarSplitter.Margin = top;
        if (PreviewSplitter.Margin != top) PreviewSplitter.Margin = top;
        var pm = new Thickness(0, header + 6, 8, 8);
        if (PreviewHost.Margin != pm) PreviewHost.Margin = pm;
    }

    public void SetActivePane(PaneView view)
    {
        if (_activePane == view) return;
        _activePane = view;
        foreach (var p in _panes)
        {
            p.Vm.IsActive = p.View == view;
            p.View.SetActiveLook(p.View == view);
        }
        OnActiveTabChanged(view);
        if (IsPreviewVisible) { _previewDebounce.Stop(); _previewDebounce.Start(); }
    }

    private PaneView ActivePane => _activePane ?? _panes[0].View;
    private TabViewModel? ActiveTab => ActivePane.Tab;

    public void ToggleDualPane()
    {
        if (IsDualPane)
        {
            var (vm, view) = _panes[1];
            if (_activePane == view) SetActivePane(_panes[0].View);
            _panes.RemoveAt(1);
            vm.Dispose();
        }
        else
        {
            AddPane().AddTab(ActiveTab?.Current is FolderLocation f ? f : new StartLocation());
        }
        App.Settings.DualPane = IsDualPane;
        LayoutPanes();
    }

    public void OpenInOtherPane(PaneView from, Location loc)
    {
        if (!IsDualPane) ToggleDualPane();
        var other = _panes.First(p => p.View != from);
        other.Vm.AddTab(loc);
        SetActivePane(other.View);
    }

    public void CloseTab(PaneView view, TabViewModel tab)
    {
        var vm = (PaneViewModel)view.DataContext;
        _closedTabs.Push(tab.Current);
        if (vm.CloseTab(tab)) return;
        // Last tab of this pane: close the pane if there are two, otherwise the window.
        if (IsDualPane) RemovePane(view);
        else Close();
    }

    private void RemovePane(PaneView view)
    {
        var idx = _panes.FindIndex(p => p.View == view);
        if (idx < 0) return;
        var vm = _panes[idx].Vm;
        if (_activePane == view) _activePane = null;
        _panes.RemoveAt(idx);
        vm.Dispose();
        App.Settings.DualPane = IsDualPane;
        LayoutPanes();
        SetActivePane(_panes[0].View);
    }

    // ---------- tab commands (tab right-click menu, drag and drop) ----------

    public bool CanReopenTab => _closedTabs.Count > 0;

    public void ReopenTab(PaneView view)
    {
        if (_closedTabs.Count > 0) view.Vm?.AddTab(_closedTabs.Pop());
    }

    public void CloseOtherTabs(PaneView view, TabViewModel keep, bool onlyToTheRight = false)
    {
        var vm = view.Vm!;
        var start = onlyToTheRight ? vm.Tabs.IndexOf(keep) + 1 : 0;
        foreach (var t in vm.Tabs.Skip(start).Where(t => t != keep).ToList())
        {
            _closedTabs.Push(t.Current);
            vm.CloseTab(t);
        }
        vm.SelectedTab = keep;
    }

    /// <summary>Two panes: closes the pane. One pane: leaves a single This PC tab rather than closing the window.</summary>
    public void CloseAllTabs(PaneView view)
    {
        var vm = view.Vm!;
        foreach (var t in vm.Tabs) _closedTabs.Push(t.Current);
        if (IsDualPane) { RemovePane(view); return; }
        var fresh = vm.AddTab(new StartLocation());
        CloseOtherTabs(view, fresh);
        _closedTabs.Pop(); // CloseOtherTabs pushed them again
    }

    public PaneView? OtherPane(PaneView view) => _panes.FirstOrDefault(p => p.View != view).View;

    /// <summary>Takes a tab out of a pane in this window without closing it. Empties a pane or the window if it was the last tab.</summary>
    public void DetachTab(PaneView view, TabViewModel tab)
    {
        var vm = view.Vm!;
        vm.Detach(tab);
        if (vm.Tabs.Count > 0) return;
        if (IsDualPane) RemovePane(view);
        else { _skipSessionSave = true; Close(); }
    }

    /// <summary>Moves a tab (with its history) into a pane of this window, from any pane of any window.</summary>
    public void MoveTabHere(TabViewModel tab, PaneView from, PaneView to, int? index = null)
    {
        if (from == to)
        {
            to.Vm!.Move(tab, index ?? to.Vm.Tabs.Count);
            return;
        }
        if (Window.GetWindow(from) is MainWindow src) src.DetachTab(from, tab);
        to.Vm!.Insert(tab, index);
        SetActivePane(to);
        Activate();
        to.FocusList();
    }

    /// <summary>Opens a second pane beside <paramref name="target"/> and moves the tab into it.</summary>
    public void SplitWithTab(TabViewModel tab, PaneView from, PaneView target, bool left)
    {
        if (IsDualPane)
        {
            var other = OtherPane(target)!;
            MoveTabHere(tab, from, other == from ? target : other);
            return;
        }
        if (from == target && target.Vm!.Tabs.Count == 1) return; // nothing would be left behind
        if (Window.GetWindow(from) is MainWindow src) src.DetachTab(from, tab);
        var vm = new PaneViewModel();
        var view = new PaneView { DataContext = vm };
        view.HeaderHeightChanged += UpdateChrome;
        view.UpdatePreviewButton(IsPreviewVisible);
        _panes.Insert(left ? 0 : _panes.Count, (vm, view));
        vm.Insert(tab);
        App.Settings.DualPane = true;
        LayoutPanes();
        SetActivePane(view);
        Activate();
    }

    public void MoveTabToOtherPane(PaneView from, TabViewModel tab)
    {
        if (OtherPane(from) is { } other) MoveTabHere(tab, from, other);
        else SplitWithTab(tab, from, from, left: false);
    }

    /// <summary>Moves a tab into a new window, placed at <paramref name="screen"/> (device pixels) when given.</summary>
    public static void TearOffTab(PaneView from, TabViewModel tab, Point? screen = null)
    {
        if (Window.GetWindow(from) is not MainWindow src) return;
        if (!src.IsDualPane && from.Vm!.Tabs.Count == 1) return; // it already is the only thing in its window
        src.DetachTab(from, tab);
        var win = new MainWindow(null, false, tab);
        if (screen is { } p)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(src);
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.WindowState = WindowState.Normal;
            win.Left = p.X / dpi.DpiScaleX - 120;
            win.Top = p.Y / dpi.DpiScaleY - 20;
        }
        win.Show();
        win.Activate();
    }

    /// <summary>Called when the active tab or its location changes: sync sidebar and title.</summary>
    public void OnActiveTabChanged(PaneView view)
    {
        if (view != ActivePane) return;
        var tab = view.Tab;
        Title = tab == null ? "Orbit" : $"{tab.Title} — Orbit";

        _syncingTags = true;
        try
        {
            TagList.SelectedItems.Clear();
            if (tab?.Current is TagLocation t)
            {
                foreach (var vm in _sidebar.Tags.Where(x => t.Include.Contains(x.Id))) TagList.SelectedItems.Add(vm);
                _sidebar.MatchAll = t.Match == TagMatch.All;
            }
        }
        finally { _syncingTags = false; }

        var folder = (tab?.Current as FolderLocation)?.Path?.TrimEnd('\\');
        QuickList.SelectedItem = _sidebar.QuickAccess.FirstOrDefault(n =>
            (n.Target is HomeLocation && tab?.Current is HomeLocation) ||
            (n.Target is StartLocation && tab?.Current is StartLocation) ||
            (n.Target is RecycleBinLocation && tab?.Current is RecycleBinLocation) ||
            (n.Path != null && folder != null && n.Path.TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase)));
        DriveList.SelectedItem = QuickList.SelectedItem == null
            ? _sidebar.Drives.FirstOrDefault(n => n.Path != null && folder != null && n.Path.TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase))
            : null;
        CloudList.SelectedItem = QuickList.SelectedItem == null
            ? _sidebar.CloudFolders.FirstOrDefault(n => n.Path != null && folder != null && n.Path.TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>A folder opened from outside (double-click on the desktop, Win+E, another app): new tab here.</summary>
    public void OpenFromOutside(string path)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (path.Length == 0) return;
        if (Directory.Exists(path)) ActivePane.Vm?.AddTab(new FolderLocation(path));
        else if (Archives.IsArchive(path)) ActivePane.Vm?.AddTab(new ArchiveLocation(Path.GetFullPath(path), ""));
        else if (File.Exists(path)) Shell.Open(path);
    }

    // ---------- longer jobs ----------

    private int _busy;

    /// <summary>Runs work off the UI thread with a small progress toast; errors are shown, not thrown.</summary>
    public async Task<T?> RunBusy<T>(string text, Func<T> work)
    {
        _busy++;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        try { return await Task.Run(work); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Orbit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return default;
        }
        finally
        {
            if (--_busy == 0) Toast.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- preview pane ----------

    private readonly System.Windows.Threading.DispatcherTimer _previewDebounce;
    public bool IsPreviewVisible => PreviewHost.Visibility == Visibility.Visible;

    private PreviewPane? _preview;

    /// <summary>The preview pane, made on first use.</summary>
    public PreviewPane Preview
    {
        get
        {
            if (_preview != null) return _preview;
            _preview = new PreviewPane();
            _preview.CloseRequested += TogglePreview;
            _preview.ResolvePath = item =>
                ActiveTab?.Current is ArchiveLocation arc && item.Size is >= 0 and < 200_000_000
                    ? Task.Run(() => Archives.ExtractToTemp(arc.Archive, [arc.InnerOf(item.FullPath)], arc.Inner).FirstOrDefault())
                    : Task.FromResult<string?>(null);
            PreviewHost.Child = _preview;
            return _preview;
        }
    }

    public void TogglePreview()
    {
        SetPreviewVisible(!IsPreviewVisible);
        App.Settings.ShowPreview = IsPreviewVisible;
    }

    private void SetPreviewVisible(bool show)
    {
        if (show)
        {
            PreviewSplitterColumn.Width = GridLength.Auto;
            PreviewColumn.Width = new GridLength(Math.Max(240, App.Settings.PreviewWidth));
            PreviewColumn.MinWidth = 220;
            PreviewSplitter.Visibility = Visibility.Visible;
            _ = Preview;
            PreviewHost.Visibility = Visibility.Visible;
            UpdatePreview();
        }
        else
        {
            _preview?.Clear();
            PreviewSplitterColumn.Width = new GridLength(0);
            PreviewColumn.MinWidth = 0;
            PreviewColumn.Width = new GridLength(0);
            PreviewSplitter.Visibility = Visibility.Collapsed;
            PreviewHost.Visibility = Visibility.Collapsed;
        }
        foreach (var p in _panes) p.View.UpdatePreviewButton(show);
        Dispatcher.BeginInvoke(UpdateChrome, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Selection changed in a pane: follow it in the preview (debounced so arrowing through a list stays fast).</summary>
    public void OnSelectionChanged(PaneView view)
    {
        if (view != ActivePane || !IsPreviewVisible) return;
        _previewDebounce.Stop();
        _previewDebounce.Start();
    }

    private void UpdatePreview()
    {
        if (!IsPreviewVisible) return;
        Preview.Show(ActivePane.SelectedItems);
    }

    private void OnTagsChangedForPreview() { if (IsPreviewVisible) Preview.RefreshDetails(); }

    public void TogglePlayInPreview() { if (IsPreviewVisible) Preview.TogglePlay(); }

    private void PreviewSplitter_DragCompleted(object sender, DragCompletedEventArgs e) =>
        App.Settings.PreviewWidth = PreviewColumn.ActualWidth;

    // ---------- sidebar: places ----------

    private void Nav_Click(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement((ItemsControl)sender, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: NavEntry n }) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ActivePane.Vm?.AddTab(n.Target);
        else ActiveTab?.Navigate(n.Target);
        ActivePane.FocusList();
    }

    private void Nav_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        if (ItemsControl.ContainerFromElement((ItemsControl)sender, e.OriginalSource as DependencyObject) is ListBoxItem { Content: NavEntry n })
        {
            ActivePane.Vm?.AddTab(n.Target, select: false);
            e.Handled = true;
        }
    }

    private void Nav_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(QuickList, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: NavEntry n } || n.Path == null)
        {
            e.Handled = true;
            return;
        }
        var m = new ContextMenu();
        void Add(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => a(); m.Items.Add(mi); }
        Add("Open in new tab", () => ActivePane.Vm?.AddTab(n.Target));
        Add("Open in new window", () => App.OpenWindow(n.Path));
        if (n.IsPinned)
        {
            m.Items.Add(new Separator());
            Add("Move up", () => MovePin(n.Path, -1));
            Add("Move down", () => MovePin(n.Path, +1));
            Add("Unpin from Quick access", () => TogglePin(n.Path));
        }
        QuickList.ContextMenu = m;
    }

    private void Nav_DragOver(object sender, DragEventArgs e)
    {
        var target = ItemsControl.ContainerFromElement((ItemsControl)sender, e.OriginalSource as DependencyObject) is ListBoxItem { Content: NavEntry n } ? n.Path : null;
        e.Effects = PaneView.DecideEffect(e, target);
        e.Handled = true;
    }

    private async void Nav_Drop(object sender, DragEventArgs e)
    {
        if (ItemsControl.ContainerFromElement((ItemsControl)sender, e.OriginalSource as DependencyObject) is ListBoxItem { Content: NavEntry { Path: { } p } })
        {
            e.Handled = true;
            await PaneView.DoDrop(this, e, p);
        }
    }

    public void TogglePin(string path)
    {
        var pins = App.Settings.Pinned;
        var existing = pins.FindIndex(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) pins.RemoveAt(existing);
        else pins.Add(path);
        AppEvents.RaisePinnedChanged();
    }

    private void MovePin(string path, int delta)
    {
        var pins = App.Settings.Pinned;
        var i = pins.FindIndex(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        var j = i + delta;
        if (i < 0 || j < 0 || j >= pins.Count) return;
        (pins[i], pins[j]) = (pins[j], pins[i]);
        AppEvents.RaisePinnedChanged();
    }

    // ---------- sidebar: tags ----------

    private void UpdateTagHints()
    {
        NoTagsHint.Visibility = _sidebar.Tags.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TagHint.Visibility = _sidebar.Tags.Count is > 0 and < 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TagList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTags || ActiveTab == null) return;
        var ids = TagList.SelectedItems.Cast<TagViewModel>().Select(t => t.Id).ToArray();
        var exclude = ActiveTab.Current is TagLocation cur ? cur.Exclude.Where(x => !ids.Contains(x)).ToArray() : [];
        if (ids.Length == 0 && exclude.Length == 0 && ActiveTab.Current is not TagLocation) return;
        ActiveTab.Navigate(new TagLocation(ids, _sidebar.MatchAll ? TagMatch.All : TagMatch.Any, exclude));
    }

    private void TagList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TagList, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: TagViewModel t }) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            _tagDragStart = e.GetPosition(TagList);
            _draggedTag = t;
        }
        if (e.ChangedButton == MouseButton.Middle)
        {
            ActivePane.Vm?.AddTab(new TagLocation([t.Id], TagMatch.All, []), select: false);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            ExcludeTag(t);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.None && ActiveTab?.Current is not TagLocation
                 && TagList.SelectedItems.Count == 1 && TagList.SelectedItem == t)
        {
            // Already selected (e.g. came back to a folder): clicking again should still open the tag view.
            ActiveTab?.Navigate(new TagLocation([t.Id], _sidebar.MatchAll ? TagMatch.All : TagMatch.Any, []));
        }
    }

    private void TagList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedTag == null) return;
        var p = e.GetPosition(TagList);
        if (Math.Abs(p.X - _tagDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _tagDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var data = new DataObject("Orbit.TagOrder", _draggedTag.Id);
        var row = TagList.ItemContainerGenerator.ContainerFromItem(_draggedTag) as FrameworkElement;
        try
        {
            using (DragGhost.Start(row, TagList)) DragDrop.DoDragDrop(TagList, data, DragDropEffects.Move);
        }
        finally { InsertionLine.Hide(); }
        _draggedTag = null;
    }

    private void TagsHeader_Click(object sender, MouseButtonEventArgs e)
    {
        TagsExpander.IsExpanded = true; // filtering a collapsed list would show nothing
        TagsHeader.Visibility = Visibility.Collapsed;
        TagSearchBorder.Visibility = Visibility.Visible;
        // After the click is done: focusing now would lose to the toggle button the mouse went down on.
        Dispatcher.BeginInvoke(() => TagSearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        e.Handled = true;
    }

    private void TagSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var text = TagSearchBox.Text.Trim();
        var view = CollectionViewSource.GetDefaultView(TagList.ItemsSource);
        view.Filter = item => text.Length == 0 || item is TagViewModel tag &&
            tag.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        view.Refresh();
    }

    private void TagSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        TagSearchBox.Clear();
        TagSearchBorder.Visibility = Visibility.Collapsed;
        TagsHeader.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void ExcludeTag(TagViewModel t)
    {
        if (ActiveTab == null) return;
        var cur = ActiveTab.Current as TagLocation;
        var include = (cur?.Include ?? []).Where(x => x != t.Id).ToArray();
        var exclude = (cur?.Exclude ?? []).Append(t.Id).Distinct().ToArray();
        ActiveTab.Navigate(new TagLocation(include, cur?.Match ?? TagMatch.All, exclude));
    }

    private void Match_Click(object sender, RoutedEventArgs e)
    {
        _sidebar.MatchAll = !_sidebar.MatchAll;
        if (ActiveTab?.Current is TagLocation t)
            ActiveTab.Replace(t with { Match = _sidebar.MatchAll ? TagMatch.All : TagMatch.Any });
    }

    private void NewTag_Click(object sender, RoutedEventArgs e)
    {
        if (TagDialog.CreateNew(this) != null) AppEvents.RaiseTagsChanged();
    }

    private void TagList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TagList, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: TagViewModel t })
        {
            e.Handled = true;
            return;
        }
        var m = new ContextMenu();
        MenuItem Add(string h, string glyph, Action a) { var mi = new MenuItem { Header = h, Icon = TagMenu.Glyph(glyph) }; mi.Click += (_, _) => a(); m.Items.Add(mi); return mi; }
        Add("Open in new tab", "\uEC6C", () => ActivePane.Vm?.AddTab(new TagLocation([t.Id], TagMatch.All, [])));
        Add("Open in new window", "\uE8A7", () => App.OpenWindow(null).ShowTag(t.Id));
        Add("Hide items with this tag", "\uE8D8", () => ExcludeTag(t)).ToolTip = "Alt+click";
        m.Items.Add(new Separator());
        Add("Edit name, icon and color…", "\uE70F", () => { if (TagDialog.Edit(this, t.Tag)) AppEvents.RaiseTagsChanged(); });
        var colors = new MenuItem { Header = "Color", Icon = TagMenu.Glyph("\uE790") };
        foreach (var (name, hex) in TagPalette.Colors)
        {
            var ci = new MenuItem
            {
                Header = name,
                IsChecked = hex.Equals(t.Color, StringComparison.OrdinalIgnoreCase),
                Icon = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = TagBrushes.For(hex), Stroke = TagBrushes.DotStroke, StrokeThickness = 1 },
            };
            ci.Click += (_, _) => { App.Tags.SetTagColor(t.Id, hex); AppEvents.RaiseTagsChanged(); };
            colors.Items.Add(ci);
        }
        colors.Items.Add(new Separator());
        var custom = new MenuItem { Header = "Custom color…", IsChecked = TagPalette.Parse(t.Color) is { } h && !TagPalette.Colors.Any(c => c.Hex == h) };
        custom.Click += (_, _) => { if (TagDialog.Edit(this, t.Tag, customColor: true)) AppEvents.RaiseTagsChanged(); };
        colors.Items.Add(custom);
        m.Items.Add(colors);
        m.Items.Add(new Separator());
        Add("Delete tag…", "\uE74D", () =>
        {
            var msg = t.Count == 0
                ? $"Delete the tag \"{t.Name}\"?"
                : $"Delete the tag \"{t.Name}\"?\n\nIt will be removed from {t.Count} item{(t.Count == 1 ? "" : "s")}. The files themselves are not touched. This can't be undone.";
            if (MessageBox.Show(this, msg, "Delete tag", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            App.Tags.DeleteTag(t.Id);
            AppEvents.RaiseTagsChanged();
        });
        TagList.ContextMenu = m;
    }

    public void NavigateActive(Location loc) => ActiveTab?.Navigate(loc);

    public void ShowTag(long id) => ActiveTab?.Navigate(new TagLocation([id], TagMatch.All, []));

    private void TagList_DragOver(object sender, DragEventArgs e)
    {
        var row = ItemsControl.ContainerFromElement(TagList, e.OriginalSource as DependencyObject) as ListBoxItem;
        var onTag = row is { Content: TagViewModel };
        var reorder = onTag && e.Data.GetData("Orbit.TagOrder") is long;
        e.Effects = reorder ? DragDropEffects.Move
            : onTag && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        if (reorder && e.Data.GetData("Orbit.TagOrder") is long sourceId && row!.Content is TagViewModel target && target.Id != sourceId)
        {
            // Where it will land: moving down puts it after the target row, moving up before it (see MoveTag).
            var ids = _sidebar.Tags.Select(t => t.Id).ToList();
            InsertionLine.Show(row, below: ids.IndexOf(sourceId) < ids.IndexOf(target.Id));
        }
        else InsertionLine.Hide();
        e.Handled = true;
    }

    private void TagList_DragLeave(object sender, DragEventArgs e) => InsertionLine.Hide();

    private void TagList_Drop(object sender, DragEventArgs e)
    {
        InsertionLine.Hide();
        if (ItemsControl.ContainerFromElement(TagList, e.OriginalSource as DependencyObject) is not ListBoxItem { Content: TagViewModel t }) return;
        if (e.Data.GetData("Orbit.TagOrder") is long sourceId)
        {
            _sidebar.MoveTag(sourceId, t.Id);
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        try
        {
            Undo.ChangeTag(files, t.Id, add: true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Tag"); }
    }

    // ---------- menus & commands ----------

    public void ShowMoreMenu(UIElement anchor)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        MenuItem Add(string h, string glyph, Action a, string? g = null) { var mi = new MenuItem { Header = h, Icon = TagMenu.Glyph(glyph), InputGestureText = g ?? "" }; mi.Click += (_, _) => a(); m.Items.Add(mi); return mi; }
        Add("New window", "\uE8A7", () => App.OpenWindow((ActiveTab?.Current as FolderLocation)?.Path), "Ctrl+N");
        Add("New tab", "\uEC6C", () => ActivePane.Vm?.AddTab(ActiveTab?.Current is FolderLocation f ? f : new StartLocation()), "Ctrl+T");
        Add("Two panes", "\uE89F", ToggleDualPane, "Ctrl+\\").IsChecked = IsDualPane;
        Add("Show hidden items", "\uE7B3", ToggleHidden, "Ctrl+H").IsChecked = App.Settings.ShowHidden;
        m.Items.Add(new Separator());
        Add(Undo.UndoText ?? "Undo", "\uE7A7", () => _ = Undo.UndoAsync(this), "Ctrl+Z").IsEnabled = Undo.UndoText != null;
        Add(Undo.RedoText ?? "Redo", "\uE7A6", () => _ = Undo.RedoAsync(this), "Ctrl+Y").IsEnabled = Undo.RedoText != null;
        m.Items.Add(new Separator());
        Add("Search this PC…", "\uE721", () => ActivePane.FocusAddress(), "Ctrl+L");
        if (ActiveTab?.FolderPath is { } folder)
        {
            Add("Copy folder path", "\uE62F", () => Shell.CopyText(folder));
            Add("Open in Windows Explorer", "\uEC50", () => Shell.OpenInWindowsExplorer(folder));
        }
        m.Items.Add(new Separator());
        if (DefaultExplorer.IsDefault)
            Add("Stop opening folders in Orbit", "\uE7A7", () =>
            {
                DefaultExplorer.Restore();
                MessageBox.Show(this, "Folders open in Windows Explorer again.", "Orbit");
            });
        else
            Add("Open folders in Orbit by default…", "\uE73E", () => OfferDefaultExplorer());
        var signIn = new MenuItem { Header = "Start Orbit when I sign in", IsCheckable = true, IsChecked = Services.Background.StartsAtSignIn, Icon = TagMenu.Glyph("\uE7E8") };
        signIn.Click += (_, _) => { try { Services.Background.StartsAtSignIn = signIn.IsChecked; } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Orbit"); } };
        signIn.ToolTip = "Orbit waits in the background (tray icon), so the first folder after signing in opens instantly";
        m.Items.Add(signIn);
        Add("Command palette", "\uE756", ShowCommandPalette, "Ctrl+Shift+P");
        Add("Keyboard shortcuts", "\uE765", ShowShortcuts);
        m.Items.Add(new Separator());
        Add("Quit Orbit", "\uE7E8", Services.Background.Quit).ToolTip = "Close every window and stop Orbit running in the background";
        m.IsOpen = true;
    }

    /// <summary>Asks, then makes folders, drives and Win+E open in Orbit. Returns true if it was switched on.</summary>
    public bool OfferDefaultExplorer()
    {
        var r = MessageBox.Show(this,
            "Double-clicking folders and drives, and Win+E, will open Orbit instead of Windows Explorer (for your user account only).\n\n" +
            "The desktop and taskbar are not affected. You can switch back from the … menu at any time.",
            "Use Orbit as your file explorer", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return false;
        try { DefaultExplorer.MakeDefault(); return true; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Orbit"); return false; }
    }

    // ---------- command palette ----------

    public CommandPalette? OpenPalette { get; private set; }

    public void ShowCommandPalette()
    {
        if (OpenPalette != null) return;
        OpenPalette = new CommandPalette(this, PaletteCommands());
        OpenPalette.Closed += (_, _) => OpenPalette = null;
        OpenPalette.Show();
    }

    private IEnumerable<PaletteCommand> PaletteCommands()
    {
        const string W = "Window", T = "Tag", G = "Go";
        var pane = ActivePane;
        var paths = pane.SelectedItems.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
        var inArchive = ActiveTab?.Current is ArchiveLocation;

        foreach (var c in pane.PaletteCommands()) yield return c;

        yield return new("New tab", "\uEC6C", () => ActivePane.Vm?.AddTab(ActiveTab?.Current is FolderLocation f ? f : new StartLocation()), "Ctrl+T", W);
        yield return new("Close tab", "\uE8BB", () => { if (ActiveTab != null) CloseTab(ActivePane, ActiveTab); }, "Ctrl+W", W);
        yield return new("Reopen closed tab", "\uE7A7", () => ReopenTab(ActivePane), "Ctrl+Shift+T", W, CanReopenTab);
        yield return new("New window", "\uE8A7", () => App.OpenWindow((ActiveTab?.Current as FolderLocation)?.Path), "Ctrl+N", W);
        yield return new(IsDualPane ? "One pane" : "Two panes", "\uE89F", ToggleDualPane, "Ctrl+\\", W);
        yield return new("Switch pane", "\uE89F", () => { var o = OtherPane(ActivePane); if (o != null) { SetActivePane(o); o.FocusList(); } }, "F6", W, IsDualPane);
        yield return new(IsPreviewVisible ? "Hide preview pane" : "Show preview pane", "\uE8A1", TogglePreview, "Alt+P", W);
        yield return new(App.Settings.ShowHidden ? "Hide hidden items" : "Show hidden items", "\uE7B3", ToggleHidden, "Ctrl+H", W);
        yield return new(Undo.UndoText ?? "Undo", "\uE7A7", () => _ = Undo.UndoAsync(this), "Ctrl+Z", W, Undo.UndoText != null);
        yield return new(Undo.RedoText ?? "Redo", "\uE7A6", () => _ = Undo.RedoAsync(this), "Ctrl+Y", W, Undo.RedoText != null);
        yield return new("Keyboard shortcuts", "\uE765", ShowShortcuts, null, W);

        foreach (var tag in App.Tags.GetTags())
        {
            yield return new("Show tag: " + tag.Name, "\uE8EC", () => ShowTag(tag.Id), null, T);
            if (paths.Count > 0 && !inArchive)
            {
                yield return new("Add tag: " + tag.Name, "\uE710", () => Undo.ChangeTag(paths, tag.Id, add: true), null, T);
                yield return new("Remove tag: " + tag.Name, "\uE738", () => Undo.ChangeTag(paths, tag.Id, add: false), null, T);
            }
        }

        yield return new("Home", "\uE80F", () => ActiveTab?.Navigate(new StartLocation()), null, G);
        yield return new("This PC", "\uE7F8", () => ActiveTab?.Navigate(new HomeLocation()), null, G);
        yield return new("Recycle Bin", "\uE74D", () => ActiveTab?.Navigate(new RecycleBinLocation()), null, G);
        foreach (var n in _sidebar.QuickAccess.Concat(_sidebar.CloudFolders).Concat(_sidebar.Drives))
            if (n.Target is FolderLocation fl) yield return new("Go to " + n.Name, n.Glyph, () => ActiveTab?.Navigate(fl), null, G);
    }

    private void ShowShortcuts() => MessageBox.Show(this, """
        Ctrl+Shift+P           Command palette: find any command, tag or folder
        Ctrl+T / Ctrl+W        New tab / close tab   (Ctrl+Shift+T reopens)
        Ctrl+Tab, Ctrl+1…9     Switch tabs
        Ctrl+N                 New window
        Ctrl+\                 One or two panes;  F6 switches pane
        Ctrl+L, Alt+D          Type a path (or text to search the PC)
        Ctrl+F, Ctrl+E         Search the current folder
        Alt+Left/Right/Up      Back / forward / up;  Backspace = back
        Ctrl+G                 Tag the selection
        F2  ·  Del  ·  Shift+Del   Rename · recycle · delete permanently
        Ctrl+X/C/V             Cut / copy / paste;  Ctrl+Shift+C copies paths
        Ctrl+Z / Ctrl+Y        Undo / redo (rename, move, copy, delete, new folder, tags)
        Ctrl+Shift+N           New folder
        Ctrl+Shift+E           Extract the selected archive here
        Ctrl+Shift+1/2/3/6     Extra large / large / medium icons / details
        Shift+click a column   Sort by it second
        Ctrl+H                 Show hidden items
        Alt+Enter              Properties
        Alt+P                  Preview pane
        Shift+right-click      Windows' full context menu

        Sidebar: click a tag to see everything with it, Ctrl+click to combine tags,
        Alt+click to hide items with a tag. Drop files on a tag to tag them.
        """, "Keyboard shortcuts");

    public void ToggleHidden()
    {
        App.Settings.ShowHidden = !App.Settings.ShowHidden;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
            foreach (var p in w._panes)
                foreach (var t in p.Vm.Tabs)
                    if (t.IsFolder) t.Refresh();
    }

    public void MarkCut(IReadOnlyCollection<string> paths)
    {
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
            foreach (var p in w._panes)
                foreach (var t in p.Vm.Tabs)
                    foreach (var i in t.Items)
                        i.IsCut = set.Contains(i.FullPath);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { ActiveTab?.GoBack(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { ActiveTab?.GoForward(); e.Handled = true; }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var pane = ActivePane.Vm;
        if (pane == null) return;
        var inTextBox = Keyboard.FocusedElement is TextBox or ICSharpCode.AvalonEdit.Editing.TextArea;

        switch (key)
        {
            case Key.P when ctrl && shift: ShowCommandPalette(); break;
            case Key.T when ctrl && shift: ReopenTab(ActivePane); break;
            case Key.Z when ctrl && !shift && !inTextBox: _ = Undo.UndoAsync(this); break;
            case Key.Y when ctrl && !inTextBox: _ = Undo.RedoAsync(this); break;
            case Key.Z when ctrl && shift && !inTextBox: _ = Undo.RedoAsync(this); break;
            case Key.T when ctrl: pane.AddTab(ActiveTab?.Current is FolderLocation f ? f : new StartLocation()); break;
            case Key.W when ctrl: if (ActiveTab != null) CloseTab(ActivePane, ActiveTab); break;
            case Key.F4 when ctrl: if (ActiveTab != null) CloseTab(ActivePane, ActiveTab); break;
            case Key.Tab when ctrl:
            {
                var i = pane.SelectedTab == null ? 0 : pane.Tabs.IndexOf(pane.SelectedTab);
                pane.SelectedTab = pane.Tabs[(i + (shift ? -1 : 1) + pane.Tabs.Count) % pane.Tabs.Count];
                break;
            }
            case >= Key.D1 and <= Key.D9 when ctrl:
            {
                var n = key == Key.D9 ? pane.Tabs.Count - 1 : key - Key.D1;
                if (n < pane.Tabs.Count) pane.SelectedTab = pane.Tabs[n];
                break;
            }
            case Key.N when ctrl && !shift && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt): App.OpenWindow((ActiveTab?.Current as FolderLocation)?.Path); break;
            case Key.L when ctrl: ActivePane.FocusAddress(); break;
            case Key.D when alt: ActivePane.FocusAddress(); break;
            case Key.F or Key.E when ctrl && !shift: ActivePane.FocusSearch(); break;
            case Key.F3: ActivePane.FocusSearch(); break;
            case Key.H when ctrl: ToggleHidden(); break;
            case Key.Left when alt: ActiveTab?.GoBack(); break;
            case Key.Right when alt: ActiveTab?.GoForward(); break;
            case Key.Up when alt: ActiveTab?.GoUp(); break;
            case Key.F5: ActiveTab?.Refresh(); break;
            case Key.Oem5 or Key.OemBackslash when ctrl: ToggleDualPane(); break;
            case Key.P when alt: TogglePreview(); break;
            case Key.F6 when IsDualPane:
            {
                var other = _panes.First(p => p.View != ActivePane).View;
                SetActivePane(other);
                other.FocusList();
                break;
            }
            default: return;
        }
        e.Handled = true;
    }

    private void SidebarSplitter_DragCompleted(object sender, DragCompletedEventArgs e) =>
        App.Settings.SidebarWidth = SidebarColumn.ActualWidth;

    // ---------- session ----------

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_skipSessionSave)
        {
            foreach (var p in _panes) p.Vm.Dispose();
            _sidebar.Dispose();
            return;
        }
        var s = App.Settings;
        s.PaneTabs = _panes.Select(p => p.Vm.Tabs.Select(t => t.Current.Serialize()).ToList()).ToList();
        s.PaneSelectedTab = _panes.Select(p => p.Vm.SelectedTab == null ? 0 : p.Vm.Tabs.IndexOf(p.Vm.SelectedTab)).ToList();
        s.DualPane = IsDualPane;
        s.Maximized = WindowState == WindowState.Maximized;
        var b = RestoreBounds;
        if (!b.IsEmpty) { s.Left = b.Left; s.Top = b.Top; s.Width = b.Width; s.Height = b.Height; }
        s.Save();
        foreach (var p in _panes) p.Vm.Dispose();
        _sidebar.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        AppEvents.TagsChanged -= OnTagsChangedForPreview;
        _preview?.Clear();
        base.OnClosed(e);
        if (!App.IsTestRun && !Application.Current.Windows.OfType<MainWindow>().Any()) Services.Background.OnLastWindowClosed();
    }
}
