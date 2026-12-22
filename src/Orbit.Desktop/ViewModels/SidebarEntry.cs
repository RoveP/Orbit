using System.Collections.ObjectModel;
using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>A row in the sidebar: an Orbit, a value, an attribute or a place. Clicking it shows <see cref="Target"/>.</summary>
public class SidebarEntry(string name, TagIcon? icon, IBrush? brush, NavLocation target, string? count = null) : ObservableObject
{
    public string Name { get; } = name;
    public TagIcon? Icon { get; } = icon;
    public IBrush? Brush { get; } = brush;
    public NavLocation Target { get; } = target;
    /// <summary>How many items have it, as shown (null: not shown).</summary>
    public string? Count { get; } = count;
    public string? ToolTip { get; init; }
    /// <summary>The value this row is (null for other rows).</summary>
    public long? ValueId { get; init; }
    /// <summary>The attribute this row is, or the one its value belongs to.</summary>
    public long? AttributeId { get; init; }
    /// <summary>The quick-access pin this row is (null for other rows).</summary>
    public string? PinnedPath { get; init; }
    /// <summary>The Orbit this row is.</summary>
    public string? OrbitId { get; init; }

    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    private Avalonia.Media.Imaging.Bitmap? _image;
    private bool _imageAsked;

    /// <summary>A place's icon from the system (folders and drives), loaded the first time it's shown; null until then.</summary>
    public Avalonia.Media.Imaging.Bitmap? Image
    {
        get
        {
            if (!_imageAsked && Target is FolderNav f)
            {
                _imageAsked = true;
                LoadImage(f.Path);
            }
            return _image;
        }
    }

    public bool HasImage => _image != null;

    private async void LoadImage(string path)
    {
        try
        {
            var image = await Services.Shell.Thumbnails.GetIconAsync(path, true, 18);
            if (image == null) return;
            _image = image;
            OnPropertyChanged(nameof(Image));
            OnPropertyChanged(nameof(HasImage));
        }
        catch { /* the glyph stays */ }
    }
}

/// <summary>An attribute with its values below it. The chevron folds the values away.</summary>
public sealed class AttributeEntry(string name, TagIcon? icon, IBrush? brush, NavLocation target, IEnumerable<SidebarEntry> values)
    : SidebarEntry(name, icon, brush, target)
{
    public ObservableCollection<SidebarEntry> Values { get; } = new(values);

    private bool _isExpanded = true;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (Set(ref _isExpanded, value)) { OnPropertyChanged(nameof(Chevron)); OnPropertyChanged(nameof(ChevronGlyph)); } }
    }

    public TagIcon Chevron => IsExpanded ? UiIcons.ChevronDown : UiIcons.ChevronRight;

    /// <summary>The chevron in the icon font: down when open, right when folded.</summary>
    public string ChevronGlyph => IsExpanded ? "\uE70D" : "\uE76C";
}
