using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core;

namespace Orbit.Desktop.Services.Archives;

/// <summary>
/// The values of what's in an archive, stored in the archive so extracting brings them back (an extracted file is a new
/// file, so without this it would arrive untagged). The same format as the WPF app's TagCarry, so archives made by either
/// app work in the other: JSON with values by full name ("Team: Red", since ids differ between computers), in a zip's
/// comment after <see cref="CommentPrefix"/>, or as a hidden <see cref="ManifestName"/> entry (7z has no comment).
/// </summary>
internal static class ArchiveTags
{
    public const string ManifestName = ".orbit-tags.json";
    public const string CommentPrefix = "orbit-tags:";

    private sealed record ManifestTag(string Name, string Color, string Icon);
    private sealed record ManifestItem(string Path, List<string> Tags);
    private sealed record Manifest(int Version, List<ManifestTag> Tags, List<ManifestItem> Items);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The values of <paramref name="paths"/> and of tagged items inside them, by path inside the archive
    /// ("Website/brief.docx"). Null when nothing is tagged.
    /// </summary>
    public static string? Build(TagStore store, IReadOnlyList<string> paths)
    {
        var items = new List<ManifestItem>();
        var used = new Dictionary<long, Tag>();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(p));
            foreach (var (rel, ids) in store.TagsUnder(p))
            {
                var names = new List<string>();
                foreach (var id in ids)
                    if (store.GetTag(id) is { } t) { used[id] = t; names.Add(t.FullName); }
                if (names.Count > 0)
                    items.Add(new ManifestItem(rel.Length == 0 ? name : name + "/" + rel.Replace(Path.DirectorySeparatorChar, '/'), names));
            }
        }
        if (items.Count == 0) return null;
        var tags = used.Values.Select(t => new ManifestTag(t.FullName, t.Color, t.Icon)).ToList();
        return JsonSerializer.Serialize(new Manifest(1, tags, items), Json);
    }

    /// <summary>
    /// Tags what was extracted. <paramref name="placed"/> pairs each extracted entry (its path inside the archive) with where it
    /// ended up; manifest items inside one of them get their values on the matching path. Values missing on this computer are
    /// created with the color and icon they had. Returns how many items got values.
    /// </summary>
    public static int Apply(TagStore store, string json, IReadOnlyList<(string Inner, string Target)> placed)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(json, Json); }
        catch (JsonException) { return 0; } // a damaged list: extracting matters more than the values
        if (m?.Items is not { Count: > 0 }) return 0;

        var ids = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long IdOf(string name)
        {
            if (ids.TryGetValue(name, out var id)) return id;
            var info = m.Tags?.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            id = (store.FindTag(name) ?? store.CreateTag(name, info?.Color, info?.Icon ?? TagIcons.Default)).Id;
            return ids[name] = id;
        }

        var work = new List<(string, IEnumerable<long>)>();
        foreach (var item in m.Items)
        {
            // A list that points outside what was extracted ("../x") would tag someone else's files.
            if (item.Tags is not { Count: > 0 } || item.Path is null || ArchiveService.IsUnsafe(item.Path)) continue;
            var inner = ArchiveService.Normalize(item.Path);
            foreach (var (from, to) in placed)
            {
                string target;
                if (inner.Equals(from, StringComparison.OrdinalIgnoreCase)) target = to;
                else if (inner.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                    target = Path.Combine(to, inner[(from.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
                else continue;
                if (Path.Exists(target)) work.Add((target, item.Tags.Select(IdOf).ToList()));
                break;
            }
        }
        if (work.Count == 0) return 0;
        store.AddTags(work);
        return work.Count;
    }
}
