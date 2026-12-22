using System.Windows.Threading;

namespace Orbit.Services;

/// <summary>
/// App-wide change notifications. Every window and tab subscribes, so a change made in one window
/// shows up in all of them at once. Changes made outside the app arrive via file system watchers
/// (files) and a database poll (tags changed by orbitx / an agent).
/// </summary>
public static class AppEvents
{
    /// <summary>Tag definitions or tag assignments changed.</summary>
    public static event Action? TagsChanged;

    /// <summary>The contents of these folders changed through the app (copy, move, rename, delete, new folder).</summary>
    public static event Action<IReadOnlyCollection<string>>? FoldersChanged;

    /// <summary>Quick-access pins changed.</summary>
    public static event Action? PinnedChanged;

    /// <summary>Orbits were created, edited, reordered or deleted.</summary>
    public static event Action? OrbitsChanged;

    public static void RaiseOrbitsChanged()
    {
        App.Settings.Save();
        OrbitsChanged?.Invoke();
    }

    private static DispatcherTimer? _poll;
    private static List<(long, int)> _counts = [];
    private static List<(long, int)> Counts() => App.Tags.GetTags().Select(t => (t.Id, t.Count)).OrderBy(c => c.Item1).ToList();

    public static void Start()
    {
        App.Tags.CheckExternalChange(); // baseline
        // A view that finds items recycled or restored stores their new paths: the counts in the sidebar change with them.
        _counts = Counts();
        TagsChanged += () => _counts = Counts();
        App.Tags.PathsUpdated += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!Counts().SequenceEqual(_counts)) RaiseTagsChanged();
        });
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) =>
        {
            if (App.Tags.CheckExternalChange()) TagsChanged?.Invoke();
        }, Dispatcher.CurrentDispatcher);
        _poll.Start();
    }

    public static void RaiseTagsChanged()
    {
        App.Tags.CheckExternalChange(); // our own write: don't report it twice
        // Listeners update lists on screen, so they run on the UI thread (extracting tags their files in the background).
        var ui = System.Windows.Application.Current?.Dispatcher;
        if (ui != null && !ui.CheckAccess()) ui.BeginInvoke(() => TagsChanged?.Invoke());
        else TagsChanged?.Invoke();
    }

    public static void RaiseFoldersChanged(IEnumerable<string?> folders)
    {
        var set = folders.Where(f => !string.IsNullOrEmpty(f)).Select(f => f!.TrimEnd('\\'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Count > 0) FoldersChanged?.Invoke(set);
    }

    public static void RaisePinnedChanged()
    {
        App.Settings.Save();
        PinnedChanged?.Invoke();
    }
}
