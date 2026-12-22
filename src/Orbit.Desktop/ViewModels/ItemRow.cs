using System.Globalization;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>A value on an item: its name in the value's color, with its attribute's icon. The tooltip is "Team: Red".</summary>
/// <summary>A value on an item, as a chip: tinted with the value's color, outlined a little stronger.</summary>
public sealed record TagChip(long Id, string Name, string FullName, TagIcon? Icon, IBrush Brush, IBrush Background, IBrush? Outline = null, long? AttributeId = null);

/// <summary>A file or folder in the list.</summary>
public sealed class ItemRow(FileEntry entry, IReadOnlyList<TagChip> chips, bool isFolderIcon) : ObservableObject
{
    public FileEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string Path => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    /// <summary>The folder it's in, for views that gather items from everywhere.</summary>
    public string Location => ShownLocation ?? System.IO.Path.GetDirectoryName(Path) ?? "";
    /// <summary>Where it shows it is, when that isn't the folder of <see cref="Path"/> (in the trash: where it came from).</summary>
    public string? ShownLocation { get; init; }
    /// <summary>The item in the Recycle Bin or Trash this row is (in that view only).</summary>
    public Services.Files.TrashItem? Trashed { get; init; }
    /// <summary>The archive this row is inside (in an archive view only).</summary>
    public string? InArchive { get; init; }

    private IReadOnlyList<TagChip> _chips = chips;
    /// <summary>Its values, in the sidebar's order. Replaced when they change.</summary>
    public IReadOnlyList<TagChip> Chips
    {
        get => _chips;
        set { if (Set(ref _chips, value)) OnPropertyChanged(nameof(HasChips)); }
    }
    public bool HasChips => Chips.Count > 0;

    private Avalonia.Media.Imaging.Bitmap? _thumbnail;
    /// <summary>Its picture in the icons view (the system's thumbnail or icon), loaded when it scrolls into view.</summary>
    public Avalonia.Media.Imaging.Bitmap? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (!Set(ref _thumbnail, value)) return;
            OnPropertyChanged(nameof(HasThumbnail));
            OnPropertyChanged(nameof(ShowFolderGlyph));
            OnPropertyChanged(nameof(ShowFileGlyph));
        }
    }
    public bool HasThumbnail => Thumbnail != null;

    private Avalonia.Media.Imaging.Bitmap? _smallIcon;
    /// <summary>The system's icon for it in the details view (loaded as it scrolls into view); a glyph until then.</summary>
    public Avalonia.Media.Imaging.Bitmap? SmallIcon
    {
        get => _smallIcon;
        set { if (Set(ref _smallIcon, value)) { OnPropertyChanged(nameof(HasSmallIcon)); OnPropertyChanged(nameof(ShowSmallFolderGlyph)); OnPropertyChanged(nameof(ShowSmallFileGlyph)); } }
    }
    public bool HasSmallIcon => SmallIcon != null;
    public bool ShowSmallFolderGlyph => IsDirectory && SmallIcon == null;
    public bool ShowSmallFileGlyph => !IsDirectory && SmallIcon == null;
    public bool ShowFolderGlyph => IsDirectory && Thumbnail == null;
    public bool ShowFileGlyph => !IsDirectory && Thumbnail == null;
    /// <summary>The size <see cref="Thumbnail"/> was loaded at (bigger icons load it again).</summary>
    public int ThumbnailSize { get; set; }
    public TagIcon? Icon => TagIcons.Find(isFolderIcon ? "folder" : "file");
    public string Kind => _kind ??= KindOf();
    private string? _kind;
    private string KindOf() => IsDirectory ? "Folder" : System.IO.Path.GetExtension(Name) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() + " file" : "File";
    public string Modified => Entry.Modified == default ? "" : Entry.Modified.ToString("g", CultureInfo.CurrentCulture);
    public string Size => IsDirectory || Entry.Size < 0 ? "" : FormatSize(Entry.Size);

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v.ToString(v < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + " " + units[i];
    }
}
