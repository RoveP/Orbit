using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Makes values travel with copies, as the WPF app's TagCarry does. Values are stored per file id, and a copy (or a move to
/// another volume) is a new file, so without this it would arrive untagged. Uses <see cref="TagStore.TagsUnder"/> and
/// <see cref="TagStore.AddTags"/>: the source's own values and those of everything tagged inside a copied folder.
/// </summary>
public static class TagCarry
{
    /// <summary>The values on each source and on everything tagged inside it, keyed on the source path.</summary>
    public sealed class Snapshot
    {
        internal readonly Dictionary<string, List<(string Rel, long[] Ids)>> BySource = new(FileIdentity.PathComparer);
        public bool IsEmpty => BySource.Count == 0;
    }

    private static string Key(string path) => TagStore.Normalize(path);

    public static Snapshot Capture(IEnumerable<string> sources)
    {
        var s = new Snapshot();
        foreach (var src in sources)
        {
            try
            {
                if (App.Tags.TagsUnder(src) is { Count: > 0 } tags) s.BySource[Key(src)] = tags;
            }
            catch { /* a source we can't read: nothing to carry */ }
        }
        return s;
    }

    /// <summary>Gives each copy the values its source had (and the same for tagged items inside copied folders). Returns true if any were added.</summary>
    public static bool Apply(Snapshot snapshot, IEnumerable<(string Source, string Copy)> pairs)
    {
        if (snapshot.IsEmpty) return false;
        var work = new List<(string, IEnumerable<long>)>();
        foreach (var (source, copy) in pairs)
            if (snapshot.BySource.TryGetValue(Key(source), out var tags))
                foreach (var (rel, ids) in tags)
                    work.Add((rel.Length == 0 ? copy : Path.Combine(copy, rel), ids));
        return work.Count > 0 && App.Tags.AddTags(work) > 0;
    }

    // ---------- archives (the same format as the WPF app's, so values travel between them) ----------

    /// <summary>Name of the list of values stored inside archives that can't carry it in their comment (7z).</summary>
    public const string ManifestName = ".orbit-tags.json";
    /// <summary>A zip's comment starts with this when it holds Orbit's list of values.</summary>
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
    /// The values of what's being compressed, by path inside the archive ("Website/brief.docx"), with each value's name, color
    /// and icon (ids differ between computers). Null when nothing has any.
    /// </summary>
    public static string? BuildManifest(IReadOnlyList<string> paths)
    {
        var items = new List<ManifestItem>();
        var used = new Dictionary<long, Tag>();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p);
            foreach (var (rel, ids) in App.Tags.TagsUnder(p))
            {
                var names = new List<string>();
                foreach (var id in ids)
                    if (App.Tags.GetTag(id) is { } t) { used[id] = t; names.Add(t.FullName); }
                if (names.Count > 0) items.Add(new ManifestItem((rel.Length == 0 ? name : name + "/" + rel).Replace(Path.DirectorySeparatorChar, '/'), names));
            }
        }
        if (items.Count == 0) return null;
        return JsonSerializer.Serialize(new Manifest(1, used.Values.Select(t => new ManifestTag(t.FullName, t.Color, t.Icon)).ToList(), items), Json);
    }

    /// <summary>
    /// Gives what was extracted from an archive the values in its list. <paramref name="created"/>: each extracted top-level name
    /// and where it ended up. <paramref name="fromInner"/> and <paramref name="entries"/> are the same as for
    /// <see cref="Archives.Extract"/>: other items weren't extracted and are skipped. Missing values are created (same name, color
    /// and icon). Runs in the background; the caller refreshes the views.
    /// </summary>
    public static void ApplyManifest(string manifestJson, IReadOnlyDictionary<string, string> created, string fromInner, IReadOnlyCollection<string>? entries)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(manifestJson, Json); }
        catch (JsonException) { return; }
        if (m?.Items is not { Count: > 0 }) return;

        var prefix = fromInner.Length == 0 ? "" : fromInner + "/";
        var tagIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long IdOf(string name)
        {
            if (tagIds.TryGetValue(name, out var id)) return id;
            var info = m.Tags?.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            id = (App.Tags.FindTag(name) ?? App.Tags.CreateTag(name, info?.Color, info?.Icon ?? TagIcons.Default)).Id;
            return tagIds[name] = id;
        }

        // Names can differ in how accents are stored ("é" as one character or two): compare them in one form.
        var tops = created.ToDictionary(c => c.Key.Normalize(), c => c.Value);
        var work = new List<(string, IEnumerable<long>)>();
        foreach (var item in m.Items)
        {
            var inner = Archives.Normalize(item.Path).Normalize();
            if (item.Tags is not { Count: > 0 } || inner.Split('/').Contains("..")) continue;
            if (entries != null && !entries.Select(e => e.Normalize()).Any(e => inner == e || inner.StartsWith(e + "/", StringComparison.Ordinal))) continue;
            if (!inner.StartsWith(prefix.Normalize(), StringComparison.Ordinal)) continue;
            var rel = inner[prefix.Normalize().Length..].Split('/', 2);
            if (!tops.TryGetValue(rel[0], out var top)) continue;
            var target = rel.Length == 1 ? top : Path.Combine(top, rel[1].Replace('/', Path.DirectorySeparatorChar));
            if (Path.Exists(target)) work.Add((target, item.Tags.Select(IdOf).ToList()));
        }
        if (work.Count > 0) App.Tags.AddTags(work);
    }
}
