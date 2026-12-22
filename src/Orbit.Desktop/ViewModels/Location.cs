using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>
/// What a tab shows: a folder, the Trash, or items by value. A value view has values (<see cref="TagIds"/>) and attributes
/// (<see cref="AttributeIds"/>, any of their values): Match All needs every one of them, Any at least one, as in the WPF app.
/// <see cref="Exclude"/> hides items with those values.
/// </summary>
public sealed class Location : IEquatable<Location>
{
    public string? Folder { get; }
    public long[] TagIds { get; }
    public TagMatch Match { get; }
    public long[] Exclude { get; }
    public long[] AttributeIds { get; }
    public bool IsTrash { get; }

    public Location(string? folder, long[] tagIds, TagMatch match, long[]? exclude = null, long[]? attributeIds = null, bool isTrash = false)
    {
        Folder = folder;
        TagIds = tagIds;
        Match = match;
        Exclude = exclude ?? [];
        AttributeIds = attributeIds ?? [];
        IsTrash = isTrash;
    }

    public static Location ForFolder(string path) => new(path, [], TagMatch.All);
    public static Location Home => ForFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public static Location Trash { get; } = new(null, [], TagMatch.All, isTrash: true);
    public bool IsTagView => Folder == null && !IsTrash;
    public bool IsEmptyTagView => IsTagView && TagIds.Length == 0 && AttributeIds.Length == 0 && Exclude.Length == 0;

    public Location WithTags(long[] ids) => new(null, ids, Match, Exclude, AttributeIds);
    public Location WithMatch(TagMatch m) => new(Folder, TagIds, m, Exclude, AttributeIds, IsTrash);
    public Location WithFilter(long[] tagIds, long[] attributeIds, long[] exclude) => new(null, tagIds, Match, exclude, attributeIds);

    /// <summary>For <see cref="TagStore.QueryGroups"/>: one group per value, and one per attribute with all its values.</summary>
    public IReadOnlyList<IReadOnlyCollection<long>> Groups() =>
        TagIds.Select(id => (IReadOnlyCollection<long>)[id])
            .Concat(AttributeIds.Select(a => (IReadOnlyCollection<long>)App.Tags.GetValues(a).Select(v => v.Id).ToList()))
            .ToList();

    /// <summary>Key the view (icons/details, sort, grouping) is remembered under.</summary>
    public string ViewKey => Folder is { } f ? "f:" + Trim(f).ToLowerInvariant() : $"t:{Serialize()}";

    /// <summary>
    /// For the session file: a folder path, "trash:", or the WPF app's form "tags:&lt;all|any&gt;:&lt;values&gt;:&lt;excluded&gt;[:&lt;attributes&gt;]".
    /// </summary>
    public string Serialize()
    {
        if (IsTrash) return "trash:";
        if (Folder != null) return Folder;
        var s = $"tags:{(Match == TagMatch.Any ? "any" : "all")}:{string.Join(",", TagIds)}:{string.Join(",", Exclude)}";
        return AttributeIds.Length > 0 ? s + ":" + string.Join(",", AttributeIds) : s;
    }

    public static Location? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s is "trash:" or "recyclebin:") return Trash;
        if (s.StartsWith("tags:"))
        {
            var parts = s.Split(':');
            long[] Ids(int i) => parts.Length > i && parts[i].Length > 0
                ? parts[i].Split(',').Select(p => long.TryParse(p, out var v) ? v : -1).Where(v => v >= 0).ToArray()
                : [];
            var loc = new Location(null, Ids(2), parts.ElementAtOrDefault(1) == "any" ? TagMatch.Any : TagMatch.All, Ids(3), Ids(4));
            return loc.IsEmptyTagView ? null : loc;
        }
        return ForFolder(s);
    }

    private static string Trim(string p) => p.Length > 1 ? p.TrimEnd('/', OperatingSystem.IsWindows() ? '\\' : '/') : p;

    public bool Equals(Location? o) =>
        o != null && IsTrash == o.IsTrash && Match == o.Match && TagIds.SequenceEqual(o.TagIds) && Exclude.SequenceEqual(o.Exclude)
        && AttributeIds.SequenceEqual(o.AttributeIds)
        && (Folder == null ? o.Folder == null : o.Folder != null && string.Equals(Trim(Folder), Trim(o.Folder), FileIdentity.PathComparison));

    public override bool Equals(object? obj) => Equals(obj as Location);
    public override int GetHashCode() => HashCode.Combine(Folder == null ? 0 : FileIdentity.PathComparer.GetHashCode(Trim(Folder)), Match, TagIds.Length, AttributeIds.Length, IsTrash);
    public static bool operator ==(Location? a, Location? b) => a?.Equals(b) ?? b is null;
    public static bool operator !=(Location? a, Location? b) => !(a == b);
}
