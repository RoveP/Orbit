using System.Text.Json;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// The order attributes and values appear in: the order they were dragged into in the sidebar (TagOrder and AttributeOrder
/// in Orbit's settings.json, shared with the WPF app), then by name. Read once at start.
/// </summary>
public sealed class TagOrder
{
    private readonly Dictionary<long, int> _tags = [], _attributes = [];

    public static TagOrder Load()
    {
        var order = new TagOrder();
        try
        {
            var file = Environment.GetEnvironmentVariable("ORBIT_SETTINGS") is { Length: > 0 } test ? test : Path.Combine(AppPaths.DataFolder, "settings.json");
            if (!File.Exists(file)) return order;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Read(doc.RootElement, "TagOrder", order._tags);
            Read(doc.RootElement, "AttributeOrder", order._attributes);
        }
        catch { /* unreadable settings: names only */ }
        return order;
    }

    private static void Read(JsonElement root, string name, Dictionary<long, int> into)
    {
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        var i = 0;
        foreach (var e in arr.EnumerateArray())
            if (e.TryGetInt64(out var id)) into.TryAdd(id, i++);
    }

    public IEnumerable<TagAttribute> Sort(IEnumerable<TagAttribute> attributes) =>
        attributes.OrderBy(a => _attributes.GetValueOrDefault(a.Id, int.MaxValue)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

    public IEnumerable<Tag> Sort(IEnumerable<Tag> values) =>
        values.OrderBy(t => t.AttributeId is { } a ? _attributes.GetValueOrDefault(a, int.MaxValue) : int.MaxValue)
            .ThenBy(t => t.AttributeName ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => _tags.GetValueOrDefault(t.Id, int.MaxValue))
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase);
}
