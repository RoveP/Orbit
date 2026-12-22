using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Orbit.Desktop.ViewModels;

public static class Converters
{
    /// <summary>Sidebar place kind ("home", "desktop", …) to its icon from Styles.axaml.</summary>
    public static readonly IValueConverter PlaceIcon = new FuncValueConverter<string?, Geometry?>(kind =>
    {
        var key = kind switch
        {
            "home" => "HomeIcon", "desktop" => "DesktopIcon", "documents" => "DocumentsIcon",
            "downloads" => "DownloadsIcon", "disk" or "drive" => "DiskIcon", "trash" => "TrashIcon", _ => "FolderIcon",
        };
        return Application.Current!.Styles.TryGetResource(key, null, out var g) ? g as Geometry : null;
    });
}
