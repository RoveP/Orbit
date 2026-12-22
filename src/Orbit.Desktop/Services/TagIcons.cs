using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>One shape of an icon: filled, or stroked with a pen of <see cref="StrokeWidth"/> (as Lucide's icons are).</summary>
public sealed record IconShape(Geometry Geometry, bool Filled, double StrokeWidth);

public sealed record TagIcon(string Key, string Title, Rect ViewBox, IReadOnlyList<IconShape> Shapes);

/// <summary>
/// The icons a value's attribute can have: SVG files in the TagIcons folder next to the executable (shared with the WPF
/// app's src/Orbit/TagIcons) and in Orbit's data folder under TagIcons. "07-folder.svg" is the icon "folder"; the number
/// sets its order. Reads paths, circles, ellipses and rects; filled unless fill="none".
/// </summary>
public static class TagIcons
{
    public const string Default = "orb";

    // Tags made before the icons were files store a symbol.
    private static readonly Dictionary<string, string> Legacy = new()
    {
        ["●"] = "orb", ["👥"] = "team", ["★"] = "star", ["⬢"] = "branch", ["▰"] = "folder", ["▮"] = "file",
        ["⬟"] = "briefcase", ["✹"] = "bug", ["◆"] = "tag", ["♥"] = "heart", ["⚑"] = "flag", ["!"] = "important",
        ["▲"] = "priority", ["✓"] = "done", ["✚"] = "health", ["⚡"] = "bolt", ["✦"] = "sparkle", ["☁"] = "cloud",
        ["⌂"] = "home", ["✉"] = "mail", ["✎"] = "pencil", ["♬"] = "music", ["$"] = "coins", ["∞"] = "infinity",
        ["?"] = "question", ["■"] = "square", ["☀"] = "sun", ["⬣"] = "hexagon",
    };

    private static Dictionary<string, TagIcon>? _byKey;

    public static TagIcon? Find(string? value)
    {
        if (string.IsNullOrEmpty(value)) value = Default;
        var all = _byKey ??= LoadAll();
        if (all.TryGetValue(value, out var icon)) return icon;
        return Legacy.TryGetValue(value, out var key) && all.TryGetValue(key, out icon) ? icon : all.GetValueOrDefault(Default);
    }

    private static Dictionary<string, TagIcon> LoadAll()
    {
        var byKey = new Dictionary<string, TagIcon>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "TagIcons"), Path.Combine(AppPaths.DataFolder, "TagIcons") })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.svg"))
                if (Load(file) is { } icon) byKey[icon.Key] = icon;
        }
        return byKey;
    }

    internal static TagIcon? Load(string file)
    {
        try
        {
            var svg = XDocument.Load(file).Root!;
            XNamespace ns = svg.Name.Namespace;
            var vb = ((string?)svg.Attribute("viewBox") ?? "0 0 24 24").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var rootFilled = (string?)svg.Attribute("fill") != "none";
            var rootStroke = Num(svg.Attribute("stroke-width")) ?? 2;
            var shapes = new List<IconShape>();
            foreach (var el in svg.Descendants())
            {
                Geometry? g = el.Name.LocalName switch
                {
                    "path" when (string?)el.Attribute("d") is { } d => Geometry.Parse(d),
                    "circle" => new EllipseGeometry(new Rect(Num(el.Attribute("cx"))!.Value - Num(el.Attribute("r"))!.Value,
                        Num(el.Attribute("cy"))!.Value - Num(el.Attribute("r"))!.Value, 2 * Num(el.Attribute("r"))!.Value, 2 * Num(el.Attribute("r"))!.Value)),
                    "ellipse" => new EllipseGeometry(new Rect(Num(el.Attribute("cx"))!.Value - Num(el.Attribute("rx"))!.Value,
                        Num(el.Attribute("cy"))!.Value - Num(el.Attribute("ry"))!.Value, 2 * Num(el.Attribute("rx"))!.Value, 2 * Num(el.Attribute("ry"))!.Value)),
                    "rect" => new RectangleGeometry(new Rect(Num(el.Attribute("x")) ?? 0, Num(el.Attribute("y")) ?? 0,
                        Num(el.Attribute("width")) ?? 0, Num(el.Attribute("height")) ?? 0)),
                    _ => null,
                };
                if (g == null) continue;
                if (g is PathGeometry pg && (string?)el.Attribute("fill-rule") == "evenodd") pg.FillRule = FillRule.EvenOdd;
                var filled = (string?)el.Attribute("fill") is { } f ? f != "none" : rootFilled;
                shapes.Add(new IconShape(g, filled, Num(el.Attribute("stroke-width")) ?? rootStroke));
            }
            if (shapes.Count == 0) return null;
            var name = Path.GetFileNameWithoutExtension(file);
            var dash = name.IndexOf('-');
            var key = dash > 0 && name[..dash].All(char.IsDigit) ? name[(dash + 1)..] : name;
            var title = svg.Element(ns + "title")?.Value ?? key;
            return new TagIcon(key, title, new Rect(vb[0], vb[1], vb[2], vb[3]), shapes);
        }
        catch
        {
            return null;
        }
    }

    private static double? Num(XAttribute? a) =>
        a != null && double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
