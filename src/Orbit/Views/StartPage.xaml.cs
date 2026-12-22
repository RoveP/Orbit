using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Orbit.Core;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>A tag card on the Home page; a value shows its attribute first, dimmed ("Team  Red").</summary>
public sealed record StartTag(long Id, string Name, string Color, string Icon, int Count, string? Attribute = null)
{
    public string AttributePrefix => Attribute == null ? "" : Attribute + "  ";
}
/// <summary>An attribute column on the Home page: the attribute, then its values.</summary>
public sealed record StartAttribute(long Id, string Name, string Icon, IReadOnlyList<StartTag> Values)
{
    public int Count => Values.Sum(v => v.Count);
    public bool IsEmpty => Values.Count == 0;
}
public sealed record StartRecent(string Path, string Name, string Folder, string When, ImageSource? Icon);

/// <summary>The Home page: quick access (pinned and cloud folders), tags, recent files and drives.</summary>
public partial class StartPage : UserControl
{
    /// <summary>Where a click should go; the pane decides how (this tab, a new tab…).</summary>
    public event Action<Location, OpenTarget>? NavigateRequested;

    private int _loadId;

    public StartPage()
    {
        InitializeComponent();
        AppEvents.TagsChanged += () => { if (IsVisible) Dispatcher.BeginInvoke(LoadTags); };
        AppEvents.PinnedChanged += () => { if (IsVisible) Dispatcher.BeginInvoke(LoadPinned); };
    }

    private void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue) Reload();
    }

    private static bool _bannerHidden;

    private void MakeDefault_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow w && w.OfferDefaultExplorer()) DefaultBanner.Visibility = Visibility.Collapsed;
    }

    private void HideBanner_Click(object sender, RoutedEventArgs e)
    {
        _bannerHidden = true;
        DefaultBanner.Visibility = Visibility.Collapsed;
    }

    public void Reload()
    {
        DefaultBanner.Visibility = !_bannerHidden && !Services.DefaultExplorer.IsDefault ? Visibility.Visible : Visibility.Collapsed;
        LoadPinned();
        LoadTags();
        Drives.ItemsSource = TabViewModel.DriveItems();
        _ = LoadRecent();
    }

    private void LoadPinned()
    {
        var cards = new List<NavEntry>();
        foreach (var p in App.Settings.Pinned.Where(Directory.Exists))
            cards.Add(new NavEntry(Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p,
                SidebarViewModel.GlyphFor(p), new FolderLocation(p), true));
        foreach (var r in Cloud.Roots)
            cards.Add(new NavEntry(r.Name, "\uE753", new FolderLocation(r.Path)));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        cards.Add(new NavEntry(Environment.UserName, "\uE77B", new FolderLocation(home)));
        Pinned.ItemsSource = cards;
    }

    private void LoadTags()
    {
        var values = Services.TagSort.Sorted(App.Tags.GetTags(), t => t.Id, t => t.Name).ToList();
        var columns = Services.TagSort.SortedAttributes(App.Tags.GetAttributes())
            .Select(a => new StartAttribute(a.Id, a.Name, a.Icon,
                values.Where(v => v.AttributeId == a.Id).Select(t => new StartTag(t.Id, t.Name, t.Color, t.Icon, t.Count, t.AttributeName)).ToList()))
            .ToList();
        TagCards.ItemsSource = columns;
        var vis = columns.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TagsHeader.Visibility = vis;
        TagCards.Visibility = vis;
    }

    private async Task LoadRecent()
    {
        var id = ++_loadId;
        var recent = await Task.Run(() => RecentFiles.Get(20, folders: false));
        if (id != _loadId) return;
        Recent.ItemsSource = recent.Select(r => new StartRecent(r.Path, Path.GetFileName(r.Path), Path.GetDirectoryName(r.Path) ?? "",
            Ago(r.When), Shell.GetIcon(r.Path, false))).ToList();
        RecentEmpty.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "Just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (t.Date == DateTime.Today) return "Today " + t.ToString("t");
        if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + t.ToString("t");
        if (d.TotalDays < 7) return t.ToString("dddd");
        return t.ToString("d");
    }

    private static OpenTarget TargetFor(MouseButton? b) =>
        b == MouseButton.Middle || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? OpenTarget.BackgroundTab : OpenTarget.Here;

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NavEntry c }) NavigateRequested?.Invoke(c.Target, TargetFor(null));
    }

    private void Card_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: NavEntry c }) return;
        NavigateRequested?.Invoke(c.Target, OpenTarget.BackgroundTab);
        e.Handled = true;
    }

    private void Tag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StartTag t })
            NavigateRequested?.Invoke(new TagLocation([t.Id], TagMatch.All, []), TargetFor(null));
    }

    private void Tag_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: StartTag t }) return;
        NavigateRequested?.Invoke(new TagLocation([t.Id], TagMatch.All, []), OpenTarget.BackgroundTab);
        e.Handled = true;
    }

    private static TagLocation AttributeView(StartAttribute a) => new([], TagMatch.All, [], [a.Id]);

    private void Attribute_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StartAttribute a }) NavigateRequested?.Invoke(AttributeView(a), TargetFor(null));
    }

    private void Attribute_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: StartAttribute a }) return;
        NavigateRequested?.Invoke(AttributeView(a), OpenTarget.BackgroundTab);
        e.Handled = true;
    }

    private void Drive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DriveItem d }) NavigateRequested?.Invoke(new FolderLocation(d.FullPath), TargetFor(null));
    }

    private void Drive_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: DriveItem d }) return;
        NavigateRequested?.Invoke(new FolderLocation(d.FullPath), OpenTarget.BackgroundTab);
        e.Handled = true;
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StartRecent r }) Shell.Open(r.Path);
    }

    private void RecentLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StartRecent r } || Path.GetDirectoryName(r.Path) is not { } dir) return;
        NavigateRequested?.Invoke(new FolderLocation(dir), OpenTarget.Here);
        SelectAfterNavigate = r.Path;
    }

    private void RecentCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StartRecent r }) Shell.CopyText(r.Path);
    }

    /// <summary>Set by "Open file location": the pane selects this file once the folder has loaded.</summary>
    public string? SelectAfterNavigate { get; set; }
}
