using System.Text.Json;

namespace Orbit.Core;

/// <summary>
/// A saved, named view of attributes (Red team, UI tests), shown in Orbit's sidebar. <see cref="View"/> is a view string:
/// <c>tags:&lt;all|any&gt;:&lt;value ids&gt;:&lt;excluded value ids&gt;[:&lt;attribute ids&gt;]</c> (attribute ids mean "any value of").
/// <see cref="Color"/>: the color of its icon (null: Orbit's default purple). Kept in the tag database, so orbitx and
/// AI agents can make them too.
/// </summary>
public sealed record OrbitDef(string Id, string Name, string View, string? Color = null)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal string ToJson() => JsonSerializer.Serialize(this, Json);
    internal static OrbitDef? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<OrbitDef>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>A view string: every value (All) or one of them (Any), any value of each attribute, minus the excluded values.</summary>
    public static string ViewOf(IEnumerable<long> values, TagMatch match, IEnumerable<long>? exclude = null, IEnumerable<long>? attributes = null)
    {
        var any = attributes?.Distinct().Order().ToArray() ?? [];
        return $"tags:{(match == TagMatch.Any ? "any" : "all")}:{string.Join(",", values.Distinct().Order())}:{string.Join(",", (exclude ?? []).Distinct().Order())}"
            + (any.Length > 0 ? ":" + string.Join(",", any) : "");
    }

    /// <summary>The parts of <see cref="View"/>.</summary>
    public (long[] Values, TagMatch Match, long[] Exclude, long[] Attributes) Parts()
    {
        var parts = View.Split(':');
        long[] Ids(int i) => parts.Length > i && parts[i].Length > 0 ? parts[i].Split(',').Select(long.Parse).ToArray() : [];
        return (Ids(2), parts.ElementAtOrDefault(1) == "any" ? TagMatch.Any : TagMatch.All, Ids(3), Ids(4));
    }

    /// <summary>"Squad: Red + Feature: Checkout", for listing.</summary>
    public string Describe(Func<long, string?> valueName, Func<long, string?> attributeName)
    {
        var (values, match, exclude, attributes) = Parts();
        var join = match == TagMatch.All ? " + " : " | ";
        var parts = attributes.Select(a => attributeName(a) is { } n ? $"any {n}" : null)
            .Concat(values.Select(valueName)).OfType<string>().ToList();
        var text = parts.Count == 0 ? "(nothing)" : string.Join(join, parts);
        if (exclude.Length > 0) text += " − " + string.Join(", ", exclude.Select(valueName).OfType<string>());
        return text;
    }
}
