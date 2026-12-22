using System.IO;
using System.Windows;
using System.Windows.Threading;
using Orbit.Core;

namespace Orbit.Services;

/// <summary>
/// Applies the folder rules (<see cref="RuleDef"/>, kept in the tag database, so orbitx and AI agents can set them up too).
/// While Orbit runs (it stays in the tray), each rule's folder is watched: what's created, moved or copied in, or renamed
/// into a match (a browser's "x.pdf.crdownload" becoming "x.pdf"), gets the rule's values a moment later. When Orbit
/// starts it catches up on what arrived while it wasn't running: items in rule folders created or changed since it last
/// looked.
/// </summary>
public static class Rules
{
    private static readonly Dictionary<string, FileSystemWatcher> Watchers = [];
    private static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static DispatcherTimer? _timer;
    private static List<RuleDef>? _cache;
    private static bool _started;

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

    /// <summary>The rules that apply to items in this folder (its own, and its parents' that include subfolders).</summary>
    public static List<RuleDef> For(string folder) => All.Where(r => r.Enabled && r.Covers(folder)).ToList();

    /// <summary>The rules set on this very folder (what its Rules column counts).</summary>
    public static List<RuleDef> On(string folder)
    {
        var f = folder.TrimEnd('\\');
        return All.Where(r => r.Folder.TrimEnd('\\').Equals(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static bool Matches(RuleDef r, string path, bool isDirectory) => r.Matches(path, isDirectory);
    public static bool Wildcard(string pattern, string name) => RuleDef.Wildcard(pattern, name);
    public static List<string> Existing(RuleDef r, int max = 20000) => r.Existing(max);

    /// <summary>"Everything placed in Downloads or its subfolders, ending .pdf, gets Team: Red".</summary>
    public static string Describe(RuleDef r) => r.Describe(id => App.Tags.GetTag(id) is { } t ? (t.AttributeName is { } a ? $"{a}: {t.Name}" : t.Name) : null);

    public static string FolderName(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder;

    // ---------- applying ----------

    /// <summary>Gives these items the values of every rule that takes them. Returns how many values were added.</summary>
    public static int ApplyTo(IEnumerable<string> paths, IReadOnlyCollection<RuleDef>? only = null)
    {
        var rules = (only ?? All).Where(r => r.Enabled && r.Values.Length > 0).ToList();
        if (rules.Count == 0) return 0;
        var batch = new List<(string Path, IEnumerable<long> TagIds)>();
        foreach (var p in paths)
        {
            bool isDir = Directory.Exists(p);
            if (!isDir && !File.Exists(p)) continue;
            var ids = rules.Where(r => r.Matches(p, isDir)).SelectMany(r => r.Values).Where(id => App.Tags.GetTag(id) != null).Distinct().ToList();
            if (ids.Count == 0) continue;
            var have = App.Tags.GetTagIds(p);
            ids = ids.Where(id => !have.Contains(id)).ToList();
            if (ids.Count > 0) batch.Add((p, ids));
        }
        if (batch.Count == 0) return 0;
        var added = App.Tags.AddTags(batch);
        AppEvents.RaiseTagsChanged();
        AppEvents.RaiseFoldersChanged(batch.Select(b => Path.GetDirectoryName(b.Path)).OfType<string>().Distinct().ToList());
        return added;
    }

    /// <summary>
    /// Starts watching the rule folders and catches up on what arrived since Orbit last looked (created or changed since),
    /// in the background. Rules kept in settings by the first version move to the tag database.
    /// </summary>
    public static void Start()
    {
        if (App.Settings.Rules.Count > 0)
        {
            foreach (var r in App.Settings.Rules) App.Tags.SaveRule(r);
            App.Settings.Rules.Clear();
            App.Settings.Save();
            _cache = null;
        }
        if (!_started)
        {
            _started = true;
            AppEvents.TagsChanged += Reload; // orbitx (or an AI agent using it) may have added or changed rules
        }
        Watch();
        var since = App.Settings.RulesCheckedAt;
        App.Settings.RulesCheckedAt = DateTime.UtcNow;
        if (since is not { } t || All.Count == 0) return;
        var rules = All.Where(r => r.Enabled).ToList();
        _ = Task.Run(() =>
        {
            var found = new List<string>();
            foreach (var r in rules)
                foreach (var p in r.Existing())
                {
                    try
                    {
                        var info = Directory.Exists(p) ? (FileSystemInfo)new DirectoryInfo(p) : new FileInfo(p);
                        if (info.CreationTimeUtc > t || info.LastWriteTimeUtc > t) found.Add(p);
                    }
                    catch { }
                }
            if (found.Count > 0) Application.Current?.Dispatcher.BeginInvoke(() => ApplyTo(found, rules));
        });
    }

    /// <summary>One watcher per rule folder (and subfolders when a rule wants them).</summary>
    private static void Watch()
    {
        var wanted = All.Where(r => r.Enabled && Directory.Exists(r.Folder))
            .GroupBy(r => r.Folder.TrimEnd('\\').ToLowerInvariant())
            .ToDictionary(g => g.Key, g => (Folder: g.First().Folder, Subfolders: g.Any(r => r.Subfolders)));
        foreach (var key in Watchers.Keys.ToList())
            if (!wanted.TryGetValue(key, out var w) || Watchers[key].IncludeSubdirectories != w.Subfolders)
            {
                Watchers[key].Dispose();
                Watchers.Remove(key);
            }
        foreach (var (key, w) in wanted)
        {
            if (Watchers.ContainsKey(key)) continue;
            try
            {
                var fsw = new FileSystemWatcher(w.Folder)
                {
                    IncludeSubdirectories = w.Subfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 64 * 1024,
                };
                fsw.Created += (_, e) => Queue(e.FullPath);
                fsw.Renamed += (_, e) => Queue(e.FullPath);
                fsw.EnableRaisingEvents = true;
                Watchers[key] = fsw;
            }
            catch { /* a folder we can't watch: the catch-up at start still covers it */ }
        }
    }

    private static void Queue(string path)
    {
        if (TagStore.IsInRecycleBin(path)) return;
        lock (Pending) Pending.Add(path);
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Wait until things settle: a copy or download is still being written when it first appears.
            _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Flush(), Application.Current.Dispatcher);
            _timer.Stop();
            _timer.Start();
        });
    }

    private static void Flush()
    {
        _timer?.Stop();
        List<string> paths;
        lock (Pending) { paths = [.. Pending]; Pending.Clear(); }
        if (paths.Count > 0) ApplyTo(paths);
        App.Settings.RulesCheckedAt = DateTime.UtcNow;
    }
}
