using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services.Rules;

/// <summary>
/// Applies the folder rules (<see cref="RuleDef"/>, kept in the tag database, so orbitx and AI agents can set them up too).
/// While Orbit runs, each enabled rule's folder is watched: what's created, saved, moved or copied in, or renamed into a
/// match (a browser's "x.pdf.crdownload" becoming "x.pdf"), gets the rule's values a moment later. At start it catches up
/// on what arrived while Orbit wasn't running. Rules only add values; a value removed by hand stays removed.
/// </summary>
/// <remarks>
/// File system events differ between systems: on macOS they can arrive coalesced, and a rename can show up as a create
/// plus a delete. So no event is trusted to say what happened: every event only names a path to look at again a moment
/// later. When the watcher reports it dropped events (buffer overflow, error), the folder is rescanned for what changed
/// since the last look, and watchers that died are made again on the next periodic check.
/// </remarks>
public sealed class RulesEngine : IDisposable
{
    /// <summary>Names of downloads still in progress (Chrome and Edge, Firefox, Safari's bundles, Opera, many others).</summary>
    private static readonly string[] InProgress = [".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp"];

    private readonly AppServices _app;
    private readonly TimeSpan _delay;
    private readonly object _lock = new();
    private readonly object _flushLock = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders to look through for what changed after a time: events there were dropped, or a download finished unseen.</summary>
    private readonly Dictionary<string, (bool Subfolders, DateTime Since)> _rescan = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders whose watcher couldn't be made: rescanned on each periodic check instead.</summary>
    private readonly HashSet<string> _unwatched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _debounce;
    private readonly Timer _periodic;
    private DateTime? _firstPending;
    private DateTime _lastLook = DateTime.UtcNow;
    private List<RuleDef> _rules = [];
    private bool _started, _disposed;

    /// <param name="app">The app's services: the tag database, settings and change notifications.</param>
    /// <param name="delay">How long to wait after the last event before applying (things still being written settle first).</param>
    public RulesEngine(AppServices app, TimeSpan? delay = null)
    {
        _app = app;
        _delay = delay ?? TimeSpan.FromSeconds(1.5);
        _debounce = new Timer(_ => Flush());
        _periodic = new Timer(_ => Periodic());
    }

    /// <summary>
    /// Starts watching the folders of enabled rules, and catches up (in the background) on items that arrived since the
    /// rules last looked (<see cref="AppSettings.RulesCheckedAt"/>). Call once.
    /// </summary>
    public void Start()
    {
        DateTime? since;
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
            since = _app.Settings.RulesCheckedAt;
            _app.Settings.RulesCheckedAt = _lastLook = DateTime.UtcNow;
        }
        _app.Settings.Save();
        _app.RulesChanged += Restart;
        _app.TagsChanged += ReloadIfChanged; // orbitx (or an AI agent using it) may have added or changed rules
        Watch();
        _periodic.Change(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        if (since is not { } t) return; // the first start: nothing to catch up on
        var rules = _app.Store.GetRules().Where(r => r.Enabled).ToList();
        if (rules.Count == 0) return;
        _ = Task.Run(() =>
        {
            var found = rules.SelectMany(r => r.Existing()).Where(p => ChangedSince(p, t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (found.Count > 0) ApplyTo(found, rules);
        });
    }

    /// <summary>Gives the rule's values to what's already in its folder. Returns how many items got values.</summary>
    public int ApplyToExisting(RuleDef rule) => ApplyTo(rule.Existing(), [rule]);

    // ---------- watching ----------

    private void Restart() => Watch();

    /// <summary>The database changed (maybe from orbitx): rewatch only if the rules did.</summary>
    private void ReloadIfChanged()
    {
        List<RuleDef> before;
        lock (_lock) before = _rules;
        var now = _app.Store.GetRules();
        if (now.Count != before.Count || now.Zip(before).Any(p => !Same(p.First, p.Second))) Watch();
    }

    private static bool Same(RuleDef a, RuleDef b) => a.Id == b.Id && a.Folder == b.Folder && a.Subfolders == b.Subfolders
        && a.Values.SequenceEqual(b.Values) && (a.Extensions ?? []).SequenceEqual(b.Extensions ?? []) && a.NamePattern == b.NamePattern
        && a.Target == b.Target && a.Enabled == b.Enabled;

    /// <summary>One watcher per folder of the enabled rules (with subfolders when any of its rules wants them).</summary>
    private void Watch()
    {
        lock (_lock)
        {
            if (_disposed) return;
            var rules = _rules = _app.Store.GetRules();
            var wanted = rules.Where(r => r.Enabled && r.Values.Length > 0)
                .GroupBy(r => r.Folder, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Any(r => r.Subfolders), StringComparer.OrdinalIgnoreCase);
            foreach (var (folder, w) in _watchers.ToList())
                if (!wanted.TryGetValue(folder, out var sub) || w.IncludeSubdirectories != sub)
                {
                    w.Dispose();
                    _watchers.Remove(folder);
                }
            _unwatched.RemoveWhere(f => !wanted.ContainsKey(f));
            foreach (var (folder, sub) in wanted)
            {
                if (_watchers.ContainsKey(folder)) continue;
                if (!Directory.Exists(folder))
                {
                    // Watched once it exists (the periodic check), and then scanned for what arrived in between.
                    _unwatched.Add(folder);
                    continue;
                }
                try
                {
                    var w = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = sub,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (_, e) => Seen(e.FullPath, created: true);
                    w.Changed += (_, e) => Seen(e.FullPath, created: false);
                    w.Renamed += (_, e) => { Gone(e.OldFullPath); Seen(e.FullPath, created: true); };
                    w.Deleted += (_, e) => Gone(e.FullPath);
                    w.Error += (_, e) => Dropped(folder, sub, w, e.GetException());
                    w.EnableRaisingEvents = true;
                    _watchers[folder] = w;
                    if (_unwatched.Remove(folder)) Rescan(folder, sub, _lastLook); // it was scanned periodically: cover the gap
                }
                catch
                {
                    // A folder we can't watch (no permission, a network share): rescan it periodically instead.
                    if (_unwatched.Add(folder)) Rescan(folder, sub, _lastLook);
                }
            }
        }
    }

    /// <summary>Something appeared or changed at a path: look at it again once things settle.</summary>
    private void Seen(string path, bool created)
    {
        if (Skip(path)) return;
        // A change to something that's been there a while is someone editing it, not something arriving: looking again
        // would give back values removed by hand. A new file being written (or seen only as "changed" because macOS
        // coalesced the events) is still welcome.
        if (!created && !New(path)) return;
        Queue(path);
    }

    /// <summary>
    /// A path went away. When it was a download in progress, the finished file has its real name now; if that rename
    /// came as a delete plus an unpaired create (or was lost), the folder is looked through for what just changed.
    /// </summary>
    private void Gone(string path)
    {
        if (!IsInProgress(Path.GetFileName(path)) || Path.GetDirectoryName(path) is not { } dir) return;
        lock (_lock) AddRescan(dir, false, DateTime.UtcNow - TimeSpan.FromMinutes(1));
        Arm();
    }

    /// <summary>The watcher lost events (too many at once) or failed: rescan its folder, and make it again if it died.</summary>
    private void Dropped(string folder, bool subfolders, FileSystemWatcher w, Exception error)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (error is not InternalBufferOverflowException && _watchers.TryGetValue(folder, out var current) && current == w)
            {
                w.Dispose(); // made again by the periodic check, once the folder is back
                _watchers.Remove(folder);
            }
            AddRescan(folder, subfolders, _lastLook);
        }
        Arm();
    }

    private void Rescan(string folder, bool subfolders, DateTime since)
    {
        AddRescan(folder, subfolders, since);
        Arm();
    }

    private void AddRescan(string folder, bool subfolders, DateTime since)
    {
        since -= TimeSpan.FromSeconds(2); // file times and our clock may disagree a little
        _rescan[folder] = _rescan.TryGetValue(folder, out var r) ? (r.Subfolders || subfolders, r.Since < since ? r.Since : since) : (subfolders, since);
    }

    /// <summary>Every minute: watch folders that appeared or whose watcher died, and rescan the ones that can't be watched.</summary>
    private void Periodic()
    {
        Watch();
        lock (_lock)
        {
            if (_unwatched.Count == 0) return;
            var subfolders = _rules.Where(r => r.Subfolders).Select(r => r.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in _unwatched) AddRescan(f, subfolders.Contains(f), _lastLook);
        }
        Arm();
    }

    private void Queue(string path)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _pending.Add(path);
        }
        Arm();
    }

    /// <summary>
    /// (Re)starts the wait: each event pushes it back, so a copy or download being written settles first; but never past a
    /// few times the delay, so a folder that keeps changing still gets its values.
    /// </summary>
    private void Arm()
    {
        lock (_lock)
        {
            if (_disposed) return;
            var now = DateTime.UtcNow;
            _firstPending ??= now;
            var latest = _firstPending.Value + _delay * 4 - now;
            var due = latest < _delay ? latest : _delay;
            _debounce.Change(due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        lock (_flushLock) // one at a time: a slow flush and the next one mustn't both add values
        {
            List<string> paths;
            List<(string Folder, bool Subfolders, DateTime Since)> rescans;
            DateTime started;
            lock (_lock)
            {
                if (_disposed) return;
                paths = [.. _pending];
                _pending.Clear();
                rescans = _rescan.Select(r => (r.Key, r.Value.Subfolders, r.Value.Since)).ToList();
                _rescan.Clear();
                _firstPending = null;
                started = DateTime.UtcNow;
            }
            try
            {
                var rules = _app.Store.GetRules().Where(r => r.Enabled).ToList();
                foreach (var (folder, subfolders, since) in rescans)
                    paths.AddRange(Recent(folder, subfolders, since));
                if (paths.Count > 0 && rules.Count > 0) ApplyTo(paths.Distinct(StringComparer.OrdinalIgnoreCase), rules);
            }
            catch { /* the database busy or gone (closing): the next start's catch-up covers it */ }
            lock (_lock)
            {
                if (_disposed) return;
                _lastLook = started;
                _app.Settings.RulesCheckedAt = started;
            }
            Dispatcher.UIThread.Post(_app.Settings.Save); // settings are saved on the UI thread, never two at once
        }
    }

    // ---------- applying ----------

    /// <summary>Gives these items the values of every rule that takes them (adding only). Returns how many items got values.</summary>
    private int ApplyTo(IEnumerable<string> paths, IReadOnlyCollection<RuleDef> rules)
    {
        rules = rules.Where(r => r.Values.Length > 0).ToList();
        if (rules.Count == 0) return 0;
        var batch = new List<(string Path, IEnumerable<long> TagIds)>();
        foreach (var p in paths)
        {
            if (Skip(p)) continue;
            bool isDir = Directory.Exists(p);
            if (!isDir && !File.Exists(p)) continue;
            var ids = rules.Where(r => r.Matches(p, isDir)).SelectMany(r => r.Values).Distinct().Where(id => _app.Store.GetTag(id) != null).ToList();
            if (ids.Count == 0) continue;
            var have = _app.Store.GetTagIds(p);
            ids = ids.Where(id => !have.Contains(id)).ToList();
            if (ids.Count > 0) batch.Add((p, ids));
        }
        if (batch.Count == 0) return 0;
        _app.Store.AddTags(batch);
        _app.RaiseTagsChanged();
        return batch.Count;
    }

    /// <summary>Items in a folder created or changed after a time.</summary>
    private static List<string> Recent(string folder, bool subfolders, DateTime since)
    {
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = subfolders, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
            return Directory.EnumerateFileSystemEntries(folder, "*", opts).Where(p => ChangedSince(p, since)).Take(20000).ToList();
        }
        catch { return []; } // folder gone or unreadable
    }

    private static bool ChangedSince(string path, DateTime since)
    {
        try
        {
            var info = Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
            return info.CreationTimeUtc > since || info.LastWriteTimeUtc > since;
        }
        catch { return false; }
    }

    /// <summary>A file that appeared just now (being written), as opposed to one that was there and is being edited.</summary>
    private static bool New(string path)
    {
        try { return File.Exists(path) && File.GetCreationTimeUtc(path) > DateTime.UtcNow - TimeSpan.FromMinutes(2); }
        catch { return false; }
    }

    private static bool IsInProgress(string name) => InProgress.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Not the real thing: downloads in progress (and what's inside Safari's .download bundle), what's in the trash, and
    /// the files systems leave in folders (.DS_Store, AppleDouble "._x", desktop.ini, Thumbs.db).
    /// </summary>
    private static bool Skip(string path)
    {
        if (TagStore.IsInRecycleBin(path)) return true;
        var name = Path.GetFileName(path);
        if (IsInProgress(name) || name.StartsWith("._") || name is ".DS_Store" or "desktop.ini" or "Thumbs.db") return true;
        var parent = Path.GetFileName(Path.GetDirectoryName(path));
        return parent != null && parent.EndsWith(".download", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
        _app.RulesChanged -= Restart;
        _app.TagsChanged -= ReloadIfChanged;
        _debounce.Dispose();
        _periodic.Dispose();
        lock (_flushLock) { } // let a flush in progress finish before the database closes
    }
}
