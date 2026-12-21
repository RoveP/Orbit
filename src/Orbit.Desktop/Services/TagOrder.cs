using System.Text.Json;

namespace Orbit.Desktop.Services;

/// <summary>
/// The sidebar order of tags, read from the WPF app's settings.json (its TagOrder list) next to the tag database.
/// Read-only for now: reordering by drag comes with the rest of the port.
/// </summary>
public static class TagOrder
{
    public static List<long> Load(string dbPath)
    {
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(dbPath)!, "settings.json");
            if (!File.Exists(file)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("TagOrder", out var arr) && arr.ValueKind == JsonValueKind.Array)
                return arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt64()).ToList();
        }
        catch { /* a broken settings file just means alphabetical order */ }
        return [];
    }
}
