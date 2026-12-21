using Orbit.Core;

namespace Orbit.Desktop.ViewModels;

/// <summary>What a tab shows: a folder, or the items with a set of tags.</summary>
public sealed class Location : IEquatable<Location>
{
    public string? Folder { get; }
    public long[] TagIds { get; }
    public TagMatch Match { get; }

    public Location(string? folder, long[] tagIds, TagMatch match)
    {
        Folder = folder;
        TagIds = tagIds;
        Match = match;
    }

    public static Location ForFolder(string path) => new(path, [], TagMatch.All);
    public static Location Home => ForFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public bool IsTagView => Folder == null;

    public Location WithTags(long[] ids) => new(null, ids, Match);
    public Location WithMatch(TagMatch m) => new(Folder, TagIds, m);

    /// <summary>Key the view (icons/details, sort, grouping) is remembered under.</summary>
    public string ViewKey => Folder is { } f ? "f:" + Trim(f).ToLowerInvariant() : $"t:{Serialize()}";

    /// <summary>For the session file: a folder path, or "tags:all:1,2" / "tags:any:1,2".</summary>
    public string Serialize() => Folder ?? $"tags:{(Match == TagMatch.Any ? "any" : "all")}:{string.Join(",", TagIds)}";

    public static Location? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s.StartsWith("tags:"))
        {
            var parts = s.Split(':');
            var ids = parts.Length > 2 && parts[2].Length > 0
                ? parts[2].Split(',').Select(p => long.TryParse(p, out var v) ? v : -1).Where(v => v >= 0).ToArray()
                : [];
            return ids.Length == 0 ? null : new Location(null, ids, parts.ElementAtOrDefault(1) == "any" ? TagMatch.Any : TagMatch.All);
        }
        return ForFolder(s);
    }

    private static string Trim(string p) => p.Length > 1 ? p.TrimEnd('/', OperatingSystem.IsWindows() ? '\\' : '/') : p;

    public bool Equals(Location? o) =>
        o != null && Match == o.Match && TagIds.SequenceEqual(o.TagIds) &&
        (Folder == null ? o.Folder == null : o.Folder != null && string.Equals(Trim(Folder), Trim(o.Folder), FileIdentity.PathComparison));

    public override bool Equals(object? obj) => Equals(obj as Location);
    public override int GetHashCode() => HashCode.Combine(Folder == null ? 0 : FileIdentity.PathComparer.GetHashCode(Trim(Folder)), Match, TagIds.Length);
    public static bool operator ==(Location? a, Location? b) => a?.Equals(b) ?? b is null;
    public static bool operator !=(Location? a, Location? b) => !(a == b);
}
