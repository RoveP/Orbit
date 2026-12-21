using System.Collections.ObjectModel;
using System.Windows.Media;
using Orbit.Core;
using Orbit.Services;

namespace Orbit.ViewModels;

public sealed class TagViewModel(Tag tag) : ObservableObject
{
    public Tag Tag { get; private set; } = tag;
    public long Id => Tag.Id;
    public string Name => Tag.Name;
    public string Color => Tag.Color;
    public string Icon => Tag.Icon;
    public Brush Brush => TagBrushes.For(Tag.Color);
    public int Count => Tag.Count;

    public void Update(Tag t)
    {
        if (t == Tag) return;
        Tag = t;
        OnPropertyChanged(null);
    }
}

public sealed record NavEntry(string Name, string Glyph, Location Target, bool IsPinned = false) : System.ComponentModel.INotifyPropertyChanged
{
    private System.Windows.Media.ImageSource? _image;
    private bool _requested, _loaded;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string? Path => (Target as FolderLocation)?.Path;

    /// <summary>What to ask Windows for the colored icon: a folder path, or a shell location like "::{CLSID}".</summary>
    public string? IconSource { get; init; }

    /// <summary>Windows' own (colored) icon for this place, loaded in the background.</summary>
    public System.Windows.Media.ImageSource? Image
    {
        get
        {
            if (!_requested)
            {
                _requested = true;
                if ((IconSource ?? Path) is { Length: > 0 } src)
                {
                    _image = Services.Thumbnails.CachedShellIcon(src, () =>
                    {
                        _image = Services.Thumbnails.CachedShellIcon(src, () => { });
                        _loaded = true;
                        foreach (var n in new[] { nameof(Image), nameof(HasImage), nameof(ShowGlyph) })
                            PropertyChanged?.Invoke(this, new(n));
                    });
                    _loaded = Services.Thumbnails.IsShellIconLoaded(src);
                }
                else _loaded = true;
            }
            return _image;
        }
    }

    public bool HasImage => Image != null;

    /// <summary>The plain glyph, only when Windows has no icon for this place (not while it's loading).</summary>
    public bool ShowGlyph => Image == null && _loaded;
}

/// <summary>Left sidebar of a window: quick access, drives, and the tag list.</summary>
public sealed class SidebarViewModel : ObservableObject, IDisposable
{
    private bool _matchAll = true;

    public ObservableCollection<NavEntry> QuickAccess { get; } = [];
    public ObservableCollection<NavEntry> Drives { get; } = [];
    public ObservableCollection<NavEntry> CloudFolders { get; } = [];
    public bool HasCloudFolders => CloudFolders.Count > 0;
    public ObservableCollection<TagViewModel> Tags { get; } = [];

    /// <summary>True: items with ALL selected tags. False: items with ANY of them.</summary>
    public bool MatchAll
    {
        get => _matchAll;
        set { if (Set(ref _matchAll, value)) OnPropertyChanged(nameof(MatchLabel)); }
    }

    public string MatchLabel => _matchAll ? "All" : "Any";

    public bool QuickAccessExpanded
    {
        get => App.Settings.QuickAccessExpanded;
        set { App.Settings.QuickAccessExpanded = value; App.Settings.Save(); }
    }
    public bool CloudExpanded
    {
        get => App.Settings.CloudExpanded;
        set { App.Settings.CloudExpanded = value; App.Settings.Save(); }
    }
    public bool DrivesExpanded
    {
        get => App.Settings.DrivesExpanded;
        set { App.Settings.DrivesExpanded = value; App.Settings.Save(); }
    }
    public bool TagsExpanded
    {
        get => App.Settings.TagsExpanded;
        set { App.Settings.TagsExpanded = value; App.Settings.Save(); }
    }

    public SidebarViewModel()
    {
        LoadQuickAccess();
        LoadDrives();
        foreach (var r in Cloud.Roots) CloudFolders.Add(new NavEntry(r.Name, "\uE753", new FolderLocation(r.Path)));
        LoadTags();
        AppEvents.TagsChanged += LoadTags;
        AppEvents.PinnedChanged += LoadQuickAccess;
    }

    public void LoadQuickAccess()
    {
        QuickAccess.Clear();
        QuickAccess.Add(new NavEntry("Home", "\uE80F", new StartLocation()) { IconSource = "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}" });
        QuickAccess.Add(new NavEntry("This PC", "\uE7F8", new HomeLocation()) { IconSource = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" });
        QuickAccess.Add(new NavEntry(Environment.UserName, "\uE77B", new FolderLocation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))));
        foreach (var p in App.Settings.Pinned)
            QuickAccess.Add(new NavEntry(System.IO.Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, GlyphFor(p), new FolderLocation(p), true));
        QuickAccess.Add(new NavEntry("Recycle Bin", "\uE74D", new RecycleBinLocation()) { IconSource = "::{645FF040-5081-101B-9F08-00AA002F954E}" });
    }

    public static string GlyphFor(string path)
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        if (path.Equals(F(Environment.SpecialFolder.Desktop), StringComparison.OrdinalIgnoreCase)) return "\uE8FC";
        if (path.Equals(F(Environment.SpecialFolder.MyDocuments), StringComparison.OrdinalIgnoreCase)) return "\uE8A5";
        if (path.Equals(F(Environment.SpecialFolder.MyPictures), StringComparison.OrdinalIgnoreCase)) return "\uEB9F";
        if (path.Equals(F(Environment.SpecialFolder.MyMusic), StringComparison.OrdinalIgnoreCase)) return "\uEC4F";
        if (path.Equals(F(Environment.SpecialFolder.MyVideos), StringComparison.OrdinalIgnoreCase)) return "\uE714";
        if (path.EndsWith("\\Downloads", StringComparison.OrdinalIgnoreCase)) return "\uE896";
        return "\uE8B7";
    }

    public void LoadDrives()
    {
        Drives.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                var label = d.IsReady && d.VolumeLabel.Length > 0 ? d.VolumeLabel : d.DriveType == DriveType.Network ? "Network" : "Local Disk";
                var glyph = d.DriveType switch { DriveType.Removable => "\uE88E", DriveType.Network => "\uE8CE", DriveType.CDRom => "\uE958", _ => "\uEDA2" };
                Drives.Add(new NavEntry($"{label} ({d.Name.TrimEnd('\\')})", glyph, new FolderLocation(d.RootDirectory.FullName)));
            }
            catch { }
        }
    }

    public void LoadTags()
    {
        var fresh = Services.TagSort.Sorted(App.Tags.GetTags(), t => t.Id, t => t.Name).ToList();
        var byId = Tags.ToDictionary(t => t.Id);
        // Update in place so the sidebar selection survives.
        for (var i = Tags.Count - 1; i >= 0; i--)
            if (fresh.All(f => f.Id != Tags[i].Id)) Tags.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            if (byId.TryGetValue(fresh[i].Id, out var vm))
            {
                vm.Update(fresh[i]);
                var cur = Tags.IndexOf(vm);
                if (cur != i) Tags.Move(cur, i);
            }
            else Tags.Insert(i, new TagViewModel(fresh[i]));
        }
    }

    public void MoveTag(long sourceId, long targetId)
    {
        var ids = Tags.Select(t => t.Id).ToList();
        var from = ids.IndexOf(sourceId);
        var to = ids.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        ids.RemoveAt(from);
        ids.Insert(to, sourceId);
        App.Settings.TagOrder = ids;
        App.Settings.Save();
        // Every window: sidebars, item rows and the Home page all show tags in this order.
        Services.AppEvents.RaiseTagsChanged();
    }

    public void Dispose()
    {
        AppEvents.TagsChanged -= LoadTags;
        AppEvents.PinnedChanged -= LoadQuickAccess;
    }
}
