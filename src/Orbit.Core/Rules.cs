using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orbit.Core;

/// <summary>What a rule looks at: files, folders or both.</summary>
public enum RuleTarget { Both, Files, Folders }

/// <summary>
/// An automatic rule: what arrives in <see cref="Folder"/> (and its subfolders, with <see cref="Subfolders"/>) gets
/// <see cref="Values"/> (value ids). Optional filters narrow it: file extensions ("md", "txt"), a name (a word it contains,
/// or a pattern with * and ?), only files or only folders. Rules add values; they never take any away. Stored in the tag
/// database, so Orbit and orbitx share them; Orbit does the watching.
/// </summary>
public sealed record RuleDef(string Id, string Folder, bool Subfolders, long[] Values, string[]? Extensions = null,
    string? NamePattern = null, RuleTarget Target = RuleTarget.Both, bool Enabled = true)
{
    internal string ToJson() => JsonSerializer.Serialize(this);
    internal static RuleDef? FromJson(string json) { try { return JsonSerializer.Deserialize<RuleDef>(json); } catch { return null; } }

    /// <summary>A folder as rules keep it: full path, no trailing separator (but "C:\" for a drive, "/" for the root).</summary>
    public static string CleanFolder(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim().Trim('"')));

    private static string Trim(string path) => path.TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>Whether the rule covers items directly in this folder (its own folder, or under it with subfolders).</summary>
    public bool Covers(string folder)
    {
        var root = Trim(Folder);
        var f = Trim(folder);
        if (f.Equals(root, FileIdentity.PathComparison)) return true;
        return Subfolders && f.StartsWith(root + Path.DirectorySeparatorChar, FileIdentity.PathComparison);
    }

    /// <summary>Whether the rule takes this item (its folder, kind, extension and name).</summary>
    public bool Matches(string path, bool isDirectory)
    {
        if (Path.GetDirectoryName(Trim(path)) is not { } dir || !Covers(dir)) return false;
        if (Target == RuleTarget.Files && isDirectory || Target == RuleTarget.Folders && !isDirectory) return false;
        var name = Path.GetFileName(Trim(path));
        if (Extensions is { Length: > 0 } exts)
        {
            if (isDirectory) return false;
            var ext = Path.GetExtension(name).TrimStart('.');
            if (!exts.Any(e => e.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase))) return false;
        }
        if (NamePattern is { Length: > 0 } pattern && !Wildcard(pattern, name)) return false;
        // Downloads in progress and Office's lock files aren't the real thing.
        if (!isDirectory && (name.StartsWith("~$") || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            return false;
        // Finder's own files, and Safari's downloads in progress (a "file.pdf.download" folder).
        if (OperatingSystem.IsMacOS() && (name is ".DS_Store" or ".localized" || isDirectory && name.EndsWith(".download", StringComparison.OrdinalIgnoreCase)))
            return false;
        return true;
    }

    /// <summary>* and ? wildcards, case ignored; a pattern without either matches names containing it.</summary>
    public static bool Wildcard(string pattern, string name)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?')) return name.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        var re = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(name, re, RegexOptions.IgnoreCase);
    }

    /// <summary>What the rule would take among what's already in its folder (capped, so a rule on C:\ doesn't scan forever).</summary>
    public List<string> Existing(int max = 20000)
    {
        var list = new List<string>();
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = Subfolders, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
            foreach (var p in Directory.EnumerateFileSystemEntries(Folder, "*", opts))
            {
                if (TagStore.IsInRecycleBin(p)) continue;
                if (Matches(p, Directory.Exists(p))) list.Add(p);
                if (list.Count >= max) break;
            }
        }
        catch { /* folder gone or unreadable */ }
        return list;
    }

    /// <summary>"Everything placed in Downloads or its subfolders, ending .pdf, named *invoice*, gets Team: Red".</summary>
    public string Describe(Func<long, string?> valueName)
    {
        var files = Target == RuleTarget.Files || Target == RuleTarget.Both && Extensions is { Length: > 0 };
        var what = Target == RuleTarget.Folders ? "Folders" : files ? "Files" : "Everything";
        var folderName = Path.GetFileName(Trim(Folder)) is { Length: > 0 } n ? n : Folder;
        var parts = new List<string> { $"{what} placed in {folderName}{(Subfolders ? " or its subfolders" : "")}" };
        if (Extensions is { Length: > 0 } exts) parts.Add("ending " + string.Join(" or ", exts.Select(e => "." + e.TrimStart('.'))));
        if (NamePattern is { Length: > 0 } p) parts.Add($"named {p}");
        var names = Values.Select(valueName).OfType<string>().ToList();
        return string.Join(", ", parts) + (parts.Count > 1 ? "," : "") + (what == "Everything" ? " gets " : " get ") + (names.Count > 0 ? string.Join(", ", names) : "(no values: they were deleted)");
    }
}
