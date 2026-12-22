using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Keeps the counts in the sidebar true when files are deleted, renamed or moved outside Orbit. A check finds where every tagged
/// item is now: items in the Trash stop counting (their values stay, for when they're put back), and items that are gone for good
/// are forgotten, but only once they've been missing on two checks a few seconds apart, so a file an editor saves by deleting and
/// renaming never loses its values. Runs when Orbit starts, when a window is activated (at most every 20 seconds), as in the WPF
/// app, and also when something is renamed or deleted in a folder that holds tagged items.
/// </summary>
public static class Tidy
{
    private const int MaxFolders = 200;
    private static readonly HashSet<long> MissingBefore = [];
    private static readonly Dictionary<string, FileSystemWatcher> Watchers = new(FileIdentity.PathComparer);
    private static DateTime _lastRun;
    private static bool _running;
    private static DispatcherTimer? _confirm, _soon, _rewatch;

    public static void Start()
    {
        _confirm = Timer(8, () => _ = RunAsync());
        _soon = Timer(0.7, () => _ = RunAsync());
        _rewatch = Timer(2, () => _ = RunAsync());
        // Newly tagged items may be in folders not watched yet. The check itself only raises this when a count changed.
        TagCatalog.Changed += () => { if (!_running) Restart(_rewatch); };
        _ = RunAsync();
    }

    private static DispatcherTimer Timer(double seconds, Action run)
    {
        DispatcherTimer t = null!;
        t = new DispatcherTimer(TimeSpan.FromSeconds(seconds), DispatcherPriority.Background, (_, _) => { t.Stop(); run(); });
        t.Stop();
        return t;
    }

    private static void Restart(DispatcherTimer t) { t.Stop(); t.Start(); }

    /// <summary>A window was activated: check, unless that was done just now.</summary>
    public static void Soon()
    {
        if (!_running && DateTime.UtcNow - _lastRun >= TimeSpan.FromSeconds(20)) _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        if (_running) { Restart(_soon!); return; }
        _running = true;
        _lastRun = DateTime.UtcNow;
        try
        {
            var before = Counts();
            var (missing, folders) = await Task.Run(() =>
            {
                var all = App.Tags.Query([], TagMatch.Any);
                return (all.Where(i => i.Missing && FileIdentity.VolumeRootOf(i.LastKnownPath) is { } root && Directory.Exists(root)) // drive offline: keep
                        .Select(i => i.ItemId).ToHashSet(),
                    all.Select(i => Path.GetDirectoryName(i.LastKnownPath)).OfType<string>().GroupBy(f => f, FileIdentity.PathComparer)
                        .OrderByDescending(g => g.Count()).Select(g => g.Key).Take(MaxFolders).Where(Directory.Exists).ToList());
            });
            // Only the later look counts as the second one: checks can follow each other quickly.
            var confirmed = DateTime.UtcNow - _missingSince >= TimeSpan.FromSeconds(5);
            var gone = confirmed ? missing.Where(MissingBefore.Contains).ToList() : [];
            if (gone.Count > 0) App.Tags.ForgetItems(gone);
            var waiting = missing.Except(gone).ToHashSet();
            if (!waiting.SetEquals(MissingBefore)) _missingSince = DateTime.UtcNow;
            MissingBefore.Clear();
            MissingBefore.UnionWith(waiting);
            if (waiting.Count > 0) Restart(_confirm!); // look again shortly to confirm they're really gone
            Watch(folders);
            if (gone.Count > 0 || !before.SequenceEqual(Counts())) TagCatalog.AfterOwnWrite();
        }
        catch { /* the next check tries again */ }
        finally { _running = false; }
    }

    private static DateTime _missingSince = DateTime.MaxValue;

    private static void Watch(List<string> folders)
    {
        var wanted = folders.ToHashSet(FileIdentity.PathComparer);
        foreach (var gone in Watchers.Keys.Where(k => !wanted.Contains(k)).ToList()) { Watchers[gone].Dispose(); Watchers.Remove(gone); }
        foreach (var f in wanted)
        {
            if (Watchers.ContainsKey(f)) continue;
            try
            {
                var w = new FileSystemWatcher(f) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                w.Renamed += (_, _) => Dispatcher.UIThread.Post(() => Restart(_soon!));
                w.Deleted += (_, _) => Dispatcher.UIThread.Post(() => Restart(_soon!));
                w.EnableRaisingEvents = true;
                Watchers[f] = w;
            }
            catch { /* the check on activation still covers it */ }
        }
    }

    private static List<(long, int)> Counts() => App.Tags.GetTags().Select(t => (t.Id, t.Count)).OrderBy(c => c.Id).ToList();
}
