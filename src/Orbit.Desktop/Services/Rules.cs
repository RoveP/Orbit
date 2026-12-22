using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Applies the folder rules (<see cref="RuleDef"/>, kept in the tag database, so orbitx and AI agents can set them up too).
/// While Orbit runs, each rule's folder is watched: what's created, moved or copied in, or renamed into a match (a browser's
/// "x.pdf.crdownload" becoming "x.pdf"), gets the rule's values once it's completely written. When Orbit starts it catches up on
/// what arrived while it wasn't running: items in rule folders created or changed since it last looked. As in the WPF app.
/// </summary>
public static class Rules
{
    private static readonly Dictionary<string, FileSystemWatcher> Watchers = new(FileIdentity.PathComparer);
    /// <summary>What arrived, with how it looked at the last check (null: not checked yet).</summary>
    private static readonly Dictionary<string, (long Size, DateTime Written)?> Pending = new(FileIdentity.PathComparer);
    /// <summary>
    /// What was dealt with, by path. macOS can report a file as created again when it is only saved, and most Mac apps save by
    /// putting a new file in the old one's place: neither is an arrival, and a value you removed must not come back.
    /// </summary>
    private static readonly HashSet<string> Seen = new(FileIdentity.PathComparer);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);
    private static DispatcherTimer? _timer;
    private static DateTime _firstPending;
    private static List<RuleDef>? _cache;

    /// <summary>Raised on the UI thread after rules were made, changed or deleted (here, or with orbitx).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<RuleDef> All => _cache ??= App.Tags.GetRules();

    public static RuleDef? Get(string id) => All.FirstOrDefault(r => r.Id == id);

    public static RuleDef Add(RuleDef rule)
    {
        rule = App.Tags.SaveRule(rule with { Id = "" });
        Saved();
        return rule;
    }

    public static void Update(RuleDef rule)
    {
        App.Tags.SaveRule(rule);
        Saved();
    }

    public static void Delete(string id)
    {
        if (App.Tags.DeleteRule(id)) Saved();
    }

    private static void Saved()
    {
        App.Tags.CheckExternalChange(); // our own write: don't report it as someone else's
        _cache = null;
        Watch();
        Changed?.Invoke();
    }

    /// <summary>The rules may have changed elsewhere (orbitx): reload them.</summary>
    private static void Reload()
    {
        var before = _cache;
        _cache = null;
        if (before != null && before.SequenceEqual(All, RuleComparer.Instance)) return;
        Watch();
        Changed?.Invoke();
    }

    private sealed class RuleComparer : IEqualityComparer<RuleDef>
    {
        public static readonly RuleComparer Instance = new();
        public bool Equals(RuleDef? a, RuleDef? b) => a is not null && b is not null && a.Id == b.Id && a.Folder == b.Folder && a.Subfolders == b.Subfolders
            && a.Values.SequenceEqual(b.Values) && (a.Extensions ?? []).SequenceEqual(b.Extensions ?? []) && a.NamePattern == b.NamePattern
            && a.Target == b.Target && a.Enabled == b.Enabled;
        public int GetHashCode(RuleDef r) => r.Id.GetHashCode();
    }

    // ---------- matching ----------

    private static string Trim(string folder) => Path.TrimEndingDirectorySeparator(folder);

    /// <summary>The rules that apply to items in this folder (its own, and its parents' that include subfolders).</summary>
    public static List<RuleDef> For(string folder) => All.Where(r => r.Enabled && r.Covers(folder)).ToList();

    /// <summary>The rules set on this very folder (what its Rules column counts).</summary>
    public static List<RuleDef> On(string folder) => All.Where(r => Trim(r.Folder).Equals(Trim(folder), FileIdentity.PathComparison)).ToList();

    /// <summary>"Everything placed in Downloads or its subfolders, ending .pdf, gets Team: Red".</summary>
    public static string Describe(RuleDef r) => r.Describe(id => App.Tags.GetTag(id)?.FullName);

    public static string FolderName(string folder) => Path.GetFileName(Trim(folder)) is { Length: > 0 } n ? n : folder;

    /// <summary>The menu entry for a folder: "Rules (2)…", or "New rule for this folder…" while it has none.</summary>
    public static string MenuText(string folder) => For(folder).Concat(On(folder)).Distinct().Count() is > 0 and var n ? $"Rules ({n})…" : "New rule for this folder…";

    // ---------- applying ----------

    /// <summary>Gives these items the values of every rule that takes them. Returns how many values were added.</summary>
    public static int ApplyTo(IEnumerable<string> paths, IReadOnlyCollection<RuleDef>? only = null)
    {
        var rules = (only ?? All).Where(r => r.Enabled && r.Values.Length > 0).ToList();
        if (rules.Count == 0) return 0;
        var batch = new List<(string Path, IEnumerable<long> TagIds)>();
        foreach (var p in paths)
        {
            var isDir = Directory.Exists(p);
            if (!isDir && !File.Exists(p)) continue;
            var ids = rules.Where(r => r.Matches(p, isDir)).SelectMany(r => r.Values).Where(id => App.Tags.GetTag(id) != null).Distinct().ToList();
            if (ids.Count == 0) continue;
            var have = App.Tags.GetTagIds(p);
            ids = ids.Where(id => !have.Contains(id)).ToList();
            if (ids.Count > 0) batch.Add((p, ids));
        }
        if (batch.Count == 0) return 0;
        var added = App.Tags.AddTags(batch);
        TagCatalog.AfterOwnWrite();
        return added;
    }

    /// <summary>Starts watching the rule folders and catches up, in the background, on what arrived since Orbit last looked.</summary>
    public static void Start()
    {
        TagCatalog.Changed += Reload; // orbitx (or an AI agent using it) may have added or changed rules
        Watch();
        var since = App.Settings.RulesCheckedAt;
        App.Settings.RulesCheckedAt = DateTime.UtcNow;
        App.Settings.Save();
        if (since is not { } t) return;
        var rules = All.Where(r => r.Enabled).ToList();
        if (rules.Count == 0) return;
        _ = Task.Run(() =>
        {
            var found = new List<string>();
            foreach (var p in rules.SelectMany(r => r.Existing()))
                try
                {
                    FileSystemInfo info = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
                    if (info.CreationTimeUtc > t || info.LastWriteTimeUtc > t) found.Add(p);
                }
                catch { /* gone meanwhile, or not readable */ }
            // Through the queue, so a file still being written waits here too.
            foreach (var p in found) Queue(p);
        });
    }

    /// <summary>One watcher per rule folder (and subfolders when a rule wants them).</summary>
    private static void Watch()
    {
        var wanted = All.Where(r => r.Enabled && Directory.Exists(r.Folder)).GroupBy(r => Trim(r.Folder), FileIdentity.PathComparer)
            .ToDictionary(g => g.Key, g => g.Any(r => r.Subfolders), FileIdentity.PathComparer);
        foreach (var key in Watchers.Keys.ToList())
            if (!wanted.TryGetValue(key, out var sub) || Watchers[key].IncludeSubdirectories != sub)
            {
                Watchers[key].Dispose();
                Watchers.Remove(key);
            }
        foreach (var (folder, subfolders) in wanted)
        {
            if (Watchers.ContainsKey(folder)) continue;
            try
            {
                var fsw = new FileSystemWatcher(folder) { IncludeSubdirectories = subfolders, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                fsw.Created += (_, e) => Queue(e.FullPath);
                fsw.Renamed += (_, e) => { Forget(e.OldFullPath); Queue(e.FullPath); };
                fsw.Deleted += (_, e) => Forget(e.FullPath);
                fsw.EnableRaisingEvents = true;
                Watchers[folder] = fsw;
            }
            catch { /* a folder we can't watch: the catch-up at start still covers it */ }
        }
    }

    private static void Queue(string path)
    {
        if (TagStore.IsInRecycleBin(path)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (Seen.Contains(path)) return;
            if (Pending.Count == 0) _firstPending = DateTime.UtcNow;
            Pending.TryAdd(path, null);
            _timer ??= new DispatcherTimer(Settle, DispatcherPriority.Background, (_, _) => Flush());
            _timer.Start();
        });
    }

    /// <summary>A path was deleted or renamed: once it's really gone (not just being saved), something new there is an arrival again.</summary>
    private static void Forget(string path) => Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(() =>
    {
        if (Seen.Count == 0 || File.Exists(path) || Directory.Exists(path)) return;
        var inside = path + Path.DirectorySeparatorChar;
        Seen.RemoveWhere(p => p.Equals(path, FileIdentity.PathComparison) || p.StartsWith(inside, FileIdentity.PathComparison));
    }, TimeSpan.FromSeconds(1), DispatcherPriority.Background));

    /// <summary>Applies the rules to what has settled: a file is ready once its size and date were the same on two looks in a row.</summary>
    private static async void Flush()
    {
        _timer!.Stop();
        var look = Pending.ToList();
        var now = await Task.Run(() => look.Select(p => (p.Key, p.Value, Look: LookAt(p.Key))).ToList());
        var ready = new List<string>();
        foreach (var (path, before, look2) in now)
        {
            if (look2 is { } l && before != l) { Pending[path] = l; continue; } // new, or still growing: look again
            Pending.Remove(path);
            if (look2 != null) ready.Add(path);
        }
        if (Pending.Count > 0) _timer.Start();
        if (ready.Count > 0)
        {
            var rules = All.ToList();
            // A folder moved in arrives as one event: with a rule for subfolders, what's in it arrived too.
            var paths = await Task.Run(() => ready.Concat(ready.Where(Directory.Exists).SelectMany(d => Inside(d, rules))).Distinct(FileIdentity.PathComparer).ToList());
            try { ApplyTo(paths); }
            catch { /* the database is busy: the next start catches up */ return; }
            Seen.UnionWith(paths);
        }
        NoteChecked();
        App.Settings.Save();
    }

    /// <summary>Everything up to now was looked at, except what still waits: the next start catches up on that. Also called when Orbit quits.</summary>
    public static void NoteChecked() => App.Settings.RulesCheckedAt = Pending.Count == 0 ? DateTime.UtcNow : _firstPending.AddSeconds(-5);

    private static (long, DateTime)? LookAt(string path)
    {
        try
        {
            if (Directory.Exists(path)) return (0, DateTime.MinValue); // a folder is there at once
            var f = new FileInfo(path);
            return f.Exists ? (f.Length, f.LastWriteTimeUtc) : null;
        }
        catch { return null; }
    }

    private static IEnumerable<string> Inside(string folder, List<RuleDef> rules)
    {
        if (!rules.Any(r => r.Enabled && r.Subfolders && r.Covers(folder))) return [];
        try { return Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true }).Take(20000).ToList(); }
        catch { return []; }
    }
}
