using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>Columns to sort by. Attribute is the column of one attribute (<see cref="TabViewModel.SortAttribute"/>).</summary>
public enum SortColumn { Name, Tags, Modified, Type, Size, Location, Attribute }
/// <summary>How a list is grouped. Attribute groups by the values of one or more attributes, one inside the other (<see cref="TabViewModel.GroupAttributes"/>).</summary>
public enum GroupBy { None, Name, Type, Modified, Size, Tags, Location, Attribute }

/// <summary>One group on one level: its place, name, and for an attribute's value its icon and color. <paramref name="IsBottom"/>: the items are directly in it.</summary>
public sealed record GroupKey(int Order, string Name, string? Icon = null, IBrush? Brush = null, bool IsBottom = true)
{
    public bool HasIcon => Icon != null;
    public bool IsOuter => !IsBottom;

    // The same group wherever its icon and brush come from.
    public bool Equals(GroupKey? o) => o is not null && o.Order == Order && o.Name == Name;
    public override int GetHashCode() => HashCode.Combine(Order, Name);
}

/// <summary>Group names and their order, as in the WPF app's "Group by".</summary>
public static class Grouping
{
    public static string Label(GroupBy g) => g switch
    {
        GroupBy.None => "(None)",
        GroupBy.Modified => "Date modified",
        GroupBy.Type => "Type",
        GroupBy.Tags => "Attribute values",
        _ => g.ToString(),
    };

    public static string Label(SortColumn c) => c switch
    {
        SortColumn.Modified => "Date modified",
        SortColumn.Type => "Type",
        SortColumn.Location => "Location",
        SortColumn.Tags => "Attributes",
        _ => c.ToString(),
    };

    /// <summary>
    /// The groups an item is in on one level: usually one, but an item with several values of an attribute is in the group of each.
    /// </summary>
    public static IReadOnlyList<GroupKey> KeysOf(ItemViewModel i, GroupBy g, long? attribute = null)
    {
        static GroupKey Plain((int Order, string Name) k) => new(k.Order, k.Name);
        switch (g)
        {
            case GroupBy.Attribute:
                if (attribute is not { } a || App.Tags.GetAttribute(a) is not { } attr) return [new(int.MaxValue, "No attribute")];
                var values = i.Tags.Where(c => c.AttributeId == a).Select(c => new GroupKey(TagCatalog.RankOf(c.Id), c.Name, c.Icon, c.Brush)).ToList();
                return values.Count > 0 ? values : [new(int.MaxValue, "No " + attr.Name)];
            case GroupBy.Tags:
                return i.Tags.Count == 0 ? [new(int.MaxValue, "No attributes")] : i.Tags.Select(c => new GroupKey(TagCatalog.RankOf(c.Id), c.FullName, c.Icon, c.Brush)).ToList();
            case GroupBy.Name: return [Plain(ByName(i.Name))];
            case GroupBy.Type: return [new(i.IsDirectory ? 0 : 1, i.Kind)];
            case GroupBy.Modified: return [Plain(ByDate(i.Modified))];
            case GroupBy.Size: return [Plain(BySize(i))];
            case GroupBy.Location: return [new(0, i.Location)];
            default: return [new(0, "")];
        }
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
        if (i.IsDirectory && i.Size < 0) return (0, "Folders");
        return i.Size switch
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

/// <summary>"file2" before "file10", like Finder and Explorer. Digit runs compare as numbers, the rest ignoring case.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = a.SequenceCompareTo(b);
                if (c != 0) return c;
            }
            else
            {
                int si = i, sj = j;
                while (i < x.Length && !char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && !char.IsAsciiDigit(y[j])) j++;
                var c = string.Compare(x.Substring(si, i - si), y.Substring(sj, j - sj), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
