using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.Services;

/// <summary>
/// Makes tags travel with copies. Tags are stored per file id, and a copy (or a move to another drive, or a file extracted
/// from an archive) is a new file, so without this it would arrive untagged.
/// </summary>
public static class TagCarry
{
    /// <summary>The tags on each source and everything tagged inside it, keyed on the source path.</summary>
    public sealed class Snapshot
    {
        internal readonly Dictionary<string, List<(string Rel, long[] Ids)>> BySource = new(StringComparer.OrdinalIgnoreCase);
        public bool IsEmpty => BySource.Count == 0;
    }

    public static Snapshot Capture(IEnumerable<string> sources)
    {
        var s = new Snapshot();
        foreach (var src in sources)
        {
            var key = src.TrimEnd('\\');
            try
            {
                if (App.Tags.TagsUnder(key) is { Count: > 0 } tags) s.BySource[key] = tags;
            }
            catch { /* a source we can't read: nothing to carry */ }
        }
        return s;
    }

    /// <summary>Gives each copy the tags its source had (and the same for tagged items inside copied folders).</summary>
    public static void Apply(Snapshot snapshot, IEnumerable<(string Source, string Copy)> pairs)
    {
        if (snapshot.IsEmpty) return;
        var work = new List<(string, IEnumerable<long>)>();
        foreach (var (source, copy) in pairs)
            if (snapshot.BySource.TryGetValue(source.TrimEnd('\\'), out var tags))
                foreach (var (rel, ids) in tags)
                    work.Add((rel.Length == 0 ? copy : Path.Combine(copy, rel), ids));
        if (work.Count > 0 && App.Tags.AddTags(work) > 0) AppEvents.RaiseTagsChanged();
    }

    /// <summary>
    /// Pairs copied sources with what the copy created in the destination. Windows names a copy into the same folder
    /// "name - Copy.ext" or "name (2).ext", so a created item belongs to the source whose name it starts with.
    /// </summary>
    public static List<(string Source, string Copy)> MatchCopies(IReadOnlyList<string> sources, IReadOnlyList<string> created)
    {
        var pairs = new List<(string, string)>();
        var left = created.ToList();
        // Exact names first, then the longest matching stem, so "a.txt" doesn't claim "ab - Copy.txt".
        foreach (var src in sources)
        {
            var name = Path.GetFileName(src.TrimEnd('\\'));
            var exact = left.FirstOrDefault(c => Path.GetFileName(c).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) { pairs.Add((src, exact)); left.Remove(exact); }
        }
        foreach (var src in sources.OrderByDescending(s => Path.GetFileName(s.TrimEnd('\\')).Length))
        {
            if (pairs.Any(p => p.Item1 == src)) continue;
            var isDir = Directory.Exists(src);
            var name = Path.GetFileName(src.TrimEnd('\\'));
            var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            var ext = isDir ? "" : Path.GetExtension(name);
            var match = left.FirstOrDefault(c =>
            {
                var cn = Path.GetFileName(c);
                return Directory.Exists(c) == isDir && cn.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                       && cn.EndsWith(ext, StringComparison.OrdinalIgnoreCase);
            });
            if (match != null) { pairs.Add((src, match)); left.Remove(match); }
        }
        return pairs;
    }

    // ---------- archives ----------

    /// <summary>Name of the tag list stored inside archives that can't carry it in their comment (7z).</summary>
    public const string ManifestName = ".orbit-tags.json";
    /// <summary>A zip's comment starts with this when it holds Orbit's tag list.</summary>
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
    /// The tags of what's being compressed, by path inside the archive ("Website/brief.docx"), with each tag's name, color and
    /// icon (tag ids differ between computers). Null when nothing is tagged.
    /// </summary>
    public static string? BuildManifest(IReadOnlyList<string> paths)
    {
        var items = new List<ManifestItem>();
        var used = new Dictionary<long, Core.Tag>();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p.TrimEnd('\\'));
            foreach (var (rel, ids) in App.Tags.TagsUnder(p))
            {
                var names = new List<string>();
                foreach (var id in ids)
                    if (App.Tags.GetTag(id) is { } t) { used[id] = t; names.Add(t.FullName); }
                if (names.Count > 0)
                    items.Add(new ManifestItem((rel.Length == 0 ? name : name + "/" + rel).Replace('\\', '/'), names));
            }
        }
        if (items.Count == 0) return null;
        var tags = used.Values.Select(t => new ManifestTag(t.FullName, t.Color, t.Icon)).ToList();
        return JsonSerializer.Serialize(new Manifest(1, tags, items), Json);
    }

    /// <summary>
    /// Tags what was extracted from an archive, using its tag list. <paramref name="fromInner"/> and <paramref name="entries"/>
    /// are the same as for <see cref="Archives.Extract"/>: items outside them weren't extracted and are skipped. Missing tags
    /// are created (same name, color and icon). Returns how many items got tags.
    /// </summary>
    public static int ApplyManifest(string manifestJson, string destDir, string fromInner, IReadOnlyCollection<string>? entries)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(manifestJson, Json); }
        catch (JsonException) { return 0; }
        if (m?.Items is not { Count: > 0 }) return 0;

        var prefix = fromInner.Length == 0 ? "" : fromInner.TrimEnd('\\') + "\\";
        var tagIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long IdOf(string name)
        {
            if (tagIds.TryGetValue(name, out var id)) return id;
            var info = m.Tags?.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            id = (App.Tags.FindTag(name) ?? App.Tags.CreateTag(name, info?.Color, info?.Icon ?? TagIcons.Default)).Id;
            return tagIds[name] = id;
        }

        var work = new List<(string, IEnumerable<long>)>();
        foreach (var item in m.Items)
        {
            var inner = Archives.Normalize(item.Path);
            if (entries != null && !entries.Any(e => inner.Equals(e, StringComparison.OrdinalIgnoreCase) || inner.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!inner.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(destDir, inner[prefix.Length..]);
            if (!Path.Exists(target) || item.Tags is not { Count: > 0 }) continue;
            work.Add((target, item.Tags.Select(IdOf).ToList()));
        }
        if (work.Count == 0) return 0;
        App.Tags.AddTags(work);
        AppEvents.RaiseTagsChanged();
        return work.Count;
    }
}
