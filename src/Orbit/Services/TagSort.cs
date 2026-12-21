namespace Orbit.Services;

/// <summary>
/// The order tags appear in everywhere: the order you arranged them in the sidebar (drag to reorder), then by name for
/// tags that haven't been placed. Item rows, the preview pane and the Home page follow it, so a tag sits in the same place
/// in every list.
/// </summary>
public static class TagSort
{
    // Rebuilt when the saved order list is replaced (MoveTag sets a new list). One field, so background threads that
    // list folders always see a list and its ranks together.
    private sealed record Ranks(List<long> Order, Dictionary<long, int> ById);
    private static Ranks? _ranks;

    private static int Rank(long id)
    {
        var order = App.Settings.TagOrder;
        var ranks = _ranks;
        if (ranks == null || !ReferenceEquals(ranks.Order, order))
        {
            var byId = new Dictionary<long, int>(order.Count);
            for (var i = 0; i < order.Count; i++) byId.TryAdd(order[i], i);
            _ranks = ranks = new Ranks(order, byId);
        }
        return ranks.ById.TryGetValue(id, out var r) ? r : int.MaxValue;
    }

    public static int Compare(long idA, string nameA, long idB, string nameB)
    {
        var c = Rank(idA).CompareTo(Rank(idB));
        return c != 0 ? c : string.Compare(nameA, nameB, StringComparison.CurrentCultureIgnoreCase);
    }

    public static IOrderedEnumerable<T> Sorted<T>(IEnumerable<T> tags, Func<T, long> id, Func<T, string> name) =>
        tags.OrderBy(t => Rank(id(t))).ThenBy(name, StringComparer.CurrentCultureIgnoreCase);
}
