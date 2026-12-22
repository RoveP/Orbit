using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media.Imaging;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>A value in the sidebar (Red), shown under its attribute (Squad).</summary>
public sealed partial class TagViewModel(Tag tag) : ObservableObject
{
    public long Id { get; } = tag.Id;
    [ObservableProperty] private Tag _tag = tag;
    [ObservableProperty] private bool _isSelected;
    /// <summary>The row being dragged (shown faded) or the one a dragged row would land on.</summary>
    [ObservableProperty] private bool _isDragged;

    public string Name => Tag.Name;
    public string FullName => Tag.FullName;
    public long? AttributeId => Tag.AttributeId;
    public string Icon => Tag.Icon;
    public IBrush Brush => TagLook.Brush(Tag.Color);
    public string Color => Tag.Color;
    public int Count => Tag.Count;

    partial void OnTagChanged(Tag value) => OnPropertyChanged(string.Empty);

    public void Update(Tag t) { if (t != Tag) Tag = t; }
}

/// <summary>An attribute's row in the sidebar (Squad): the caret folds its values; clicking it shows items with any of them.</summary>
public sealed partial class AttributeViewModel(TagAttribute attribute) : ObservableObject
{
    public long Id { get; } = attribute.Id;
    [ObservableProperty] private TagAttribute _attribute = attribute;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDragged;
    /// <summary>Its values' ids, in sidebar order.</summary>
    public long[] ValueIds { get; private set; } = [];

    public string Name => Attribute.Name;
    public string Icon => Attribute.Icon;
    public int ValueCount => ValueIds.Length;
    public bool HasValues => ValueIds.Length > 0;
    public bool IsExpanded => !App.Settings.CollapsedAttributes.Contains(Id);

    partial void OnAttributeChanged(TagAttribute value) => OnPropertyChanged(string.Empty);

    public void Update(TagAttribute a, long[] values)
    {
        var changed = !values.SequenceEqual(ValueIds);
        ValueIds = values;
        if (a != Attribute) Attribute = a;
        else if (changed) { OnPropertyChanged(nameof(ValueCount)); OnPropertyChanged(nameof(HasValues)); }
        OnPropertyChanged(nameof(IsExpanded));
    }
}

/// <summary>
/// A value on an item. <see cref="Name"/> is what the chip shows (just the value: "Red"); <see cref="FullName"/> its tooltip
/// ("Squad: Red"), as in the WPF app.
/// </summary>
public sealed record TagChip(long Id, string Name, string Icon, IBrush Brush, string FullName, long? AttributeId)
{
    /// <summary>For the chip's tinted background and outline: very dark (or very light) colors use gray so the pill still shows.</summary>
    public IBrush Tint => TagLook.Tint(Brush);
}

public static class TagLook
{
    // Lists are read in the background, so brushes are made there too: immutable ones can be used from any thread.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IBrush> Brushes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly IBrush NeutralTint = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.FromRgb(0xA0, 0xA0, 0xA8));

    public static IBrush Brush(string hex) => Brushes.GetOrAdd(hex, h =>
        new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.TryParse(h, out var c) ? c : Colors.Gray));

    public static IBrush Tint(IBrush b)
    {
        if (b is not ISolidColorBrush { Color: var c }) return b;
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return lum < 0.18 || lum > 0.92 ? NeutralTint : b;
    }

    public static TagChip Chip(Tag t) => new(t.Id, t.Name, t.Icon, Brush(t.Color), t.FullName, t.AttributeId);
}

/// <summary>A sidebar place: a well-known folder or a volume, with its system icon where it has one.</summary>
public sealed partial class PlaceViewModel(string name, string path, string kind) : ObservableObject
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public string Kind { get; } = kind;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasIcon), nameof(ShowGlyph))] private Bitmap? _icon;
    /// <summary>A pinned folder without an icon of its own.</summary>
    public bool IsPlainFolder { get; } = path.Length > 0 && kind is not ("disk" or "drive") && FileIdentity.GetEntry(path) is { } e && Thumbnails.IsPlainFolder(e);
    public bool HasIcon => Icon != null;
    public bool ShowGlyph => Icon == null && !IsPlainFolder;

    /// <summary>Loads the icon in the background; until then (and where there is none) an outline icon shows.</summary>
    public async void LoadIcon()
    {
        if (Path.Length == 0 || IsPlainFolder || Icon != null || !Thumbnails.HasSystemIcons || FileIdentity.GetEntry(Path) is not { } e) return;
        Icon = await Thumbnails.IconAsync(e, 64);
    }

    public string IconKey => Converters.PlaceIconKey(Kind);
}

/// <summary>A row in the file list (and a tile in the icon view).</summary>
public sealed partial class ItemViewModel(FileEntry entry, IReadOnlyList<TagChip> tags, bool showFolder) : ObservableObject
{
    public FileEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string FullPath => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsFile => !Entry.IsDirectory;
    public DateTime Modified => Trashed?.Deleted ?? Entry.Modified;
    public string ModifiedText => Modified == DateTime.MinValue ? "" : Modified.ToString("g");
    public long Size => Entry.IsDirectory ? FolderSize ?? -1 : Entry.Size;
    public string SizeText => Size < 0 ? "" : FormatSize(Size);
    /// <summary>A folder's size, once "Calculate folder sizes" has added it up.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Size), nameof(SizeText))] private long? _folderSize;
    /// <summary>Inside an archive: <see cref="FullPath"/> is the archive's path plus the path in it, not a real file.</summary>
    public bool IsInArchive { get; init; }
    public string Kind => Entry.IsDirectory ? "File folder" : Path.GetExtension(Entry.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } e ? e + " File" : "File";
    /// <summary>The folder the item is in. Shown as a column in tag views, which mix folders.</summary>
    public string Location => Trashed != null ? (Trashed.OriginalPath is { } o ? Path.GetDirectoryName(o) ?? "" : "Unknown") : Path.GetDirectoryName(Entry.FullPath) ?? "";
    public string Folder => showFolder ? Location : "";
    /// <summary>Value chips, in sidebar order.</summary>
    [ObservableProperty] private IReadOnlyList<TagChip> _tags = tags;
    public string TagsSort => string.Join(",", Tags.Select(t => t.Name));
    /// <summary>Sort key for one attribute's column.</summary>
    public string SortKeyOf(long? attributeId) => string.Join(", ", Tags.Where(c => c.AttributeId == attributeId).Select(c => c.Name));
    /// <summary>In the Trash: where the item came from (null if unknown), and when it was deleted.</summary>
    public TrashedItem? Trashed { get; init; }
    public bool IsMissingOrigin => Trashed is { OriginalPath: null };
    /// <summary>The groups this row is in when the list is grouped: one per level, outermost first.</summary>
    public IReadOnlyList<GroupKey> Groups { get; private set; } = [];

    /// <summary>
    /// The same item as a row in these groups. An item in several groups gets a row of its own in each, so clicking one selects just that one.
    /// </summary>
    public ItemViewModel InGroups(IReadOnlyList<GroupKey> groups, bool copy)
    {
        var row = copy ? new ItemViewModel(Entry, Tags, showFolder) { FolderSize = FolderSize, IsInArchive = IsInArchive, Trashed = Trashed, Icon = Icon, Thumbnail = Thumbnail } : this;
        row.Groups = groups;
        return row;
    }

    /// <summary>The rules set on this folder, for the Rules column.</summary>
    private IReadOnlyList<RuleDef> FolderRules => IsDirectory && !IsInArchive && Trashed == null ? Rules.On(FullPath) : [];
    public int RuleCount => FolderRules.Count;
    public bool HasRules => RuleCount > 0;
    public string RuleTip => string.Join("\n", FolderRules.Select(r => (r.Enabled ? "" : "(off) ") + Rules.Describe(r))) + "\n\nClick to see or change them.";

    public void RefreshRules()
    {
        OnPropertyChanged(nameof(RuleCount));
        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(RuleTip));
    }

    /// <summary>Small system icon for the details list (macOS); null shows Orbit's own outline icon.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasIcon), nameof(NoIcon))] private Bitmap? _icon;
    /// <summary>Picture or Quick Look preview for the icon view; falls back to the system icon.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasThumbnail), nameof(NoThumbnail))] private Bitmap? _thumbnail;
    /// <summary>Shown as the yellow folder; folders with an icon of their own, and files, show that.</summary>
    public bool IsPlainFolder { get; } = Thumbnails.IsPlainFolder(entry);
    public bool HasIcon => Icon != null && !IsPlainFolder;
    public bool NoIcon => Icon == null && !IsPlainFolder;
    public bool HasThumbnail => Thumbnail != null && !IsPlainFolder;
    public bool NoThumbnail => Thumbnail == null && !IsPlainFolder;

    /// <summary>Cut and hidden files show faded.</summary>
    public double ItemOpacity => FileClipboard.IsCut(FullPath) || Name.StartsWith('.') || (Entry.Attributes & FileAttributes.Hidden) != 0 ? 0.6 : 1;
    public void RefreshOpacity() => OnPropertyChanged(nameof(ItemOpacity));
    private bool _iconRequested;
    private int _thumbPx;

    public async void EnsureIcon()
    {
        if (_iconRequested || IsPlainFolder || !Thumbnails.HasSystemIcons) return;
        _iconRequested = true;
        var bmp = await Thumbnails.IconAsync(Entry, 40, exists: !IsInArchive);
        if (bmp != null) Icon = bmp;
    }

    public async void EnsureThumbnail(int tileSize)
    {
        if (IsPlainFolder) return;
        var px = Math.Min(512, tileSize * 2); // sharp on Retina screens
        if (px <= _thumbPx) return;
        _thumbPx = px;
        var bmp = IsInArchive ? await Thumbnails.IconAsync(Entry, px, exists: false) : await Thumbnails.ThumbnailAsync(Entry, px);
        if (bmp != null && px == _thumbPx) Thumbnail = bmp;
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        if (bytes < (OperatingSystem.IsMacOS() ? 1000 : 1024)) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        // Finder counts in thousands, Explorer in 1024s: match the file manager people know.
        double step = OperatingSystem.IsMacOS() ? 1000 : 1024, v = bytes;
        var u = 0;
        while (v >= step && u < units.Length - 1) { v /= step; u++; }
        return $"{v:0.#} {units[u]}";
    }
}

/// <summary>A group heading in the icon view (the details list draws its own).</summary>
public sealed record GroupHeader(GroupKey Key, int Count)
{
    public string CountText => $" ({Count:N0})";
}

/// <summary>An Orbit's row in the sidebar.</summary>
public sealed partial class OrbitViewModel(OrbitDef orbit) : ObservableObject
{
    public string Id { get; } = orbit.Id;
    public OrbitDef Def { get; private set; } = orbit;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDragged;
    public string Name => Def.Name;
    public string Color => Def.Color ?? Orbits.DefaultColor;
    public IBrush Brush => Orbits.BrushOf(Def);
    public Location Target => Orbits.ViewOf(Def);

    public void Update(OrbitDef o)
    {
        if (o == Def) return;
        Def = o;
        OnPropertyChanged(string.Empty);
    }
}
