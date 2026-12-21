using Orbit.Core;

namespace Orbit.ViewModels;

/// <summary>What a tab shows: a folder, a tag selection, a search, or This PC.</summary>
public abstract record Location
{
    public abstract string Serialize();

    public static Location Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s) || s == "start:") return new StartLocation();
        if (s == "home:") return new HomeLocation();
        if (s == "recyclebin:") return new RecycleBinLocation();
        if (s.StartsWith("tags:"))
        {
            // tags:<all|any>:<include ids>:<exclude ids>
            var parts = s.Split(':');
            long[] Ids(int i) => parts.Length > i && parts[i].Length > 0 ? parts[i].Split(',').Select(long.Parse).ToArray() : [];
            return new TagLocation(Ids(2), parts.ElementAtOrDefault(1) == "any" ? TagMatch.Any : TagMatch.All, Ids(3));
        }
        if (s.StartsWith("search:")) return new SearchLocation(s[7..]);
        if (s.StartsWith("archive:"))
        {
            var bar = s.IndexOf('|');
            return bar < 0 ? new ArchiveLocation(s[8..], "") : new ArchiveLocation(s[8..bar], s[(bar + 1)..]);
        }
        return new FolderLocation(s);
    }
}

/// <summary>The Home page: pinned and cloud folders, tags, recent files, drives.</summary>
public sealed record StartLocation : Location
{
    public override string Serialize() => "start:";
}

/// <summary>This PC: the drives.</summary>
public sealed record HomeLocation : Location
{
    public override string Serialize() => "home:";
}

public sealed record FolderLocation(string Path) : Location
{
    public override string Serialize() => Path;
    public bool Equals(FolderLocation? other) => other != null && string.Equals(Path.TrimEnd('\\'), other.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Path.TrimEnd('\\'));
}

public sealed record TagLocation(long[] Include, TagMatch Match, long[] Exclude) : Location
{
    public override string Serialize() =>
        $"tags:{(Match == TagMatch.Any ? "any" : "all")}:{string.Join(",", Include)}:{string.Join(",", Exclude)}";
    public bool Equals(TagLocation? o) => o != null && Match == o.Match && Include.SequenceEqual(o.Include) && Exclude.SequenceEqual(o.Exclude);
    public override int GetHashCode() => HashCode.Combine(Match, Include.Length, Exclude.Length);
}

/// <summary>Inside an archive (zip, 7z, rar…): <see cref="Inner"/> is the folder inside it, "" for its root.</summary>
public sealed record ArchiveLocation(string Archive, string Inner) : Location
{
    public override string Serialize() => $"archive:{Archive}|{Inner}";
    public bool Equals(ArchiveLocation? o) => o != null && string.Equals(Archive, o.Archive, StringComparison.OrdinalIgnoreCase) && string.Equals(Inner, o.Inner, StringComparison.OrdinalIgnoreCase);
    public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Archive), StringComparer.OrdinalIgnoreCase.GetHashCode(Inner));

    /// <summary>Path inside the archive of an item shown here (items carry the archive path, a backslash, then the inner path).</summary>
    public string InnerOf(string itemPath) => itemPath.Length > Archive.Length + 1 ? itemPath[(Archive.Length + 1)..] : "";
}

public sealed record SearchLocation(string Query) : Location
{
    public override string Serialize() => "search:" + Query;
}

/// <summary>The Recycle Bin: what you deleted, where from and when, to restore or delete for good.</summary>
public sealed record RecycleBinLocation : Location
{
    public override string Serialize() => "recyclebin:";
}