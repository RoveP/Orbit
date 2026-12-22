using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;

namespace Orbit.ViewModels;

/// <summary>Group names and their order, like Explorer's "Group by".</summary>
public static class Grouping
{
    public static string Label(GroupBy g) => g switch
    {
        GroupBy.None => "(None)",
        GroupBy.Modified => "Date modified",
        GroupBy.Tags => "Attribute values",
        _ => g.ToString(),
    };

    /// <summary>
    /// The groups an item goes in at one level. Usually one; by attribute (or attribute values) one per value it has,
    /// so a file that is Red and Blue shows under both.
    /// </summary>
    public static List<(int Order, string Name)> KeysOf(ItemViewModel i, GroupBy g, long? attribute = null) => g switch
    {
        GroupBy.Attribute => ByAttribute(i, attribute),
        GroupBy.Tags => i.Tags.Count == 0 ? [(int.MaxValue, "No attributes")] : i.Tags.Select((t, n) => (Rank(t.Id), t.FullName)).ToList(),
        GroupBy.Name => [ByName(i.Name)],
        GroupBy.Type => [(i.IsDirectory ? 0 : 1, i.TypeName)],
        GroupBy.Modified => [ByDate(i.Modified)],
        GroupBy.Size => [BySize(i)],
        GroupBy.Location => [(0, i.Location)],
        _ => [(0, "")],
    };

    /// <summary>Where a value is in the sidebar order (groups of values follow it).</summary>
    private static int Rank(long tagId)
    {
        var order = App.Settings?.TagOrder;
        var i = order?.IndexOf(tagId) ?? -1;
        return i < 0 ? 1_000_000 : i;
    }

    /// <summary>Each of the item's values of the attribute (in sidebar order), or "No Team".</summary>
    private static List<(int, string)> ByAttribute(ItemViewModel i, long? attribute)
    {
        var attr = attribute is { } a ? App.Tags.GetAttribute(a) : null;
        if (attr == null) return [(int.MaxValue, "No attribute")];
        var values = i.Tags.Where(c => c.AttributeId == attr.Id).Select(c => (Rank(c.Id), c.Name)).ToList();
        return values.Count == 0 ? [(int.MaxValue, "No " + attr.Name)] : values;
    }

    private static (int, string) ByName(string name)
    {
        var c = name.Length > 0 ? char.ToUpperInvariant(name[0]) : ' ';
        if (char.IsDigit(c)) return (0, "0–9");
        if (char.IsLetter(c)) return (1, c.ToString());
        return (2, "#");
    }

    private static (int, string) ByDate(DateTime t)
    {
        if (t == DateTime.MinValue) return (99, "Unknown");
        var today = DateTime.Today;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (t >= today.AddDays(1)) return (0, "In the future");
        if (t >= today) return (1, "Today");
        if (t >= today.AddDays(-1)) return (2, "Yesterday");
        if (t >= weekStart) return (3, "Earlier this week");
        if (t >= weekStart.AddDays(-7)) return (4, "Last week");
        if (t >= monthStart) return (5, "Earlier this month");
        if (t >= monthStart.AddMonths(-1)) return (6, "Last month");
        if (t.Year == today.Year) return (7, "Earlier this year");
        if (t.Year == today.Year - 1) return (8, "Last year");
        return (9, "A long time ago");
    }

    private static (int, string) BySize(ItemViewModel i)
    {
        if (i.IsDirectory) return (0, "Folders");
        var s = i.Size;
        return s switch
        {
            < 0 => (9, "Unknown"),
            0 => (1, "Empty"),
            < 16 * 1024 => (2, "Tiny (0–16 KB)"),
            < 1024 * 1024 => (3, "Small (16 KB–1 MB)"),
            < 128L * 1024 * 1024 => (4, "Medium (1–128 MB)"),
            < 1024L * 1024 * 1024 => (5, "Large (128 MB–1 GB)"),
            < 4L * 1024 * 1024 * 1024 => (6, "Huge (1–4 GB)"),
            _ => (7, "Gigantic (over 4 GB)"),
        };
    }
}

/// <summary>
/// One level of grouping in a list: the item's <see cref="ItemViewModel.GroupKeys"/> at that level. Several names put the
/// item in several groups. Groups are ordered by <paramref name="rank"/> (sidebar order for values, "No …" last).
/// </summary>
public sealed class LevelGroup : GroupDescription
{
    private readonly int _level;

    public LevelGroup(int level, Func<int, string, int> rank)
    {
        _level = level;
        CustomSort = new GroupOrder(level, rank);
    }

    public override object GroupNameFromItem(object item, int level, CultureInfo culture)
    {
        if (item is not ItemViewModel i || i.GroupKeys.Length <= _level || i.GroupKeys[_level].Length == 0) return "";
        var names = i.GroupKeys[_level];
        return names.Length == 1 ? names[0] : names; // an array is a collection: one group per name
    }

    private sealed class GroupOrder(int level, Func<int, string, int> rank) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (x as CollectionViewGroup)?.Name as string ?? "";
            var b = (y as CollectionViewGroup)?.Name as string ?? "";
            var c = rank(level, a).CompareTo(rank(level, b));
            return c != 0 ? c : string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }
    }
}
