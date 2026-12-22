using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace Orbit.Services;

/// <summary>
/// The icons a tag can have: SVG files in the TagIcons folder next to Orbit.exe (from src/Orbit/TagIcons) and in
/// %LOCALAPPDATA%\Orbit\TagIcons, where you can add your own without rebuilding. A file "07-folder.svg" is the icon
/// "folder"; the number only sets the order in the icon picker. A tag stores the icon's name. Tags made before the icons
/// were files store a symbol ("●", "👥"…), which maps to the matching icon here; anything else is drawn as text.
/// </summary>
public static class TagIcons
{
    public sealed record Icon(string Key, string Title, Rect ViewBox, IReadOnlyList<Geometry> Shapes);

    public const string Default = "orb";

    private static readonly Dictionary<string, string> Legacy = new()
    {
        ["●"] = "orb", ["👥"] = "team", ["★"] = "star", ["⬢"] = "branch", ["\uE943"] = "code", ["▰"] = "folder",
        ["▮"] = "file", ["⬟"] = "briefcase", ["✹"] = "bug", ["◆"] = "tag", ["♥"] = "heart", ["⚑"] = "flag",
        ["!"] = "important", ["▲"] = "priority", ["✓"] = "done", ["✚"] = "health", ["⚡"] = "bolt", ["✦"] = "sparkle",
        ["☁"] = "cloud", ["⌂"] = "home", ["✉"] = "mail", ["✎"] = "pencil", ["♬"] = "music", ["$"] = "coins",
        ["∞"] = "infinity", ["?"] = "question", ["■"] = "square", ["☀"] = "sun", ["⬣"] = "hexagon",
    };

    private static IReadOnlyList<Icon>? _all;
    private static Dictionary<string, Icon>? _byKey;

    public static string UserFolder => Path.Combine(Orbit.Core.AppPaths.DataFolder, "TagIcons");

    /// <summary>Every icon, in picker order: built-in ones by file name, then your own (yours win on a name clash).</summary>
    public static IReadOnlyList<Icon> All
    {
        get
        {
            if (_all != null) return _all;
            var byKey = new Dictionary<string, Icon>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "TagIcons"), UserFolder })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.svg").OrderBy(f => Path.GetFileName(f), ViewModels.NaturalComparer.Instance))
                {
                    if (Load(file) is not { } icon) continue;
                    if (!byKey.ContainsKey(icon.Key)) order.Add(icon.Key);
                    byKey[icon.Key] = icon;
                }
            }
            _byKey = byKey;
            return _all = order.Select(k => byKey[k]).ToList();
        }
    }

    /// <summary>The icon a tag's stored value stands for, or null to draw that value as text.</summary>
    public static Icon? Find(string? value)
    {
        if (string.IsNullOrEmpty(value)) value = Default;
        _ = All;
        if (_byKey!.TryGetValue(value, out var icon)) return icon;
        return Legacy.TryGetValue(value, out var key) && _byKey.TryGetValue(key, out icon) ? icon : null;
    }

    /// <summary>The stored value as an icon name when there is one (old symbols become names).</summary>
    public static string Normalize(string? value) => Find(value)?.Key ?? value ?? Default;

    /// <summary>
    /// Reads an SVG made of paths, circles, ellipses, rects, lines and polylines. Filled shapes are filled (fill-rule="evenodd"
    /// respected); stroked ones (fill="none" stroke="currentColor", as Lucide's icons are) are turned into the outline of their
    /// stroke, with its width, caps and joins. Null if it isn't one.
    /// </summary>
    internal static Icon? Load(string file)
    {
        try
        {
            var doc = XDocument.Load(file);
            var svg = doc.Root!;
            var vb = ((string?)svg.Attribute("viewBox") ?? "0 0 24 24").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var shapes = new List<Geometry>();
            foreach (var e in svg.Descendants())
            {
                if (ShapeOf(e) is not { } g) continue;
                // Attributes on the element win over the ones on <svg> (or a <g> around it).
                string? Attr(string n) => e.AncestorsAndSelf().Select(a => (string?)a.Attribute(n)).FirstOrDefault(v => v != null);
                if (Attr("fill") != "none")
                {
                    g.Freeze();
                    shapes.Add(g);
                }
                if (Attr("stroke") is { } stroke && stroke != "none")
                {
                    var width = double.TryParse(Attr("stroke-width"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : 1;
                    var cap = Attr("stroke-linecap") switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
                    var pen = new Pen(Brushes.Black, width)
                    {
                        StartLineCap = cap, EndLineCap = cap,
                        LineJoin = Attr("stroke-linejoin") switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter },
                    };
                    var outline = g.GetWidenedPathGeometry(pen, 0.01, ToleranceType.Absolute);
                    outline.FillRule = FillRule.Nonzero;
                    outline.Freeze();
                    shapes.Add(outline);
                }
            }
            if (shapes.Count == 0 || vb.Length != 4) return null;
            var name = Path.GetFileNameWithoutExtension(file);
            var dash = name.IndexOf('-');
            var key = dash > 0 && name[..dash].All(char.IsDigit) ? name[(dash + 1)..] : name;
            var title = svg.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
            return new Icon(key.ToLowerInvariant(), string.IsNullOrEmpty(title) ? key : title, new Rect(vb[0], vb[1], vb[2], vb[3]), shapes);
        }
        catch { return null; } // a broken file just isn't offered
    }

    /// <summary>The geometry of one SVG shape element, or null for anything else.</summary>
    private static Geometry? ShapeOf(XElement e)
    {
        double N(string n) => double.TryParse((string?)e.Attribute(n), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        switch (e.Name.LocalName)
        {
            case "path" when (string?)e.Attribute("d") is { Length: > 0 } d:
                var rule = (string?)e.Attribute("fill-rule") ?? (string?)e.Attribute("clip-rule");
                return Geometry.Parse((rule == "evenodd" ? "F0 " : "F1 ") + d);
            case "circle": return new EllipseGeometry(new Point(N("cx"), N("cy")), N("r"), N("r"));
            case "ellipse": return new EllipseGeometry(new Point(N("cx"), N("cy")), N("rx"), N("ry"));
            case "rect": return new RectangleGeometry(new Rect(N("x"), N("y"), N("width"), N("height")), N("rx") > 0 ? N("rx") : N("ry"), N("ry") > 0 ? N("ry") : N("rx"));
            case "line": return new LineGeometry(new Point(N("x1"), N("y1")), new Point(N("x2"), N("y2")));
            case "polyline" or "polygon" when (string?)e.Attribute("points") is { Length: > 0 } pts:
                var nums = pts.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (nums.Length < 4) return null;
                var data = "M" + string.Join(" L", Enumerable.Range(0, nums.Length / 2).Select(i => $"{nums[i * 2].ToString(System.Globalization.CultureInfo.InvariantCulture)},{nums[i * 2 + 1].ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
                return Geometry.Parse(e.Name.LocalName == "polygon" ? data + " Z" : data);
            default: return null;
        }
    }

    /// <summary>Forget the loaded icons (after adding files).</summary>
    public static void Reload() { _all = null; _byKey = null; }
}
