using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Services;

/// <summary>
/// The icons an attribute can have, the same SVG files the WPF app uses: src/Orbit/TagIcons (linked into this project and
/// copied next to the app) and the TagIcons folder in Orbit's data folder (~/Library/Application Support/Orbit/TagIcons),
/// where you can add your own. "07-folder.svg" is the icon "folder"; the number only sets its place in the icon picker.
/// Values store their attribute's icon name. Older databases store a symbol ("●", "👥"…), which maps to the matching icon.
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
                foreach (var file in Directory.EnumerateFiles(dir, "*.svg").OrderBy(f => Path.GetFileName(f)!, NaturalComparer.Instance))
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

    /// <summary>The icon a stored value stands for, or null to draw that value as text.</summary>
    public static Icon? Find(string? value)
    {
        if (string.IsNullOrEmpty(value)) value = Default;
        _ = All;
        if (_byKey!.TryGetValue(value, out var icon)) return icon;
        return Legacy.TryGetValue(value, out var key) && _byKey.TryGetValue(key, out icon) ? icon : null;
    }

    /// <summary>The stored value as an icon name when there is one (old symbols become names).</summary>
    public static string Normalize(string? value) => Find(value)?.Key ?? value ?? Default;

    /// <summary>Reads an SVG made of &lt;path d="..."&gt; elements (fill-rule="evenodd" respected). Null if it isn't one.</summary>
    internal static Icon? Load(string file)
    {
        try
        {
            var svg = XDocument.Load(file).Root!;
            var vb = ((string?)svg.Attribute("viewBox") ?? "0 0 24 24").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var shapes = new List<Geometry>();
            foreach (var p in svg.Descendants().Where(e => e.Name.LocalName == "path"))
            {
                if ((string?)p.Attribute("d") is not { Length: > 0 } d) continue;
                var rule = (string?)p.Attribute("fill-rule") ?? (string?)p.Attribute("clip-rule");
                shapes.Add(Geometry.Parse((rule == "evenodd" ? "F0 " : "F1 ") + d));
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

    /// <summary>Forget the loaded icons (to pick up files added since Orbit started).</summary>
    public static void Reload() { _all = null; _byKey = null; }
}
