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

    /// <summary>A place's icon: a tag icon by name, or one of these.</summary>
    public static TagIcon? For(string key) => key == "drive" ? Drive : TagIcons.Find(key);
}
