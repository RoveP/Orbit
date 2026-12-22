using Orbit.Core;

namespace Orbit.Desktop.ViewModels;

/// <summary>What the file list shows: a folder, or the items with some values (a value, an attribute or an Orbit).</summary>
public abstract record NavLocation
{
    /// <summary>
    /// Reads a location as Orbit stores views: a folder path, <c>tags:&lt;all|any&gt;:&lt;value ids&gt;:&lt;excluded&gt;[:&lt;attribute ids&gt;]</c>,
    /// or <c>orbit:&lt;id&gt;</c> (resolved with <paramref name="store"/>). Null if it can't.
    /// </summary>
    public static NavLocation? Parse(string s, TagStore store)
    {
        if (s.StartsWith("orbit:"))
        {
            var id = s[6..];
            var orbit = store.GetOrbits().FirstOrDefault(o => o.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase));
            return orbit == null ? null : ParseTags(orbit.View) is { } t ? t with { OrbitId = orbit.Id } : null;
        }
        if (s.StartsWith("tags:")) return ParseTags(s);
        return Directory.Exists(s) ? new FolderNav(Path.GetFullPath(s)) : null;
    }

    public static TagNav? ParseTags(string s)
    {
        var parts = s.Split(':');
        if (parts.Length < 3 || parts[0] != "tags") return null;
        long[] Ids(int i) => parts.Length > i && parts[i].Length > 0 ? parts[i].Split(',').Select(long.Parse).ToArray() : [];
        try { return new TagNav(Ids(2), Ids(4), parts[1] == "any" ? TagMatch.Any : TagMatch.All, Ids(3)); }
        catch (FormatException) { return null; }
    }
}

public sealed record FolderNav(string Path) : NavLocation
{
    public bool Equals(FolderNav? o) => o != null && string.Equals(Trim(Path), Trim(o.Path), StringComparison.OrdinalIgnoreCase);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Trim(Path));
    private static string Trim(string p) => p.Length > 1 ? p.TrimEnd('\\', '/') : p;
}

/// <summary>Items with each of <see cref="Values"/> and some value of each of <see cref="Attributes"/> (Any: one of them).</summary>
public sealed record TagNav(long[] Values, long[] Attributes, TagMatch Match, long[] Exclude, string? OrbitId = null) : NavLocation
{
    public IReadOnlyList<IReadOnlyCollection<long>> Groups(TagStore store) =>
        Values.Select(id => (IReadOnlyCollection<long>)[id])
            .Concat(Attributes.Select(a => (IReadOnlyCollection<long>)store.GetValues(a).Select(v => v.Id).ToList()))
            .ToList();

    public bool Equals(TagNav? o) => o != null && Match == o.Match && OrbitId == o.OrbitId && Values.SequenceEqual(o.Values)
                                     && Attributes.SequenceEqual(o.Attributes) && Exclude.SequenceEqual(o.Exclude);
    public override int GetHashCode() => HashCode.Combine(Match, OrbitId, Values.Length, Attributes.Length);
}
