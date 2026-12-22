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
    public string FullName => Tag.FullName;
    /// <summary>A value of an attribute: shown indented under it.</summary>
    public bool IsValue => Tag.AttributeId != null;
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

/// <summary>An attribute's row in the sidebar: folds its values open and shut; selecting it shows items with any of them.</summary>
public sealed class AttributeViewModel(TagAttribute attribute) : ObservableObject
{
    private bool _expanded = !App.Settings.CollapsedAttributes.Contains(attribute.Id);
    public TagAttribute Attribute { get; private set; } = attribute;
    public long Id => Attribute.Id;
    public string Name => Attribute.Name;
    public string Icon => Attribute.Icon;
    /// <summary>Its values' ids, filled in by the sidebar.</summary>
    public long[] ValueIds { get; set; } = [];
    public int ValueCount => ValueIds.Length;

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (!Set(ref _expanded, value)) return;
            var list = App.Settings.CollapsedAttributes.Where(id => id != Id).ToList();
            if (!value) list.Add(Id);
            App.Settings.CollapsedAttributes = list;
            App.Settings.Save();
            OnPropertyChanged(nameof(Chevron));
        }
    }

    public string Chevron => _expanded ? "\uE70D" : "\uE76C";

    public void Update(TagAttribute a, long[] values)
    {
        var changed = a != Attribute || !values.SequenceEqual(ValueIds);
        Attribute = a;
        ValueIds = values;
        if (changed) OnPropertyChanged(null);
    }
}

public sealed record NavEntry(string Name, string Glyph, Location Target, bool IsPinned = false) : System.ComponentModel.INotifyPropertyChanged
{
    private System.Windows.Media.ImageSource? _image;
    private bool _requested, _loaded;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string? Path => (Target as FolderLocation)?.Path;

    /// <summary>How the pin is stored in <see cref="AppSettings.Pinned"/>: the folder's path.</summary>
    public static string PinKey(Location l) => l is FolderLocation f ? f.Path : l.Serialize();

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

/// <summary>A row of the Orbits section.</summary>
public sealed record OrbitEntry(string Id, string Name, string Icon, System.Windows.Media.Brush Brush, TagLocation Target)
{
    public string Color { get; init; } = Services.Orbits.DefaultColor;
}

/// <summary>Left sidebar of a window: quick access, drives, Orbits, and the attribute list.</summary>
public sealed class SidebarViewModel : ObservableObject, IDisposable
{
    private bool _matchAll = true;

    public ObservableCollection<NavEntry> QuickAccess { get; } = [];
    /// <summary>The Orbits section: saved attribute views.</summary>
    public ObservableCollection<OrbitEntry> Orbits { get; } = [];
    public bool HasOrbits => Orbits.Count > 0;
    public ObservableCollection<NavEntry> Drives { get; } = [];
    public ObservableCollection<NavEntry> CloudFolders { get; } = [];
    public bool HasCloudFolders => CloudFolders.Count > 0;
    /// <summary>The tag rows: each attribute (<see cref="AttributeViewModel"/>) with its values below it while open, then the plain tags.</summary>
    public ObservableCollection<object> Tags { get; } = [];
    public IEnumerable<TagViewModel> TagRows => Tags.OfType<TagViewModel>();
    public IEnumerable<AttributeViewModel> AttributeRows => Tags.OfType<AttributeViewModel>();
    /// <summary>True when there are no tags or attributes at all.</summary>
    public bool IsEmpty => Tags.Count == 0;
    /// <summary>Every tag, whether its attribute is open or not.</summary>
    public int TagCount { get; private set; }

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
    public bool PlacesExpanded
    {
        get => App.Settings.PlacesExpanded;
        set { App.Settings.PlacesExpanded = value; App.Settings.Save(); }
    }
    public bool OrbitsExpanded
    {
        get => App.Settings.OrbitsExpanded;
        set { App.Settings.OrbitsExpanded = value; App.Settings.Save(); }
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
        Services.Orbits.MigratePins();
        LoadOrbits();
        AppEvents.OrbitsChanged += LoadOrbits;
        AppEvents.TagsChanged += LoadOrbits;
        LoadQuickAccess();
        LoadDrives();
        foreach (var r in Cloud.Roots) CloudFolders.Add(new NavEntry(r.Name, "\uE753", new FolderLocation(r.Path)));
        LoadTags();
        AppEvents.TagsChanged += LoadTags;
        AppEvents.PinnedChanged += LoadQuickAccess;
    }

    public void LoadOrbits()
    {
        var rows = Services.Orbits.All.Select(o =>
        {
            var (icon, brush) = Services.Orbits.IconOf(o);
            return new OrbitEntry(o.Id, o.Name, icon, brush, Services.Orbits.ViewOf(o)) { Color = o.Color ?? Services.Orbits.DefaultColor };
        }).ToList();
        if (rows.SequenceEqual(Orbits)) return;
        Orbits.Clear();
        foreach (var r in rows) Orbits.Add(r);
        OnPropertyChanged(nameof(HasOrbits));
    }

    public void LoadQuickAccess()
    {
        QuickAccess.Clear();
        QuickAccess.Add(new NavEntry("Home", "\uE80F", new StartLocation()) { IconSource = "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}" });
        QuickAccess.Add(new NavEntry("This PC", "\uE7F8", new HomeLocation()) { IconSource = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" });
        QuickAccess.Add(new NavEntry(Environment.UserName, "\uE77B", new FolderLocation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))));
        foreach (var p in App.Settings.Pinned)
        {
            if (p.StartsWith("tags:")) continue; // pinned attribute views became Orbits
            QuickAccess.Add(new NavEntry(System.IO.Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, GlyphFor(p), new FolderLocation(p), true));
        }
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

    /// <summary>The sidebar's attribute filter: while set, folded attributes show their values too, so matches are visible.</summary>
    public string TagFilter { get; set; } = "";

    public void LoadTags()
    {
        var tags = App.Tags.GetTags();
        TagCount = tags.Count;
        var attrs = Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).ToList();
        var oldTags = Tags.OfType<TagViewModel>().ToDictionary(t => t.Id);
        var oldAttrs = Tags.OfType<AttributeViewModel>().ToDictionary(a => a.Id);
        var rows = new List<object>();
        foreach (var a in attrs)
        {
            var values = Services.TagSort.Sorted(tags.Where(t => t.AttributeId == a.Id), t => t.Id, t => t.Name).ToList();
            var avm = oldAttrs.GetValueOrDefault(a.Id) ?? new AttributeViewModel(a);
            avm.Update(a, values.Select(v => v.Id).ToArray());
            rows.Add(avm);
            if (avm.IsExpanded || TagFilter.Length > 0) rows.AddRange(values.Select(v => Row(v)));
        }

        TagViewModel Row(Tag t)
        {
            if (oldTags.TryGetValue(t.Id, out var vm)) { vm.Update(t); return vm; }
            return new TagViewModel(t);
        }

        // Update in place so the sidebar selection survives.
        for (var i = Tags.Count - 1; i >= 0; i--)
            if (!rows.Contains(Tags[i])) Tags.RemoveAt(i);
        for (var i = 0; i < rows.Count; i++)
        {
            var cur = Tags.IndexOf(rows[i]);
            if (cur < 0) Tags.Insert(i, rows[i]);
            else if (cur != i) Tags.Move(cur, i);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AnyAttributeExpanded));
    }

    /// <summary>Whether any attribute shows its values (the section's button then folds them all).</summary>
    public bool AnyAttributeExpanded => AttributeRows.Any(a => a.IsExpanded);

    /// <summary>Opens or folds every attribute's values at once.</summary>
    public void SetAllAttributesExpanded(bool open)
    {
        foreach (var a in AttributeRows.ToList()) a.IsExpanded = open;
        LoadTags();
    }

    /// <summary>Opens or folds an attribute's values in the sidebar.</summary>
    public void ToggleAttribute(AttributeViewModel a)
    {
        a.IsExpanded = !a.IsExpanded;
        LoadTags();
    }

    /// <summary>Reorders values (only within their attribute).</summary>
    public void MoveTag(long sourceId, long targetId)
    {
        var ids = Services.TagSort.Sorted(App.Tags.GetTags(), t => t.Id, t => t.Name).Select(t => t.Id).ToList();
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

    public void MoveAttribute(long sourceId, long targetId)
    {
        var ids = Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).Select(a => a.Id).ToList();
        var from = ids.IndexOf(sourceId);
        var to = ids.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        ids.RemoveAt(from);
        ids.Insert(to, sourceId);
        App.Settings.AttributeOrder = ids;
        App.Settings.Save();
        Services.AppEvents.RaiseTagsChanged();
    }
    public void Dispose()
    {
        AppEvents.TagsChanged -= LoadTags;
        AppEvents.PinnedChanged -= LoadQuickAccess;
        AppEvents.OrbitsChanged -= LoadOrbits;
        AppEvents.TagsChanged -= LoadOrbits;
    }
}
