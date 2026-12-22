using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Pages;

/// <summary>
/// The Home page: a search box for the whole computer, quick access and cloud folders, Orbits, a column per attribute with
/// its values, recent files and drives. Attributes and values follow the sidebar's order. Rebuilt whenever values, Orbits
/// or pins change while it's showing.
/// </summary>
public partial class HomePage : UserControl
{
    private readonly IPageHost? _host;
    private IPageHost Host => _host ?? throw new InvalidOperationException("The page has no host.");
    private AppServices App => Host.App;
    // Set on pointer press, read by the click that follows: a Ctrl/Cmd+click opens in a new tab.
    private bool _newTab;
    private int _drivesVersion;

    public HomePage(IPageHost host)
    {
        _host = host;
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>For the XAML previewer only: shows the empty layout.</summary>
    public HomePage() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_host == null) return;
        App.TagsChanged += OnTagsChanged;
        App.OrbitsChanged += OnOrbitsChanged;
        App.PinnedChanged += OnPinnedChanged;
        Reload();
    }

    // The services outlive the page: a closed tab must not keep it alive through these events.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_host != null)
        {
            App.TagsChanged -= OnTagsChanged;
            App.OrbitsChanged -= OnOrbitsChanged;
            App.PinnedChanged -= OnPinnedChanged;
        }
        base.OnDetachedFromVisualTree(e);
    }

    // Values changing also changes what an Orbit describes ("Team: Red + …").
    private void OnTagsChanged() { LoadAttributes(); LoadOrbits(); }
    private void OnOrbitsChanged() => LoadOrbits();
    private void OnPinnedChanged() => LoadQuickAccess();

    /// <summary>Reads everything again (done each time the page is shown).</summary>
    public void Reload()
    {
        LoadQuickAccess();
        LoadOrbits();
        LoadAttributes();
        LoadRecent();
        LoadDrives();
    }

    private void LoadQuickAccess()
    {
        var folders = Host.QuickAccess.Select(f => new HomeFolder(f.Name, f.Path, false))
            .Concat(Host.CloudFolders.Select(f => new HomeFolder(f.Name, f.Path, true)))
            .ToList();
        QuickAccess.ItemsSource = folders;
        QuickHeader.IsVisible = QuickAccess.IsVisible = folders.Count > 0;
    }

    private void LoadOrbits()
    {
        var store = App.Store;
        var orbits = store.GetOrbits()
            .Select(o => NavLocation.ParseTags(o.View) is { } nav
                ? new HomeOrbit(o.Name, o.Describe(id => store.GetTag(id)?.FullName, id => store.GetAttribute(id)?.Name),
                    HomeFormat.Brush(o.Color ?? "#8B5CF6"), nav with { OrbitId = o.Id })
                : null)
            .OfType<HomeOrbit>()
            .ToList();
        Orbits.ItemsSource = orbits;
        OrbitsHeader.IsVisible = Orbits.IsVisible = orbits.Count > 0;
    }

    private void LoadAttributes()
    {
        var store = App.Store;
        var columns = App.Order.Sort(store.GetAttributes()).Select(a =>
        {
            var icon = TagIcons.Find(a.Icon);
            var values = App.Order.Sort(store.GetValues(a.Id)).Select(v => new HomeValue(v.Id, v.Name, v.FullName, icon,
                HomeFormat.Brush(v.Color), HomeFormat.Count(v.Count), new TagNav([v.Id], [], TagMatch.All, []))).ToList();
            // The sum counts an item with two values of the attribute twice, which is fine for a sense of size.
            var total = store.GetValues(a.Id).Sum(v => v.Count);
            return new HomeAttribute(a.Id, a.Name, icon, HomeFormat.Count(total), new TagNav([], [a.Id], TagMatch.All, []), values);
        }).ToList();
        Attributes.ItemsSource = columns;
        Attributes.IsVisible = columns.Count > 0;
        AttributesEmpty.IsVisible = columns.Count == 0;
    }

    private void LoadRecent()
    {
        var now = DateTime.Now;
        var recent = new List<HomeRecent>();
        foreach (var path in Host.RecentFiles)
        {
            if (recent.Count == 12) break;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                recent.Add(new HomeRecent(path, info.Name, info.DirectoryName ?? "", HomeFormat.Ago(info.LastWriteTime, now)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* unreadable: leave it out */ }
        }
        Recent.ItemsSource = recent;
        Recent.IsVisible = recent.Count > 0;
        RecentEmpty.IsVisible = recent.Count == 0;
    }

    /// <summary>Drives show at once; their free space follows, read off the UI thread (a network drive can be slow to answer).</summary>
    private void LoadDrives()
    {
        var drives = Host.Drives.Select(d => new HomeDrive(d.Name, d.Path)).ToList();
        Drives.ItemsSource = drives;
        DrivesHeader.IsVisible = Drives.IsVisible = drives.Count > 0;
        _ = LoadSpaceAsync(drives, ++_drivesVersion);
    }

    private async Task LoadSpaceAsync(List<HomeDrive> drives, int version)
    {
        var withSpace = await Task.Run(() => drives.Select(WithSpace).ToList());
        if (version == _drivesVersion) Drives.ItemsSource = withSpace;
    }

    private static HomeDrive WithSpace(HomeDrive d)
    {
        try
        {
            var info = new DriveInfo(d.Path);
            if (!info.IsReady || info.TotalSize <= 0) return d;
            var free = info.AvailableFreeSpace;
            return d with
            {
                UsedFraction = 1 - (double)free / info.TotalSize,
                Space = $"{ItemRow.FormatSize(free)} free of {ItemRow.FormatSize(info.TotalSize)}",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return d; }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        _newTab = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        // Buttons don't click on the middle button: open in a new tab here instead.
        if (point.Properties.IsMiddleButtonPressed && (e.Source as Control)?.FindLinkContext() is { } link)
        {
            Host.Navigate(link.Target, newTab: true);
            e.Handled = true;
        }
    }

    private void OnLinkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: IHomeLink link }) return;
        var newTab = _newTab;
        _newTab = false;
        Host.Navigate(link.Target, newTab);
    }

    private void OnRecentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: HomeRecent r }) Host.OpenFile(r.Path);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text)) return;
        Host.Search(SearchBox.Text.Trim());
        e.Handled = true;
    }
}

internal static class LinkLookup
{
    /// <summary>The Home link a control belongs to: its own data, or the nearest parent's.</summary>
    public static IHomeLink? FindLinkContext(this Control c)
    {
        for (StyledElement? e = c; e != null; e = e.Parent)
            if (e.DataContext is IHomeLink link && e is Button) return link;
        return null;
    }
}
