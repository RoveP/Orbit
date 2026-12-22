using System.Text.Json;

namespace Orbit.Desktop.Services;

/// <summary>
/// The WPF app's sidebar order (TagOrder, AttributeOrder) and folded attributes (CollapsedAttributes), read from its
/// settings.json next to the tag database. Used once, to start the desktop app with the same order when it has none of its own.
/// </summary>
public static class TagOrder
{
    public static (List<long> Tags, List<long> Attributes, List<long> Collapsed) LoadFromWpf(string dbPath)
    {
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(dbPath)!, "settings.json");
            if (!File.Exists(file)) return ([], [], []);
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            List<long> Ids(string name) =>
                doc.RootElement.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt64()).ToList()
                    : [];
            return (Ids("TagOrder"), Ids("AttributeOrder"), Ids("CollapsedAttributes"));
        }
        catch { return ([], [], []); } // a broken settings file just means alphabetical order
    }
}
