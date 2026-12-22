using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

public enum LocationKind { Folder, Tags, Trash, Start, Search, Archive, Welcome }

/// <summary>
/// What a tab shows: a folder, items by value, the Trash, the Home page (<see cref="Start"/>), a whole-computer search, or a folder
/// inside an archive. A value view has values (<see cref="TagIds"/>) and attributes (<see cref="AttributeIds"/>, any of their
/// values): Match All needs every one of them, Any at least one, as in the WPF app. <see cref="Exclude"/> hides items with those values.
/// With <see cref="OrbitId"/> it is that saved Orbit: the tab shows its name, and follows it when it is edited.
/// </summary>
public sealed class Location : IEquatable<Location>
{
    public LocationKind Kind { get; }
    public string? Folder { get; }
    public long[] TagIds { get; }
    public TagMatch Match { get; }
    public long[] Exclude { get; }
    public long[] AttributeIds { get; }
    /// <summary>The Orbit this view is, or null. Changing the view (<see cref="WithFilter"/>, <see cref="WithMatch"/>) makes it an unsaved one.</summary>
    public string? OrbitId { get; private init; }
    /// <summary>The words of a whole-computer search.</summary>
    public string Query { get; private init; } = "";
    /// <summary>The archive file, and the folder inside it ("" for its root).</summary>
    public string Archive { get; private init; } = "";
    public string Inner { get; private init; } = "";

    private Location(LocationKind kind, string? folder, long[] tagIds, TagMatch match, long[]? exclude, long[]? attributeIds)
    {
        Kind = kind;
        Folder = folder;
        TagIds = tagIds;
        Match = match;
        Exclude = exclude ?? [];
        AttributeIds = attributeIds ?? [];
    }

    /// <summary>Items by value.</summary>
    public Location(long[] tagIds, TagMatch match, long[]? exclude = null, long[]? attributeIds = null)
        : this(LocationKind.Tags, null, tagIds, match, exclude, attributeIds) { }

    private static Location Of(LocationKind kind) => new(kind, null, [], TagMatch.All, null, null);

    public static Location ForFolder(string path) => new(LocationKind.Folder, path, [], TagMatch.All, null, null);
    public static Location ForSearch(string query) => new(LocationKind.Search, null, [], TagMatch.All, null, null) { Query = query };
    public static Location ForArchive(string archive, string inner = "") =>
        new(LocationKind.Archive, null, [], TagMatch.All, null, null) { Archive = archive, Inner = inner };
    public static Location UserFolder => ForFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    /// <summary>The Home page: quick access, values, recent files, drives.</summary>
    public static Location Start { get; } = Of(LocationKind.Start);
    public static Location Trash { get; } = Of(LocationKind.Trash);
    /// <summary>The Welcome page, where new tabs open: what Orbit is about and how to start.</summary>
    public static Location Welcome { get; } = Of(LocationKind.Welcome);

    public bool IsTrash => Kind == LocationKind.Trash;
    public bool IsStart => Kind == LocationKind.Start;
    public bool IsWelcome => Kind == LocationKind.Welcome;
    public bool IsSearch => Kind == LocationKind.Search;
    public bool IsArchive => Kind == LocationKind.Archive;
    public bool IsTagView => Kind == LocationKind.Tags;
    public bool IsEmptyTagView => IsTagView && TagIds.Length == 0 && AttributeIds.Length == 0 && Exclude.Length == 0;

    public Location AsOrbit(string? id) => new(TagIds, Match, Exclude, AttributeIds) { OrbitId = id };
    public Location WithMatch(TagMatch m) => new(TagIds, m, Exclude, AttributeIds);
    public Location WithFilter(long[] tagIds, long[] attributeIds, long[] exclude) => new(tagIds, Match, exclude, attributeIds);

    /// <summary>Path inside the archive of an item shown here (items carry the archive's path, a separator, then the inner path).</summary>
    public string InnerOf(string itemPath) => itemPath.Length > Archive.Length + 1 ? itemPath[(Archive.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/') : "";

    /// <summary>For <see cref="TagStore.QueryGroups"/>: one group per value, and one per attribute with all its values.</summary>
    public IReadOnlyList<IReadOnlyCollection<long>> Groups() =>
        TagIds.Select(id => (IReadOnlyCollection<long>)[id])
            .Concat(AttributeIds.Select(a => (IReadOnlyCollection<long>)App.Tags.GetValues(a).Select(v => v.Id).ToList()))
            .ToList();

    /// <summary>Key the view (icons/details, sort, grouping) is remembered under. All searches share one.</summary>
    public string ViewKey => Kind switch
    {
        LocationKind.Folder => "f:" + Trim(Folder!).ToLowerInvariant(),
        LocationKind.Search => "search",
        LocationKind.Archive => "a:" + Archive.ToLowerInvariant(),
        LocationKind.Tags when OrbitId != null => "o:" + OrbitId,
        _ => $"t:{Serialize()}",
    };

    /// <summary>
    /// For the session file, in the WPF app's forms: a folder path, "start:", "trash:", "search:&lt;query&gt;",
    /// "welcome:", "orbit:&lt;id&gt;", "archive:&lt;path&gt;|&lt;inner&gt;" or "tags:&lt;all|any&gt;:&lt;values&gt;:&lt;excluded&gt;[:&lt;attributes&gt;]".
    /// </summary>
    public string Serialize()
    {
        switch (Kind)
        {
            case LocationKind.Folder: return Folder!;
            case LocationKind.Trash: return "trash:";
            case LocationKind.Start: return "start:";
            case LocationKind.Welcome: return "welcome:";
            case LocationKind.Tags when OrbitId != null: return "orbit:" + OrbitId;
            case LocationKind.Search: return "search:" + Query;
            case LocationKind.Archive: return $"archive:{Archive}|{Inner}";
        }
        var s = $"tags:{(Match == TagMatch.Any ? "any" : "all")}:{string.Join(",", TagIds)}:{string.Join(",", Exclude)}";
        return AttributeIds.Length > 0 ? s + ":" + string.Join(",", AttributeIds) : s;
    }

    public static Location? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s is "trash:" or "recyclebin:") return Trash;
        if (s is "start:" or "home:") return Start;
        if (s is "welcome:") return Welcome;
        if (s.StartsWith("orbit:")) return Orbits.Resolve(s[6..]);
        if (s.StartsWith("search:")) return s.Length > 7 ? ForSearch(s[7..]) : null;
        if (s.StartsWith("archive:"))
        {
            var bar = s.LastIndexOf('|');
            return bar < 0 ? ForArchive(s[8..]) : ForArchive(s[8..bar], s[(bar + 1)..]);
        }
        if (s.StartsWith("tags:"))
        {
            var parts = s.Split(':');
            long[] Ids(int i) => parts.Length > i && parts[i].Length > 0
                ? parts[i].Split(',').Select(p => long.TryParse(p, out var v) ? v : -1).Where(v => v >= 0).ToArray()
                : [];
            var loc = new Location(Ids(2), parts.ElementAtOrDefault(1) == "any" ? TagMatch.Any : TagMatch.All, Ids(3), Ids(4));
            return loc.IsEmptyTagView ? null : loc;
        }
        return ForFolder(s);
    }

    /// <summary>Whether a saved tab can be shown again: its folder or archive is there, its values still exist.</summary>
    public bool StillExists => Kind switch
    {
        LocationKind.Folder => Directory.Exists(Folder),
        LocationKind.Archive => File.Exists(Archive),
        LocationKind.Tags when OrbitId != null => Orbits.Get(OrbitId) != null,
        LocationKind.Tags => TagIds.Concat(Exclude).All(TagCatalog.Exists) && AttributeIds.All(TagCatalog.AttributeExists),
        _ => true,
    };

    private static string Trim(string p) => p.Length > 1 ? p.TrimEnd('/', OperatingSystem.IsWindows() ? '\\' : '/') : p;

    public bool Equals(Location? o) =>
        o != null && Kind == o.Kind && Match == o.Match && TagIds.SequenceEqual(o.TagIds) && Exclude.SequenceEqual(o.Exclude)
        && AttributeIds.SequenceEqual(o.AttributeIds) && OrbitId == o.OrbitId && Query == o.Query && Inner == o.Inner
        && string.Equals(Archive, o.Archive, FileIdentity.PathComparison)
        && string.Equals(Trim(Folder ?? ""), Trim(o.Folder ?? ""), FileIdentity.PathComparison);

    public override bool Equals(object? obj) => Equals(obj as Location);
    public override int GetHashCode() => HashCode.Combine(Folder == null ? 0 : FileIdentity.PathComparer.GetHashCode(Trim(Folder)), Match, TagIds.Length, AttributeIds.Length, Kind, Query, Inner);
    public static bool operator ==(Location? a, Location? b) => a?.Equals(b) ?? b is null;
    public static bool operator !=(Location? a, Location? b) => !(a == b);
}
