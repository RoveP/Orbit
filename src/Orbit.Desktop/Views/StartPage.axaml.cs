using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>An attribute's column on the Home page: its values under its name.</summary>
public sealed record StartAttribute(TagAttribute Attribute, IReadOnlyList<StartTag> Values)
{
    public int Count => Values.Sum(v => v.Tag.Count);
    public bool IsEmpty => Values.Count == 0;
}

/// <summary>A value's row in its attribute's column: "Red  12".</summary>
public sealed record StartTag(Tag Tag)
{
    public IBrush Brush => TagLook.Brush(Tag.Color);
}

public sealed record StartRecent(string Path, string Name, string Folder, string When, Bitmap? Icon);

public sealed record StartDrive(PlaceViewModel Place, long Total, long Free)
{
    public bool HasSpace => Total > 0;
    public double Used => Total > 0 ? 1 - (double)Free / Total : 0;
    public string Space => $"{ItemViewModel.FormatSize(Free)} free of {ItemViewModel.FormatSize(Total)}";
}

/// <summary>
/// The Home page: quick access (pinned, usual and cloud folders), a column per attribute, recent files and drives. A click opens in this tab;
/// Cmd/Ctrl+click or a middle-click in a new tab behind it. The search box above it searches the whole computer.
/// </summary>
public partial class StartPage : UserControl
{
    /// <summary>Go somewhere, in this tab or a background tab.</summary>
    public event Action<Location, bool>? NavigateRequested;
    /// <summary>Show a file in its folder.</summary>
    public event Action<string>? RevealRequested;

    private int _loadId;
    private KeyModifiers _modifiers;

    public StartPage()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) => _modifiers = e.KeyModifiers, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => _modifiers = KeyModifiers.None, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            var background = _modifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            _modifiers = KeyModifiers.None;
            Go((e.Source as Control)?.DataContext, background);
        });
        Recent.ContextRequested += OnRecentContextRequested;
        AttachedToVisualTree += (_, _) => { TagCatalog.Changed += LoadTags; QuickAccess.Changed += Reload; };
        DetachedFromVisualTree += (_, _) => { TagCatalog.Changed -= LoadTags; QuickAccess.Changed -= Reload; };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) Reload(); };
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed) return;
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) is { } b) { Go(b.DataContext, background: true); e.Handled = true; }
    }

    private void Go(object? card, bool background)
    {
        switch (card)
        {
            case PlaceViewModel p: NavigateRequested?.Invoke(WindowViewModel.LocationOf(p), background); break;
            case StartTag t: NavigateRequested?.Invoke(new Location([t.Tag.Id], TagMatch.All), background); break;
            case StartAttribute a: NavigateRequested?.Invoke(new Location([], TagMatch.All, null, [a.Attribute.Id]), background); break;
            case StartDrive d: NavigateRequested?.Invoke(Location.ForFolder(d.Place.Path), background); break;
            case StartRecent r: App.Shell.Open(r.Path); RecentFiles.Note(r.Path); break;
        }
    }

    public async void Reload()
    {
        if (!IsVisible) return;
        var id = ++_loadId;
        LoadTags();
        try
        {
            QuickCards.ItemsSource = await Task.Run(QuickAccessPlaces);
            // Asking a network drive for its free space can take a while.
            var drives = await Task.Run(() => App.Shell.GetVolumes().Select(Drive).ToList());
            if (id != _loadId) return;
            Drives.ItemsSource = drives;
            var recent = await RecentFiles.GetAsync(20);
            var rows = new List<StartRecent>();
            foreach (var r in recent)
                rows.Add(new StartRecent(r.Path, Path.GetFileName(r.Path), Path.GetDirectoryName(r.Path) ?? "", Ago(r.When),
                    FileIdentity.GetEntry(r.Path) is { } e ? await Thumbnails.IconAsync(e, 32) : null));
            if (id != _loadId) return;
            Recent.ItemsSource = rows;
            RecentEmpty.IsVisible = rows.Count == 0;
        }
        catch { /* a section stays as it was */ }
    }

    private static List<PlaceViewModel> QuickAccessPlaces()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return QuickAccess.Pinned().Concat(
            [
                new PlaceViewModel("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desktop"),
                new PlaceViewModel("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "documents"),
                new PlaceViewModel("Downloads", Path.Combine(home, "Downloads"), "downloads"),
                new PlaceViewModel("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "pictures"),
            ])
            .Concat(Cloud.Folders().Select(c => new PlaceViewModel(c.Name, c.Path, c.Kind)))
            .Append(new PlaceViewModel(Path.GetFileName(home), home, "home"))
            .Where(p => Directory.Exists(p.Path)).DistinctBy(p => p.Path, FileIdentity.PathComparer).ToList();
    }

    private static StartDrive Drive(Place v)
    {
        var place = new PlaceViewModel(v.Name, v.Path, v.Kind);
        try { var d = new DriveInfo(v.Path); return new StartDrive(place, d.TotalSize, d.AvailableFreeSpace); }
        catch { return new StartDrive(place, 0, 0); } // not ready, or gone
    }

    private void LoadTags()
    {
        if (!IsVisible) return;
        var columns = TagCatalog.Attributes.Select(a => new StartAttribute(a, TagCatalog.ValuesOf(a.Id).Select(t => new StartTag(t)).ToList())).ToList();
        TagCards.ItemsSource = columns;
        TagsHeader.IsVisible = TagCards.IsVisible = columns.Count > 0;
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "Just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (t.Date == DateTime.Today) return "Today " + t.ToString("t");
        if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + t.ToString("t");
        return d.TotalDays < 7 ? t.ToString("dddd") : t.ToString("d");
    }

    private void OnRecentContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(true)?.DataContext is not StartRecent r) return;
        e.Handled = true;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        void Add(string header, Action run) { var i = new MenuItem { Header = header }; i.Click += (_, _) => run(); menu.Items.Add(i); }
        Add("Open", () => Go(r, false));
        Add("Open file location", () => RevealRequested?.Invoke(r.Path));
        Add("Copy path", () => _ = TopLevel.GetTopLevel(this)?.Clipboard is { } c ? Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, r.Path) : null);
        menu.Open(Recent);
    }
}
