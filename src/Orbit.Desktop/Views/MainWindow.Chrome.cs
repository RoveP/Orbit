using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Win32Chrome = Orbit.Desktop.Services.Platform.Win32Chrome;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Shell;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Pages;

namespace Orbit.Desktop.Views;

/// <summary>
/// The window's frame, as the first Orbit had it: tabs as the title bar, the breadcrumb address, the command bar,
/// the sidebar's sections, an Orbit's header with Group by, and a column per attribute in the details view.
/// </summary>
public partial class MainWindow
{
    private KeyModifiers _pressModifiers;
    private AppServices? _watched;

    private void SetUpChrome()
    {
        // Under Mica the window is see-through (Windows 11); elsewhere it gets the theme's solid color.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty) UpdateBackground();
            else if (e.Property == IsExtendedIntoWindowDecorationsProperty || e.Property == WindowStateProperty) UpdateTitleBarInsets();
        };
        if (OperatingSystem.IsWindows() && Win32Chrome.IsSupported)
        {
            // Avalonia draws nothing where the app has no background; DWM puts Mica there.
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            _chrome = new Win32Chrome(this) { IsCaption = HitTestCaption };
            _chrome.Changed += UpdateTitleBarInsets;
        }
        else if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 40;
        }
        UpdateBackground();
        UpdateTitleBarInsets();
        SetUpSidebarWidth();
        AddHandler(PointerPressedEvent, (_, e) => _pressModifiers = e.KeyModifiers, RoutingStrategies.Tunnel, handledEventsToo: true);
        Closed += (_, _) => { if (_watched != null) { _watched.TagsChanged -= OnStoreChanged; _watched.OrbitsChanged -= OnStoreChanged; } };
    }

    private void WatchServices()
    {
        var services = _vm?.App;
        if (services == _watched) return;
        if (_watched != null) { _watched.TagsChanged -= OnStoreChanged; _watched.OrbitsChanged -= OnStoreChanged; }
        _watched = services;
        if (_watched != null) { _watched.TagsChanged += OnStoreChanged; _watched.OrbitsChanged += OnStoreChanged; }
    }

    private void OnStoreChanged() => Dispatcher.UIThread.Post(() => { UpdateAttributeColumns(); UpdateOrbitHeader(); });

    private void UpdateBackground()
    {
        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica || _chrome != null)
            Background = Brushes.Transparent;
        else this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("OrbitWindowBrush");
    }

    private Win32Chrome? _chrome;

    /// <summary>
    /// Room for the system's window buttons, as the first Orbit left it: on Windows the tab row stops short of DWM's
    /// buttons (and a maximized window, which reaches past the screen's edges, keeps its content on screen); on macOS it
    /// starts after the traffic lights.
    /// </summary>
    private void UpdateTitleBarInsets()
    {
        var mac = OperatingSystem.IsMacOS();
        AppIcon.IsVisible = !mac;
        if (_chrome != null)
        {
            TabRow.Margin = new Thickness(2, 6, 6 + _chrome.CaptionButtonsWidth, 0);
            RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(_chrome.MaximizedOverhang) : default;
        }
        else TabRow.Margin = new Thickness(IsExtendedIntoWindowDecorations && mac && WindowState != WindowState.FullScreen ? 76 : 2, 6, 6, 0);
    }

    /// <summary>Which part of the window a point is: the tab row's empty space drags it, the app icon opens its menu.</summary>
    private Win32Chrome.HitArea HitTestCaption(Point p)
    {
        if (this.InputHitTest(p) is not Visual hit) return Win32Chrome.HitArea.Client;
        if (hit == AppIcon) return Win32Chrome.HitArea.SystemMenu;
        if (hit == TabRow || hit == TabHeader) return Win32Chrome.HitArea.Caption;
        // The tab strip's own empty space (after the last tab) too
        if (hit == TabStrip || hit is Avalonia.Controls.Presenters.ItemsPresenter or StackPanel && hit.FindAncestorOfType<ListBoxItem>() == null && hit.FindAncestorOfType<ListBox>() == TabStrip)
            return Win32Chrome.HitArea.Caption;
        // Above the tab row, the window's top edge
        if (p.Y < TabRow.Bounds.Top + RootGrid.Margin.Top) return Win32Chrome.HitArea.Caption;
        return Win32Chrome.HitArea.Client;
    }

    private void ApplySidebarWidth()
    {
        if (_vm?.App.Settings is { } s && s.SidebarWidth > 0) MainArea.ColumnDefinitions[0].Width = new GridLength(s.SidebarWidth);
    }

    /// <summary>The sidebar's width, kept in settings when its edge is dragged.</summary>
    private void SetUpSidebarWidth()
    {
        SidebarSplitter.DragCompleted += (_, _) =>
        {
            if (_vm?.App.Settings is not { } s) return;
            s.SidebarWidth = Math.Round(MainArea.ColumnDefinitions[0].ActualWidth);
            s.Save();
        };
    }

    // ---------- title bar ----------

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        // Only the empty space: tabs and buttons handle their own presses.
        if (e.Source != TabRow && e.Source is not DockPanel || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) { }

    // ---------- address ----------

    private void OnCrumbClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is Crumb { Target: { } target } && _tab != null && !target.Equals(_tab.Current)) _tab.Navigate(target);
        e.Handled = true;
    }

    // ---------- sidebar ----------

    /// <summary>A click on a sidebar row shows it; Ctrl/Cmd+click adds a value or attribute to those shown.</summary>
    private void OnSideClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || (sender as Control)?.DataContext is not SidebarEntry entry) return;
        if (_pressModifiers.HasFlag(PlatformKeys.Command) && entry.Target is TagNav { OrbitId: null }) vm.Combine(entry);
        else vm.Navigate(entry.Target);
    }

    private void OnMatchClick(object? sender, RoutedEventArgs e) => _vm?.ToggleMatch();
    /// <summary>An attribute's chevron folds its values (and doesn't open the attribute).</summary>
    private void OnAttributeChevronPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: AttributeEntry a } && _vm != null && _vm.ToggleCommand.CanExecute(a)) _vm.ToggleCommand.Execute(a);
        e.Handled = true;
    }

    private void OnTagsSectionToggle(object? sender, RoutedEventArgs e) { if (_vm != null) _vm.TagsExpanded = !_vm.TagsExpanded; }
    private void OnPlacesToggle(object? sender, RoutedEventArgs e) { if (_vm != null) _vm.PlacesExpanded = !_vm.PlacesExpanded; }
    private void OnQuickAccessToggle(object? sender, RoutedEventArgs e) { if (_vm != null) _vm.QuickAccessExpanded = !_vm.QuickAccessExpanded; }
    private void OnDrivesToggle(object? sender, RoutedEventArgs e) { if (_vm != null) _vm.DrivesExpanded = !_vm.DrivesExpanded; }
    private void OnFoldAllClick(object? sender, RoutedEventArgs e) { if (_vm != null) _vm.FoldAll(!_vm.AllFolded); }

    // ---------- command bar ----------

    private void OnNewFolderButton(object? sender, RoutedEventArgs e) => _ = NewFolderAsync();
    private void OnCutButton(object? sender, RoutedEventArgs e) => Copy(cut: true);
    private void OnCopyButton(object? sender, RoutedEventArgs e) => Copy(cut: false);
    private void OnPasteButton(object? sender, RoutedEventArgs e) => _ = PasteAsync();
    private void OnRenameButton(object? sender, RoutedEventArgs e) => _ = RenameAsync();
    private void OnDeleteButton(object? sender, RoutedEventArgs e) => _ = DeleteAsync(permanently: false);
    private void OnPreviewToggle(object? sender, RoutedEventArgs e) => ShowPreview(PreviewToggle.IsChecked == true);

    private void OnMoreButton(object? sender, RoutedEventArgs e)
    {
        var items = new List<Control>
        {
            Item("New Orbit…", () => _ = NewOrbitAsync()),
            Item("New attribute…", () => _ = RunCommandAsync(PageCommands.NewAttribute)),
            Item("Rules…", () => _ = ShowRulesAsync()),
            new Separator(),
            Item(Services.Settings.ShowHidden ? "Hide hidden items" : "Show hidden items", ToggleHidden),
            Item("Command palette…", () => _ = OpenPaletteAsync(), "Mod+K"),
            new Separator(),
        };
        foreach (var (title, run) in PlatformSettings()) items.Add(Item(title, run));
        items.Add(new Separator());
        items.Add(Item("Home", () => _tab?.Navigate(new HomeNav())));
        items.Add(Item("Welcome to Orbit", () => _tab?.Navigate(new WelcomeNav())));
        ShowMenu(items, MoreButton, PlacementMode.BottomEdgeAlignedRight);
    }

    // ---------- an Orbit's header ----------

    private void OnOrbitEdit(object? sender, RoutedEventArgs e)
    {
        if (_tab?.Current is TagNav { OrbitId: { } id } && Services.Store.GetOrbits().FirstOrDefault(o => o.Id == id) is { } orbit) _ = EditOrbitAsync(orbit);
    }

    /// <summary>
    /// An Orbit's dashboard header: its icon and name, what it shows (as value pills), and "Group by" with a chip per
    /// attribute that its items have a value of (the Orbit's own first). Clicking a chip groups by it, or stops.
    /// </summary>
    private void UpdateOrbitHeader()
    {
        GroupBar.Children.Clear();
        OrbitShows.Children.Clear();
        if (_vm == null || _tab is not { Current: TagNav { OrbitId: { } orbitId } loc } tab
            || Services.Store.GetOrbits().FirstOrDefault(o => o.Id == orbitId) is not { } orbit)
        {
            OrbitHeader.IsVisible = false;
            return;
        }
        var store = Services.Store;
        OrbitHeader.IsVisible = true;
        OrbitGlyph.Icon = TagIcons.Find("orbit");
        OrbitGlyph.Brush = new ImmutableSolidColorBrush(Chips.ParseColor(orbit.Color ?? "#8B5CF6"));
        OrbitTitle.Text = orbit.Name;
        var subtle = Brush("OrbitSubtleTextBrush");
        var pillFill = Brush("OrbitHoverBrush");

        // What it shows: "All of  [Team: Red]  [any Feature]  ·  3 items"
        var pills = loc.Values.Select(store.GetTag).OfType<Tag>()
            .Select(v => (Icon: v.AttributeId is { } a && store.GetAttribute(a) is { } attr ? TagIcons.Find(attr.Icon) : TagIcons.Find(v.Icon), v.Color, Text: v.FullName))
            .Concat(loc.Attributes.Select(store.GetAttribute).OfType<TagAttribute>().Select(a => (Icon: TagIcons.Find(a.Icon), a.Color, Text: "any " + a.Name)))
            .ToList();
        if (pills.Count > 1)
            OrbitShows.Children.Add(new TextBlock { Text = loc.Match == TagMatch.All ? "All of" : "Any of", Foreground = subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        foreach (var p in pills)
            OrbitShows.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 9, 3),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = pillFill,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TagGlyph { Icon = p.Icon, Brush = new ImmutableSolidColorBrush(Chips.ParseColor(p.Color)), Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = p.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            });
        var count = tab.Rows.Count;
        OrbitShows.Children.Add(new TextBlock
        {
            Text = (pills.Count > 0 ? "·  " : "") + (tab.IsLoading && count == 0 ? "Loading…" : count == 1 ? "1 item" : $"{count:N0} items"),
            Foreground = subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0),
        });

        // Group by: only attributes something in the Orbit has a value of, the Orbit's own first.
        var used = tab.Rows.SelectMany(r => r.Chips).Select(c => c.AttributeId ?? 0).ToHashSet();
        var grouped = tab.Group == GroupBy.Attribute ? tab.GroupAttribute : null;
        var own = loc.Values.Select(store.GetTag).OfType<Tag>().Select(v => v.AttributeId).OfType<long>().Concat(loc.Attributes);
        var choices = own.Concat(Services.Order.Sort(store.GetAttributes()).Select(a => a.Id)).Distinct()
            .Where(a => used.Contains(a) || a == grouped)
            .Select(store.GetAttribute).OfType<TagAttribute>().ToList();
        GroupBar.Children.Add(new TextBlock
        {
            Text = choices.Count > 0 ? "Group by" : "Nothing here has attributes to group by yet.",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 12.5, Foreground = subtle,
        });
        foreach (var attr in choices)
        {
            var id = attr.Id;
            var on = grouped == id;
            var chip = new ToggleButton
            {
                Classes = { "chip" },
                IsChecked = on,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TagGlyph { Icon = TagIcons.Find(attr.Icon), Brush = new ImmutableSolidColorBrush(Chips.ParseColor(attr.Color ?? "#9C9CA8")), Width = 13, Height = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = attr.Name, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            ToolTip.SetTip(chip, on ? $"Stop grouping by {attr.Name}" : $"Group by {attr.Name}");
            chip.Click += (_, _) => _tab?.GroupItemsBy(on ? GroupBy.None : GroupBy.Attribute, on ? null : id);
            GroupBar.Children.Add(chip);
        }
    }

    /// <summary>A brush of the theme in use (light or dark).</summary>
    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;

    // ---------- attribute columns ----------

    /// <summary>One column per attribute an item in the list has a value of, in sidebar order (or none in one-column mode).</summary>
    private void UpdateAttributeColumns()
    {
        if (_vm == null || _tab == null) { _columns.Attributes = []; return; }
        var used = _tab.Rows.SelectMany(r => r.Chips).Select(c => c.AttributeId ?? 0).ToHashSet();
        _columns.Attributes = Services.Order.Sort(Services.Store.GetAttributes())
            .Where(a => used.Contains(a.Id))
            .Select(a => new AttributeColumn(a.Id, a.Name, TagIcons.Find(a.Icon)))
            .ToList();
    }

    // ---------- the system's icons in the details view ----------

    private void LoadSmallIcon(Control container)
    {
        if (container.DataContext is not ItemRow row || row.SmallIcon != null || row.InArchive != null || row.Trashed != null) return;
        if (Thumbnails.TryGetCachedIcon(row.Path, row.IsDirectory, 20, out var cached) && cached != null) { row.SmallIcon = cached; return; }
        _ = LoadAsync();

        async Task LoadAsync()
        {
            try
            {
                var bitmap = await Thumbnails.GetIconAsync(row.Path, row.IsDirectory, 20);
                if (bitmap != null) Dispatcher.UIThread.Post(() => row.SmallIcon = bitmap);
            }
            catch (Exception) { /* the glyph stays */ }
        }
    }
}
