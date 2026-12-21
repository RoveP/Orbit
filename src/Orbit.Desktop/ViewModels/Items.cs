using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Orbit.Core;

namespace Orbit.Desktop.ViewModels;

/// <summary>A tag in the sidebar.</summary>
public sealed partial class TagViewModel(Tag tag) : ObservableObject
{
    public long Id { get; } = tag.Id;
    [ObservableProperty] private string _name = tag.Name;
    [ObservableProperty] private string _icon = TagLook.Icon(tag.Icon);
    [ObservableProperty] private IBrush _brush = TagLook.Brush(tag.Color);
    [ObservableProperty] private int _count = tag.Count;
    [ObservableProperty] private bool _isSelected;

    public void Update(Tag t)
    {
        Name = t.Name;
        Icon = TagLook.Icon(t.Icon);
        Brush = TagLook.Brush(t.Color);
        Count = t.Count;
    }
}

/// <summary>A tag shown as a chip on a file row.</summary>
public sealed record TagChip(string Name, string Icon, IBrush Background, IBrush Foreground);

public static class TagLook
{
    private static readonly Dictionary<string, IBrush> Brushes = new(StringComparer.OrdinalIgnoreCase);

    public static IBrush Brush(string hex)
    {
        if (Brushes.TryGetValue(hex, out var b)) return b;
        b = Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : new SolidColorBrush(Colors.Gray);
        return Brushes[hex] = b;
    }

    /// <summary>Black or white, whichever reads better on the tag color.</summary>
    public static IBrush TextOn(string hex)
    {
        if (!Color.TryParse(hex, out var c)) return Avalonia.Media.Brushes.White;
        var lum = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
        return lum > 160 ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White;
    }

    /// <summary>One icon the WPF app stores is a Segoe Fluent Icons glyph (Code), which macOS has no font for.</summary>
    public static string Icon(string icon) => icon switch
    {
        "\uE943" => "</>",
        _ when icon.Length > 0 && icon[0] is >= '\uE000' and <= '\uF8FF' => "●",
        "" => "●",
        _ => icon,
    };

    public static TagChip Chip(Tag t) => new(t.Name, Icon(t.Icon), Brush(t.Color), TextOn(t.Color));
}

/// <summary>A sidebar place: a well-known folder or a volume.</summary>
public sealed record PlaceViewModel(string Name, string Path, string Kind);

/// <summary>A row in the file list.</summary>
public sealed partial class ItemViewModel(FileEntry entry, IReadOnlyList<TagChip> tags, bool showFolder) : ObservableObject
{
    public FileEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string FullPath => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsFile => !Entry.IsDirectory;
    public DateTime Modified => Entry.Modified;
    public string ModifiedText => Entry.Modified.ToString("g");
    public long SizeSort => Entry.IsDirectory ? -1 : Entry.Size;
    public string SizeText => Entry.IsDirectory ? "" : FormatSize(Entry.Size);
    public string Kind => Entry.IsDirectory ? "Folder" : Path.GetExtension(Entry.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } e ? e + " file" : "File";
    /// <summary>Where the item is, shown in tag views (which mix folders).</summary>
    public string Folder => showFolder ? Path.GetDirectoryName(Entry.FullPath) ?? "" : "";
    /// <summary>Tag chips, in sidebar order. Also a sort key for the Tags column.</summary>
    [ObservableProperty] private IReadOnlyList<TagChip> _tags = tags;
    public string TagsSort => string.Join(",", Tags.Select(t => t.Name));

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
