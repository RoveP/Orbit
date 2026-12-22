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
}
