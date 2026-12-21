using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
        // Leave room for the window buttons that sit in our header: traffic lights on the left (macOS), caption buttons on the right (Windows).
        HeaderGrid.Margin = OperatingSystem.IsMacOS() ? new Thickness(80, 0, 12, 0) : new Thickness(12, 0, 150, 0);
        Header.PointerPressed += OnHeaderPressed;
        PathBox.KeyDown += OnPathKeyDown;
        PathBox.LostFocus += (_, _) => _vm?.ResetPathText();
        Grid.SelectionChanged += (_, _) => { if (_vm != null) _vm.Selection = SelectedItems(); };
        Grid.DoubleTapped += OnGridDoubleTapped;
        Grid.ContextRequested += OnGridContextRequested;
        // Tunnel: the DataGrid handles Enter itself (moves to the next row) before a bubbling handler would see it.
        Grid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVmChanged;
        _vm.RestoreSelection = rows =>
        {
            Grid.SelectedItems.Clear();
            foreach (var r in rows) Grid.SelectedItems.Add(r);
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm?.Dispose();
        base.OnClosed(e);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsTagView)) Grid.Columns.First(c => (c.Header as string) == "Folder").IsVisible = _vm!.IsTagView;
    }

    private List<ItemViewModel> SelectedItems() => Grid.SelectedItems.OfType<ItemViewModel>().ToList();

    private static bool CommandKey(KeyModifiers m) => m.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    // ---------- header ----------

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        // Drag the window by the empty parts of the header.
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(true) == null && v.FindAncestorOfType<TextBox>(true) == null
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else BeginMoveDrag(e);
        }
    }

    private void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm?.GoToPathTextCommand.Execute(null); Grid.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _vm?.ResetPathText(); Grid.Focus(); e.Handled = true; }
    }

    // ---------- sidebar ----------

    private void OnPlaceTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PlaceViewModel p) _vm?.NavigateFolder(p.Path);
    }

    private void OnTagTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TagViewModel t) _vm?.ClickTag(t, CommandKey(e.KeyModifiers));
    }

    private async void OnNewTagClick(object? sender, RoutedEventArgs e)
    {
        if (await PromptWindow.AskTag(this) is { } r) _vm?.CreateTagAndApply(r.Name, r.Color, []);
    }

    // ---------- file list ----------

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<DataGridRow>(true)?.DataContext is ItemViewModel item) _vm?.Open(item);
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        var sel = SelectedItems();
        if (_vm == null) return;
        if (e.Key == Key.Enter && sel.Count == 1) { _vm.Open(sel[0]); e.Handled = true; }
        else if (e.Key == Key.Space && sel.Count > 0 && App.Shell.SupportsQuickLook) { App.Shell.QuickLook(sel.Select(s => s.FullPath).ToList()); e.Handled = true; }
        else if ((e.Key == Key.Back && CommandKey(e.KeyModifiers) || e.Key == Key.Delete) && sel.Count > 0) { _vm.MoveToTrash(sel); e.Handled = true; }
        else if (e.Key == Key.Up && CommandKey(e.KeyModifiers)) { _vm.GoUp(); e.Handled = true; }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None) { _vm.GoBack(); e.Handled = true; }
    }

    private void OnGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm == null) return;
        var row = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(true);
        ContextMenu menu;
        if (row?.DataContext is ItemViewModel item)
        {
            // Right-click on an unselected row selects just that row, as Finder and Explorer do.
            if (!Grid.SelectedItems.Contains(item)) { Grid.SelectedItems.Clear(); Grid.SelectedItems.Add(item); }
            menu = BuildItemMenu(SelectedItems());
        }
        else
        {
            Grid.SelectedItems.Clear();
            menu = BuildBackgroundMenu();
        }
        menu.Placement = PlacementMode.Pointer;
        menu.Open(Grid);
        e.Handled = true;
    }

    private ContextMenu BuildItemMenu(List<ItemViewModel> items)
    {
        var vm = _vm!;
        var shell = App.Shell;
        var first = items[0];
        var paths = items.Select(i => i.FullPath).ToList();
        var menu = new ContextMenu();
        var list = menu.Items;

        list.Add(Item("Open", () => { foreach (var i in items) vm.Open(i); }));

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

        // Tags: a check for tags every selected item has, a dash for tags only some have.
        var tagsMenu = new MenuItem { Header = "Tags" };
        var itemTags = items.Select(i => App.Tags.GetTagIds(i.Entry)).ToList();
        foreach (var t in vm.Tags)
        {
            var have = itemTags.Count(ids => ids.Contains(t.Id));
            var mi = new MenuItem
            {
                Header = have > 0 && have < items.Count ? $"{t.Name}  (some)" : t.Name,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = have == items.Count,
                Icon = new TextBlock { Text = t.Icon, Foreground = t.Brush, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            };
            var id = t.Id;
            mi.Click += (_, _) => vm.ToggleTag(items, id);
            tagsMenu.Items.Add(mi);
        }
        if (vm.Tags.Count > 0) tagsMenu.Items.Add(new Separator());
        tagsMenu.Items.Add(Item("New tag…", async () =>
        {
            if (await PromptWindow.AskTag(this) is { } r) vm.CreateTagAndApply(r.Name, r.Color, items);
        }));
        list.Add(tagsMenu);
        list.Add(new Separator());

        list.Add(Item("Rename…", async () =>
        {
            if (await PromptWindow.Ask(this, "Rename", $"New name for \"{first.Name}\"", first.Name, "Rename", selectStem: first.IsFile) is { } name)
                vm.Rename(first, name);
        }, enabled: items.Count == 1));
        list.Add(Item(items.Count == 1 ? "Copy path" : "Copy paths", async () =>
        {
            if (Clipboard is { } cb) await cb.SetTextAsync(string.Join(Environment.NewLine, paths));
        }));
        list.Add(Item($"Show in {shell.FileManagerName}", () => shell.Reveal(first.FullPath)));
        if (shell.SupportsQuickLook) list.Add(Item("Quick Look", () => shell.QuickLook(paths)));
        list.Add(Item("Open in Terminal", () => shell.OpenTerminal(first.IsDirectory ? first.FullPath : Path.GetDirectoryName(first.FullPath)!)));
        list.Add(new Separator());
        list.Add(Item($"Move to {shell.TrashName}", () => vm.MoveToTrash(items)));
        return menu;
    }

    private ContextMenu BuildBackgroundMenu()
    {
        var vm = _vm!;
        var shell = App.Shell;
        var folder = vm.Current.Folder;
        var menu = new ContextMenu();
        var list = menu.Items;
        list.Add(Item("New folder", async () =>
        {
            if (await PromptWindow.Ask(this, "New folder", "Folder name", vm.FreeName("untitled folder"), "Create") is { } name)
                Select(vm.NewFolder(name));
        }, enabled: folder != null));
        list.Add(Item("New file…", async () =>
        {
            // Any name and extension: "notes.md", "script.py", "Makefile".
            if (await PromptWindow.Ask(this, "New file", "File name, with any extension", vm.FreeName("untitled", ".txt"), "Create", selectStem: true) is { } name)
                Select(vm.NewFile(name));
        }, enabled: folder != null));
        list.Add(new Separator());
        if (folder != null)
        {
            list.Add(Item("Open in Terminal", () => shell.OpenTerminal(folder)));
            list.Add(Item($"Show in {shell.FileManagerName}", () => shell.Reveal(folder)));
            list.Add(Item("Copy path", async () => { if (Clipboard is { } cb) await cb.SetTextAsync(folder); }));
            list.Add(new Separator());
        }
        list.Add(Item("Refresh", vm.Refresh));
        return menu;
    }

    /// <summary>Selects a just-created item once the list has reloaded.</summary>
    private async void Select(string? path)
    {
        if (path == null || _vm == null) return;
        await _vm.LoadAsync();
        var row = _vm.Items.FirstOrDefault(i => i.FullPath == path);
        if (row == null) return;
        Grid.SelectedItems.Clear();
        Grid.SelectedItems.Add(row);
        Grid.ScrollIntoView(row, null);
    }

    private static MenuItem Item(string header, Action action, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Item(string header, Func<Task> action, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += async (_, _) => await action();
        return mi;
    }
}
