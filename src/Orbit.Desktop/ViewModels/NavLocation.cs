using Orbit.Core;

namespace Orbit.Desktop.ViewModels;

/// <summary>What the file list shows: a folder, or the items with some values (a value, an attribute or an Orbit).</summary>
public abstract record NavLocation
{
    /// <summary>The location as Orbit stores it (the session, per-folder views); the same strings as the WPF app.</summary>
    public abstract string Serialize();

    /// <summary>
    /// Reads a stored location, including the pages ("start:", "welcome:", "home:") and searches. Unlike
    /// <see cref="Parse"/>, a folder that doesn't exist (yet) is still a folder: a tab shows why it can't open it.
    /// </summary>
    public static NavLocation? FromStored(string s, TagStore store) => s switch
    {
        "" or "start:" => new HomeNav(),
        "welcome:" => new WelcomeNav(),
        "home:" => new ComputerNav(),
        "recyclebin:" => new TrashNav(),
        _ when s.StartsWith("search:") => new SearchNav(s[7..]),
        _ when s.StartsWith("archive:") => s.IndexOf('|') is var bar and >= 0 ? new ArchiveNav(s[8..bar], s[(bar + 1)..]) : new ArchiveNav(s[8..], ""),
        _ when s.StartsWith("tags:") || s.StartsWith("orbit:") => Parse(s, store),
        _ when Path.IsPathFullyQualified(s) => new FolderNav(s),
        _ => null,
    };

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
    public override string Serialize() => Path;
    public bool Equals(FolderNav? o) => o != null && string.Equals(Trim(Path), Trim(o.Path), StringComparison.OrdinalIgnoreCase);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Trim(Path));
    private static string Trim(string p) => p.Length > 1 ? p.TrimEnd('\\', '/') : p;
}

/// <summary>Items with each of <see cref="Values"/> and some value of each of <see cref="Attributes"/> (Any: one of them).</summary>
public sealed record TagNav(long[] Values, long[] Attributes, TagMatch Match, long[] Exclude, string? OrbitId = null) : NavLocation
{
    public override string Serialize() => OrbitId != null ? "orbit:" + OrbitId :
        $"tags:{(Match == TagMatch.Any ? "any" : "all")}:{string.Join(",", Values)}:{string.Join(",", Exclude)}"
        + (Attributes.Length > 0 ? ":" + string.Join(",", Attributes) : "");

    public IReadOnlyList<IReadOnlyCollection<long>> Groups(TagStore store) =>
        Values.Select(id => (IReadOnlyCollection<long>)[id])
            .Concat(Attributes.Select(a => (IReadOnlyCollection<long>)store.GetValues(a).Select(v => v.Id).ToList()))
            .ToList();

    public bool Equals(TagNav? o) => o != null && Match == o.Match && OrbitId == o.OrbitId && Values.SequenceEqual(o.Values)
                                     && Attributes.SequenceEqual(o.Attributes) && Exclude.SequenceEqual(o.Exclude);
    public override int GetHashCode() => HashCode.Combine(Match, OrbitId, Values.Length, Attributes.Length);
}

/// <summary>The Home page: quick access, values, Orbits, recent files, drives.</summary>
public sealed record HomeNav : NavLocation { public override string Serialize() => "start:"; }

/// <summary>A new tab: welcome to Orbit, what it's about and how to start.</summary>
public sealed record WelcomeNav : NavLocation { public override string Serialize() => "welcome:"; }

/// <summary>This computer: its drives and volumes.</summary>
public sealed record ComputerNav : NavLocation { public override string Serialize() => "home:"; }

/// <summary>The Recycle Bin (Windows) or the Trash (macOS).</summary>
public sealed record TrashNav : NavLocation { public override string Serialize() => "recyclebin:"; }

/// <summary>A search of the whole computer.</summary>
public sealed record SearchNav(string Query) : NavLocation { public override string Serialize() => "search:" + Query; }

/// <summary>Inside an archive: <see cref="Inner"/> is the folder in it ("" for its root, '/' between names).</summary>
public sealed record ArchiveNav(string Archive, string Inner) : NavLocation
{
    public override string Serialize() => $"archive:{Archive}|{Inner}";
    public bool Equals(ArchiveNav? o) => o != null && string.Equals(Archive, o.Archive, StringComparison.OrdinalIgnoreCase) && string.Equals(Inner, o.Inner, StringComparison.Ordinal);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Archive);
}
