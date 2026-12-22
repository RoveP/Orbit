using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Orbit.Desktop.ViewModels;

public static class Converters
{
    /// <summary>A place's kind ("home", "desktop", …) to the name of its icon in Styles.axaml.</summary>
    public static string PlaceIconKey(string? kind) => kind switch
    {
        "start" => "HomeIcon", "home" => "UserIcon", "cloud" => "CloudIcon", "desktop" => "DesktopIcon", "documents" => "DocumentsIcon",
        "downloads" => "DownloadsIcon", "pictures" => "PicturesIcon", "disk" or "drive" or "volume" => "DiskIcon", "trash" => "TrashIcon", _ => "FolderIcon",
    };

    public static readonly IValueConverter PlaceIcon = new FuncValueConverter<string?, Geometry?>(kind =>
        Application.Current!.Styles.TryGetResource(PlaceIconKey(kind), null, out var g) ? g as Geometry : null);
}
