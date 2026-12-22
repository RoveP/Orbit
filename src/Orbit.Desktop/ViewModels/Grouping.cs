using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>Group names and their order, like Explorer's "Group by".</summary>
public static class Grouping
{
    public static string Label(GroupBy g) => g switch
    {
        GroupBy.None => "None",
        GroupBy.Modified => "Date modified",
        GroupBy.Tags => "Attribute values",
        _ => g.ToString(),
    };

    /// <summary>
    /// The groups an item goes in at one level, with their order. Usually one; by attribute (or attribute values) one per
    /// value it has, so a file that is Red and Blue shows under both.
    /// </summary>
    public static List<(int Order, string Name, long? ValueId)> KeysOf(ItemRow i, GroupBy g, long? attribute, TagStore store, TagOrder order) => g switch
    {
        GroupBy.Attribute => ByAttribute(i, attribute, store, order),
        GroupBy.Tags => i.Chips.Count == 0 ? [(int.MaxValue, "No attributes", null)] : i.Chips.Select(c => (Rank(store, order, c.Id), c.FullName, (long?)c.Id)).ToList(),
        GroupBy.Name => [ByName(i.Name)],
        GroupBy.Type => [(i.IsDirectory ? 0 : 1, i.Kind, null)],
        GroupBy.Modified => [ByDate(i.Entry.Modified)],
        GroupBy.Size => [BySize(i)],
        GroupBy.Location => [(0, i.Location, null)],
        _ => [(0, "", null)],
    };

    /// <summary>A value's place: its attribute's place, then its own (values of one attribute stay together).</summary>
    private static int Rank(TagStore store, TagOrder order, long id)
    {
        var t = store.GetTag(id);
        var a = t?.AttributeId is { } aid ? Math.Min(order.AttributeRank(aid), 9_999) : 9_999;
        return a * 100_000 + Math.Min(order.ValueRank(id), 99_999);
    }

    private static List<(int, string, long?)> ByAttribute(ItemRow i, long? attribute, TagStore store, TagOrder order)
    {
        var attr = attribute is { } a ? store.GetAttribute(a) : null;
        if (attr == null) return [(int.MaxValue, "No attribute", null)];
        var values = i.Chips.Where(c => store.GetTag(c.Id)?.AttributeId == attr.Id).Select(c => (Rank(store, order, c.Id), c.Name, (long?)c.Id)).ToList();
        return values.Count == 0 ? [(int.MaxValue, "No " + attr.Name, null)] : values;
    }

    private static (int, string, long?) ByName(string name)
    {
        var c = name.Length > 0 ? char.ToUpperInvariant(name[0]) : ' ';
        if (char.IsDigit(c)) return (0, "0–9", null);
        if (char.IsLetter(c)) return (1, c.ToString(), null);
        return (2, "#", null);
    }

    private static (int, string, long?) ByDate(DateTime t)
    {
        if (t == DateTime.MinValue || t == default) return (99, "Unknown", null);
        var today = DateTime.Today;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (t >= today.AddDays(1)) return (0, "In the future", null);
        if (t >= today) return (1, "Today", null);
        if (t >= today.AddDays(-1)) return (2, "Yesterday", null);
        if (t >= weekStart) return (3, "Earlier this week", null);
        if (t >= weekStart.AddDays(-7)) return (4, "Last week", null);
        if (t >= monthStart) return (5, "Earlier this month", null);
        if (t >= monthStart.AddMonths(-1)) return (6, "Last month", null);
        if (t.Year == today.Year) return (7, "Earlier this year", null);
        if (t.Year == today.Year - 1) return (8, "Last year", null);
        return (9, "A long time ago", null);
    }

    private static (int, string, long?) BySize(ItemRow i)
    {
        if (i.IsDirectory) return (0, "Folders", null);
        return i.Entry.Size switch
        {
            < 0 => (9, "Unknown", null),
            0 => (1, "Empty", null),
            < 16 * 1024 => (2, "Tiny (0–16 KB)", null),
            < 1024 * 1024 => (3, "Small (16 KB–1 MB)", null),
            < 128L * 1024 * 1024 => (4, "Medium (1–128 MB)", null),
            < 1024L * 1024 * 1024 => (5, "Large (128 MB–1 GB)", null),
            < 4L * 1024 * 1024 * 1024 => (6, "Huge (1–4 GB)", null),
            _ => (7, "Gigantic (over 4 GB)", null),
        };
    }
}
