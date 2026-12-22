using System.Windows.Media;
using Orbit.Core;
using Orbit.Services;

namespace Orbit.ViewModels;

/// <summary>A tag on an item. <see cref="Name"/> is what the chip shows (for a value, just the value: "Red"); <see cref="FullName"/> its tooltip ("Team: Red").</summary>
public sealed record TagChip(long Id, string Name, string Icon, Brush Brush, string FullName, long? AttributeId = null)
{
    /// <summary>Color for the chip's tinted background and outline: very dark (or very light) colors use gray so the pill still shows.</summary>
    public Brush Tint => TagBrushes.Tint(Brush);
}

public static class TagBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Faint ring around tag dots, so dark colors like black still show on the dark theme.</summary>
    public static readonly Brush DotStroke = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private static readonly Brush NeutralTint = Freeze(new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA8)));

    public static Brush Tint(Brush b)
    {
        if (b is not SolidColorBrush { Color: var c }) return b;
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return lum < 0.18 || lum > 0.92 ? NeutralTint : b;
    }

    /// <summary>An attribute's icon: attributes have no color of their own (their values do), so it's drawn like text.</summary>
    public static Brush AttributeIcon => System.Windows.Application.Current?.TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;

    public static Brush For(string hex)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var b)) return b;
            try { b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { b = new SolidColorBrush(Colors.Gray); }
            b.Freeze();
            Cache[hex] = b;
            return b;
        }
    }
}

public class ItemViewModel : ObservableObject
{
    private FileEntry _entry;
    private IReadOnlyList<TagChip> _tags = [];
    private bool _isRenaming;
    private string _editName = "";
    private bool _isCut;

    public ItemViewModel(FileEntry entry, bool missing = false)
    {
        _entry = entry;
        IsMissing = missing;
        _icon = Shell.GetIcon(entry.FullPath, entry.IsDirectory);
        TypeName = Shell.GetTypeName(entry);
    }

    public FileEntry Entry
    {
        get => _entry;
        set
        {
            _entry = value;
            _cloud = null;
            _folderSize = null;
            OnPropertyChanged(null); // everything derived from the entry
        }
    }

    public string FullPath => _entry.FullPath;
    public string Name => _entry.Name;
    public bool IsDirectory => _entry.IsDirectory;

    /// <summary>How many rules are set on this folder (blank for files and folders without any).</summary>
    public string RuleCount => IsDirectory && Services.Rules.On(FullPath).Count is var n and > 0 ? n.ToString() : "";
    public bool HasRules => RuleCount.Length > 0;
    public string? RuleTip => HasRules ? string.Join("\n", Services.Rules.On(FullPath).Select(r => (r.Enabled ? "" : "(off) ") + Services.Rules.Describe(r))) + "\n\nClick to see or change them." : null;

    /// <summary>The rules changed: show the new count.</summary>
    public void RefreshRules()
    {
        OnPropertyChanged(nameof(RuleCount));
        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(RuleTip));
    }
    public bool IsMissing { get; }
    private ImageSource? _icon;
    /// <summary>Loaded with the item (often off the UI thread); if that failed, tried again on first use.</summary>
    public ImageSource? Icon => _icon ??= Shell.GetIcon(_entry.FullPath, _entry.IsDirectory);
    public string TypeName { get; }
    public DateTime Modified => _entry.Modified;
    public string ModifiedText => _entry.Modified == DateTime.MinValue ? "" : _entry.Modified.ToString("g");
    private long? _folderSize;
    /// <summary>Files: their size. Folders: their total size once calculated, else -1.</summary>
    public long Size => _entry.IsDirectory ? _folderSize ?? (_folderSize = Services.FolderSizes.Cached(_entry.FullPath)) ?? -1 : _entry.Size;
    public string SizeText => Size < 0 ? "" : FormatSize(Size);
    public bool IsFolderSizeKnown => _entry.IsDirectory && Size >= 0;

    public void SetFolderSize(long size)
    {
        _folderSize = size;
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(SizeText));
    }
    public virtual string Location => Path.GetDirectoryName(_entry.FullPath.TrimEnd('\\')) ?? "";
    private CloudState? _cloud;
    public CloudState Cloud => _cloud ??= IsMissing ? CloudState.None : Services.Cloud.StateOf(_entry.FullPath, _entry.Attributes);
    public string CloudGlyph => Services.Cloud.Badge(Cloud).Glyph;
    public string? CloudTip => Cloud == CloudState.None ? null : Services.Cloud.Badge(Cloud).Tip;
    public bool HasCloudState => Cloud != CloudState.None;
    public string CloudColor => Cloud == CloudState.OnlineOnly ? "#3A96DD" : "#6CCB5F";

    public bool IsHidden => (_entry.Attributes & FileAttributes.Hidden) != 0;
    public double ItemOpacity => IsMissing ? 0.45 : IsHidden || _isCut ? 0.6 : 1.0;

    public bool IsCut
    {
        get => _isCut;
        set { if (Set(ref _isCut, value)) OnPropertyChanged(nameof(ItemOpacity)); }
    }

    public IReadOnlyList<TagChip> Tags
    {
        get => _tags;
        private set { _tags = value; OnPropertyChanged(); OnPropertyChanged(nameof(TagSortKey)); }
    }

    private string _groupName = "";
    /// <summary>The (first) group this item is shown under when the tab groups its items.</summary>
    public string GroupName { get => _groupName; private set => Set(ref _groupName, value); }

    private string[][] _groupKeys = [];
    /// <summary>The groups the item is in, per grouping level (several names: it shows in each group).</summary>
    public string[][] GroupKeys => _groupKeys;

    public void SetGroupKeys(string[][] keys)
    {
        if (keys.Length == _groupKeys.Length && keys.Zip(_groupKeys).All(p => p.First.SequenceEqual(p.Second))) return;
        _groupKeys = keys;
        GroupName = keys.Length > 0 && keys[0].Length > 0 ? keys[0][0] : "";
        OnPropertyChanged(nameof(GroupKeys));
    }

    public string TagSortKey => string.Join(",", _tags.Select(t => t.Name));

    public bool IsRenaming
    {
        get => _isRenaming;
        set => Set(ref _isRenaming, value);
    }

    public string EditName
    {
        get => _editName;
        set => Set(ref _editName, value);
    }

    /// <summary>Sort key for one attribute's column.</summary>
    public string SortKeyOf(long? attributeId) => string.Join(", ", _tags.Where(c => c.AttributeId == attributeId).Select(c => c.Name));

    public void RefreshTags(long[]? knownIds = null)
    {
        var ids = knownIds ?? App.Tags.GetTagIds(_entry);
        if (ids.Length == 0) { if (_tags.Count > 0) Tags = []; return; }
        var chips = new List<TagChip>(ids.Length);
        foreach (var id in ids)
            if (App.Tags.GetTag(id) is { } t) chips.Add(new TagChip(t.Id, t.Name, t.Icon, TagBrushes.For(t.Color), t.FullName, t.AttributeId));
        chips.Sort((a, b) => Services.TagSort.Compare(a.Id, a.Name, b.Id, b.Name)); // same order as the sidebar
        if (!chips.Select(c => (c.Id, c.FullName, c.Icon, c.Brush)).SequenceEqual(_tags.Select(c => (c.Id, c.FullName, c.Icon, c.Brush))))
            Tags = chips;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes == 0 ? "0 KB" : "1 KB";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes / 1024.0;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{Math.Ceiling(v):N0} {units[u]}" : $"{v:0.#} {units[u]}";
    }
}


/// <summary>
/// Picks the chips for one column of the details list: ConverterParameter is an attribute id (its values) or nothing
/// (every value, for the single Attributes column).
/// </summary>
public sealed class ChipsOfConverter : System.Windows.Data.IValueConverter
{
    public static readonly ChipsOfConverter Instance = new();

    public object Convert(object value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not IReadOnlyList<TagChip> chips) return Array.Empty<TagChip>();
        return parameter switch
        {
            long id => chips.Where(c => c.AttributeId == id).ToList(),
            _ => chips,
        };
    }

    public object ConvertBack(object value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
