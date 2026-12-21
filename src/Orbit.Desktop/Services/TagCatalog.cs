using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// The tags in sidebar order, shared by every window, and the one place that notices tag changes: our own writes and
/// writes by tagx or another Orbit (polled). <see cref="Changed"/> then tells every window and tab to refresh.
/// </summary>
public static class TagCatalog
{
    private static Dictionary<long, int> _rank = new();
    private static DispatcherTimer? _poll;

    public static IReadOnlyList<Tag> Ordered { get; private set; } = [];

    /// <summary>Raised on the UI thread after tags or tagged items changed.</summary>
    public static event Action? Changed;

    public static void Reload()
    {
        var order = TagOrder.Load(App.Tags.DbPath);
        Ordered = App.Tags.GetTags()
            .OrderBy(t => { var i = order.IndexOf(t.Id); return i < 0 ? int.MaxValue : i; })
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _rank = Ordered.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
    }

    public static bool Exists(long id) => _rank.ContainsKey(id);

    public static IEnumerable<Tag> OrderedTags(IEnumerable<long> ids) =>
        ids.Select(App.Tags.GetTag).OfType<Tag>().OrderBy(t => _rank.GetValueOrDefault(t.Id, int.MaxValue));

    public static void StartPolling()
    {
        App.Tags.CheckExternalChange();
        Reload();
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Poll());
        _poll.Start();
    }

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

    private static void RaiseChanged()
    {
        Reload();
        Changed?.Invoke();
    }
}
