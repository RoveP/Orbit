using Orbit.Core;

namespace Orbit.Services;

/// <summary>
/// The order values appear in everywhere: by attribute, in the order you arranged them in the sidebar; within each, the
/// order you dragged them into, then by name for ones that haven't been placed.
/// Item rows, the preview pane and the Home page follow it, so a tag sits in the same place in every list.
/// </summary>
public static class TagSort
{
    // Rebuilt when a saved order list is replaced (moving sets a new list). One field, so background threads that
    // list folders always see a list and its ranks together.
    private sealed record Ranks(List<long> Order, Dictionary<long, int> ById);
    private static Ranks? _tagRanks, _attrRanks;

    private static int Rank(ref Ranks? cache, List<long> order, long id)
    {
        var ranks = cache;
        if (ranks == null || !ReferenceEquals(ranks.Order, order))
        {
            var byId = new Dictionary<long, int>(order.Count);
            for (var i = 0; i < order.Count; i++) byId.TryAdd(order[i], i);
            cache = ranks = new Ranks(order, byId);
        }
        return ranks.ById.TryGetValue(id, out var r) ? r : int.MaxValue;
    }

    private static int TagRank(long id) => Rank(ref _tagRanks, App.Settings.TagOrder, id);
    private static int AttributeRank(long id) => Rank(ref _attrRanks, App.Settings.AttributeOrder, id);

    /// <summary>Where a value's attribute goes: (0, attribute rank, attribute name).</summary>
    private static (int, int, string) Group(long tagId)
    {
        if (App.Tags.GetTag(tagId) is { AttributeId: { } a, AttributeName: var name }) return (0, AttributeRank(a), name ?? "");
        return (1, 0, "");
    }

    private static int CompareGroups((int, int, string) a, (int, int, string) b)
    {
        var c = a.Item1.CompareTo(b.Item1);
        if (c == 0) c = a.Item2.CompareTo(b.Item2);
        if (c == 0) c = string.Compare(a.Item3, b.Item3, StringComparison.CurrentCultureIgnoreCase);
        return c;
    }

    private sealed class GroupComparer : IComparer<(int, int, string)>
    {
        public static readonly GroupComparer Instance = new();
        public int Compare((int, int, string) x, (int, int, string) y) => CompareGroups(x, y);
    }

    public static int Compare(long idA, string nameA, long idB, string nameB)
    {
        var c = CompareGroups(Group(idA), Group(idB));
        if (c == 0) c = TagRank(idA).CompareTo(TagRank(idB));
        return c != 0 ? c : string.Compare(nameA, nameB, StringComparison.CurrentCultureIgnoreCase);
    }

    public static IOrderedEnumerable<T> Sorted<T>(IEnumerable<T> tags, Func<T, long> id, Func<T, string> name) =>
        tags.OrderBy(t => Group(id(t)), GroupComparer.Instance).ThenBy(t => TagRank(id(t))).ThenBy(name, StringComparer.CurrentCultureIgnoreCase);

    public static IOrderedEnumerable<TagAttribute> SortedAttributes(IEnumerable<TagAttribute> attributes) =>
        attributes.OrderBy(a => AttributeRank(a.Id)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
}
