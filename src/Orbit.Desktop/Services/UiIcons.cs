using Avalonia;
using Avalonia.Media;

namespace Orbit.Desktop.Services;

/// <summary>Icons of the app itself (toolbar, drives), drawn with <see cref="Views.TagGlyph"/> like tag icons. 24×24, stroked.</summary>
public static class UiIcons
{
    private static TagIcon Stroked(string key, params string[] paths) =>
        new(key, key, new Rect(0, 0, 24, 24), paths.Select(p => new IconShape(Geometry.Parse(p), false, 2)).ToList());

    public static readonly TagIcon Back = Stroked("back", "M15 18l-6-6 6-6");
    public static readonly TagIcon Forward = Stroked("forward", "M9 18l6-6-6-6");
    public static readonly TagIcon Up = Stroked("up", "M12 19V5", "M5 12l7-7 7 7");
    public static readonly TagIcon Refresh = Stroked("refresh", "M21 12a9 9 0 1 1-3-6.7L21 8", "M21 3v5h-5");
    public static readonly TagIcon Search = Stroked("search", "M11 4a7 7 0 1 0 0 14a7 7 0 1 0 0-14z", "M21 21l-5-5");
    public static readonly TagIcon ChevronDown = Stroked("chevron-down", "M6 9l6 6 6-6");
    public static readonly TagIcon ChevronRight = Stroked("chevron-right", "M9 6l6 6-6 6");
    public static readonly TagIcon Drive = Stroked("drive", "M3 13h18", "M5.5 5h13l2.5 8v5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-5z", "M7 16h.01", "M11 16h.01");
    public static readonly TagIcon Plus = Stroked("plus", "M12 5v14", "M5 12h14");
    public static readonly TagIcon Close = Stroked("close", "M6 6l12 12", "M18 6L6 18");
    public static readonly TagIcon Details = Stroked("details", "M8 6h13", "M8 12h13", "M8 18h13", "M3 6h.01", "M3 12h.01", "M3 18h.01");
    public static readonly TagIcon Grid = Stroked("grid", "M4 4h6v6H4z", "M14 4h6v6h-6z", "M4 14h6v6H4z", "M14 14h6v6h-6z");
    public static readonly TagIcon Sort = Stroked("sort", "M7 4v16", "M3 16l4 4 4-4", "M17 20V4", "M13 8l4-4 4 4");
    public static readonly TagIcon Group = Stroked("group", "M4 5h16", "M8 10h12", "M8 14h12", "M4 19h16");
    public static readonly TagIcon PreviewPane = Stroked("preview-pane", "M4 4h16a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z", "M14 4v16");
    public static readonly TagIcon Computer = Stroked("computer", "M3 5a1 1 0 0 1 1-1h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1z", "M8 20h8", "M12 16v4");
    public static readonly TagIcon Trash = Stroked("trash", "M4 7h16", "M10 11v6", "M14 11v6", "M5 7l1 12a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2l1-12", "M9 7V4h6v3");
    public static readonly TagIcon More = Stroked("more", "M5 12h.01", "M12 12h.01", "M19 12h.01");

    /// <summary>A place's icon: a tag icon by name, or one of these.</summary>
    public static TagIcon? For(string key) => key switch
    {
        "drive" => Drive,
        "computer" => Computer,
        "trash" => Trash,
        _ => TagIcons.Find(key),
    };
}
