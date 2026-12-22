using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Attributes and their values in sidebar order, shared by every window, and the one place that notices tag changes: our
/// own writes and writes by orbitx or another Orbit (polled). <see cref="Changed"/> then tells every window and tab to refresh.
/// The order is the same everywhere (sidebar, chips, menus, columns): attributes in the order you dragged them into, then
/// by name; within an attribute, values in the order you dragged them into, then by name. As in the WPF app's TagSort.
/// </summary>
public static class TagCatalog
{
    private static Dictionary<long, int> _rank = new();
    private static DispatcherTimer? _poll;

    /// <summary>Every value, in sidebar order (grouped by attribute).</summary>
    public static IReadOnlyList<Tag> Ordered { get; private set; } = [];
    /// <summary>Every attribute, in sidebar order.</summary>
    public static IReadOnlyList<TagAttribute> Attributes { get; private set; } = [];

    /// <summary>Raised on the UI thread after tags or tagged items changed.</summary>
    public static event Action? Changed;

    public static void Reload()
    {
        var s = App.Settings;
        if (!s.OrderImported)
        {
            // First run of the desktop app on a database the WPF app arranged: start with its order.
            var (tags, attrs, collapsed) = TagOrder.LoadFromWpf(App.Tags.DbPath);
            if (s.TagOrder.Count == 0) s.TagOrder = tags;
            if (s.AttributeOrder.Count == 0) s.AttributeOrder = attrs;
            if (s.CollapsedAttributes.Count == 0) s.CollapsedAttributes = collapsed;
            s.OrderImported = true;
        }
        int Rank(List<long> order, long id) { var i = order.IndexOf(id); return i < 0 ? int.MaxValue : i; }
        Attributes = App.Tags.GetAttributes()
            .OrderBy(a => Rank(s.AttributeOrder, a.Id)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var attrRank = Attributes.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);
        Ordered = App.Tags.GetTags()
            .OrderBy(t => t.AttributeId is { } a ? attrRank.GetValueOrDefault(a, int.MaxValue) : int.MaxValue)
            .ThenBy(t => Rank(s.TagOrder, t.Id))
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _rank = Ordered.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
    }

    /// <summary>A value's place in the sidebar order.</summary>
    public static int RankOf(long id) => _rank.GetValueOrDefault(id, 1_000_000);
    public static bool Exists(long id) => _rank.ContainsKey(id);
    public static bool AttributeExists(long id) => Attributes.Any(a => a.Id == id);

    public static IEnumerable<Tag> OrderedTags(IEnumerable<long> ids) =>
        ids.Select(App.Tags.GetTag).OfType<Tag>().OrderBy(t => _rank.GetValueOrDefault(t.Id, int.MaxValue));

    /// <summary>An attribute's values, in sidebar order.</summary>
    public static IEnumerable<Tag> ValuesOf(long attributeId) => Ordered.Where(t => t.AttributeId == attributeId);

    /// <summary>Moves value <paramref name="sourceId"/> to where <paramref name="targetId"/> is (both of the same attribute).</summary>
    public static void MoveTag(long sourceId, long targetId)
    {
        var ids = Ordered.Select(t => t.Id).ToList();
        var from = ids.IndexOf(sourceId);
        var to = ids.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        ids.RemoveAt(from);
        ids.Insert(to, sourceId);
        App.Settings.TagOrder = ids;
        App.Settings.Save();
        RaiseChanged();
    }

    public static void MoveAttribute(long sourceId, long targetId)
    {
        var ids = Attributes.Select(a => a.Id).ToList();
        var from = ids.IndexOf(sourceId);
        var to = ids.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        ids.RemoveAt(from);
        ids.Insert(to, sourceId);
        App.Settings.AttributeOrder = ids;
        App.Settings.Save();
        RaiseChanged();
    }

    public static void StartPolling()
    {
        App.Tags.CheckExternalChange();
        Reload();
        // A view that finds items trashed or restored stores their new paths: the counts in the sidebar change with them.
        App.Tags.PathsUpdated += () => Dispatcher.UIThread.Post(() =>
        {
            if (!Counts(App.Tags.GetTags()).SequenceEqual(Counts(Ordered))) RaiseChanged();
        });
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Poll());
        _poll.Start();
    }

    private static IEnumerable<(long, int)> Counts(IEnumerable<Tag> tags) => tags.Select(t => (t.Id, t.Count)).OrderBy(c => c.Id);

    /// <summary>Checks for changes by another process now (the timer also does this every 1.5 s).</summary>
    public static void Poll()
    {
        if (App.Tags.CheckExternalChange()) RaiseChanged();
    }

    /// <summary>After this app wrote to the database: refresh every window, and don't report the write again as external.</summary>
    public static void AfterOwnWrite()
    {
        App.Tags.CheckExternalChange();
        RaiseChanged();
    }

    /// <summary>Something that only changes how tags look (the one-column setting, folding): refresh every window.</summary>
    public static void RaiseChanged()
    {
        Reload();
        Changed?.Invoke();
    }
}
