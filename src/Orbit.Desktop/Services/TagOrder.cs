using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// The order attributes and values appear in everywhere (sidebar, chips, menus, Home): the order they were dragged into
/// in the sidebar (TagOrder and AttributeOrder in the settings), then by name.
/// </summary>
public sealed class TagOrder(AppSettings settings)
{
    private sealed record Ranks(List<long> Order, Dictionary<long, int> ById);
    private Ranks? _tags, _attributes;

    private static int Rank(ref Ranks? cache, List<long> order, long id)
    {
        var r = cache;
        if (r == null || !ReferenceEquals(r.Order, order) || r.ById.Count != order.Count)
        {
            var byId = new Dictionary<long, int>(order.Count);
            for (var i = 0; i < order.Count; i++) byId.TryAdd(order[i], i);
            cache = r = new Ranks(order, byId);
        }
        return r.ById.TryGetValue(id, out var v) ? v : int.MaxValue;
    }

    public int AttributeRank(long id) => Rank(ref _attributes, settings.AttributeOrder, id);
    public int ValueRank(long id) => Rank(ref _tags, settings.TagOrder, id);

    public IEnumerable<TagAttribute> Sort(IEnumerable<TagAttribute> attributes) =>
        attributes.OrderBy(a => AttributeRank(a.Id)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

    public IEnumerable<Tag> Sort(IEnumerable<Tag> values) =>
        values.OrderBy(t => t.AttributeId is { } a ? AttributeRank(a) : int.MaxValue)
            .ThenBy(t => t.AttributeName ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => ValueRank(t.Id))
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Moves an attribute to a place in the order (drag in the sidebar). <paramref name="all"/>: every attribute, in the order shown now.</summary>
    public void MoveAttribute(IReadOnlyList<long> all, long id, int index)
    {
        var list = all.Where(x => x != id).ToList();
        list.Insert(Math.Clamp(index, 0, list.Count), id);
        settings.AttributeOrder = list;
        settings.Save();
    }

    /// <summary>Moves a value within its attribute. <paramref name="siblings"/>: its attribute's values, in the order shown now.</summary>
    public void MoveValue(IReadOnlyList<long> siblings, long id, int index)
    {
        var list = siblings.Where(x => x != id).ToList();
        list.Insert(Math.Clamp(index, 0, list.Count), id);
        var rest = settings.TagOrder.Where(x => !list.Contains(x)).ToList();
        settings.TagOrder = [.. rest, .. list];
        settings.Save();
    }
}
