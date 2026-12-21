using Microsoft.Data.Sqlite;

namespace Orbit.Core;

public sealed record Tag(long Id, string Name, string Color, string Icon, int Count);

public enum TagMatch { All, Any }

public sealed record TaggedItem(long ItemId, FileEntry? Entry, string LastKnownPath, bool Missing, long[] TagIds);

public static class TagPalette
{
    public static readonly (string Name, string Hex)[] Colors =
    [
        ("Red", "#E5484D"), ("Orange", "#F76B15"), ("Amber", "#FFB224"), ("Yellow", "#E9D12B"),
        ("Lime", "#8DB600"), ("Green", "#30A46C"), ("Teal", "#12A594"), ("Cyan", "#05A2C2"),
        ("Blue", "#3E63DD"), ("Indigo", "#5B5BD6"), ("Purple", "#8E4EC6"), ("Pink", "#D6409F"),
        ("Brown", "#A07653"), ("Gray", "#8B8D98"), ("Black", "#1C1C1F"),
    ];

    /// <summary>Accepts a palette name ("blue") or a hex value ("#3E63DD" / "3E63DD").</summary>
    public static string? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        foreach (var c in Colors)
            if (c.Name.Equals(v, StringComparison.OrdinalIgnoreCase)) return c.Hex;
        if (!v.StartsWith('#')) v = "#" + v;
        if (v.Length == 7 && v.Skip(1).All(Uri.IsHexDigit)) return v.ToUpperInvariant();
        return null;
    }
}

/// <summary>
/// The tag database. Shared by the app and the tagx command-line tool; safe to use from both at once.
/// Items are keyed on file ids (NTFS file id on Windows, inode on macOS/Linux) so tags follow a file through renames
/// and moves on the same drive. Linux has no lookup by inode, so there a tag view can't find a file that moved since it
/// was tagged (it still shows its tags when you browse to it).
/// </summary>
public sealed class TagStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();
    private long _seenDataVersion = -1;
    private bool _dirty = true;

    // In-memory index for fast per-file lookups while listing folders.
    private Dictionary<FileKey, long[]> _byKey = new();
    private Dictionary<string, (long ItemId, FileKey Key, long[] Tags)> _byPath = new(FileIdentity.PathComparer);
    private Dictionary<long, Tag> _tags = new();

    public string DbPath { get; }

    public static string DefaultDbPath =>
        Environment.GetEnvironmentVariable("TAGX_DB") is { Length: > 0 } p
            ? p
            : Path.Combine(AppPaths.DataFolder, "tags.db");

    public TagStore(string? dbPath = null)
    {
        DbPath = dbPath ?? DefaultDbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;");
        Exec("""
            CREATE TABLE IF NOT EXISTS tags(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                color TEXT NOT NULL,
                created TEXT NOT NULL DEFAULT (datetime('now')));
            CREATE TABLE IF NOT EXISTS items(
                id INTEGER PRIMARY KEY,
                volume INTEGER NOT NULL DEFAULT 0,
                file_id INTEGER NOT NULL DEFAULT 0,
                path TEXT NOT NULL COLLATE NOCASE,
                is_dir INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS ix_items_key ON items(volume, file_id);
            CREATE INDEX IF NOT EXISTS ix_items_path ON items(path);
            CREATE TABLE IF NOT EXISTS item_tags(
                item_id INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
                tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                PRIMARY KEY(item_id, tag_id));
            CREATE INDEX IF NOT EXISTS ix_item_tags_tag ON item_tags(tag_id);
            """);
        var hasIcon = false;
        using (var cmd = Cmd("PRAGMA table_info(tags)"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) hasIcon |= r.GetString(1).Equals("icon", StringComparison.OrdinalIgnoreCase);
        if (!hasIcon) Exec("ALTER TABLE tags ADD COLUMN icon TEXT NOT NULL DEFAULT '●'");
        // The first icon-picker draft used outline glyphs from Segoe Fluent Icons. Convert them to the
        // filled Unicode symbols used now, so tags edited with that build keep their meaning.
        foreach (var (oldIcon, newIcon) in new[]
        {
            ("♟", "👥"), ("\uE716", "👥"), ("</>", "\uE943"), ("\uE734", "★"), ("\uE8B7", "▰"),
            ("\uE8A5", "▮"), ("\uE7BA", "✹"), ("\uE7C1", "⚑"), ("\uE8EC", "◆"),
            ("\uEB51", "♥"), ("\uE945", "!"), ("\uE753", "☁")
        })
            Exec("UPDATE tags SET icon=@new WHERE icon=@old", ("@new", newIcon), ("@old", oldIcon));
        // macOS: paths are stored in their short form (/tmp, not /private/tmp; see Normalize). Older builds could store
        // the long form; rewrite those once so lookups by path find them.
        if (OperatingSystem.IsMacOS())
            Exec("""
                UPDATE items SET path = substr(path, 9)
                WHERE path LIKE '/private/var/%' OR path LIKE '/private/tmp/%' OR path LIKE '/private/etc/%'
                   OR path IN ('/private/var', '/private/tmp', '/private/etc')
                """);
    }

    public void Dispose() => _db.Dispose();

    // ---------- change detection ----------

    /// <summary>True when the database was changed by another process (e.g. tagx) since last check.</summary>
    public bool CheckExternalChange()
    {
        lock (_lock)
        {
            var v = (long)Scalar("PRAGMA data_version")!;
            if (_seenDataVersion == -1) { _seenDataVersion = v; return false; }
            if (v == _seenDataVersion) return false;
            _seenDataVersion = v;
            _dirty = true;
            return true;
        }
    }

    private void EnsureCache()
    {
        if (!_dirty) return;
        var tags = new Dictionary<long, Tag>();
        using (var cmd = Cmd("SELECT t.id, t.name, t.color, t.icon, (SELECT COUNT(*) FROM item_tags it WHERE it.tag_id = t.id) FROM tags t"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) tags[r.GetInt64(0)] = new Tag(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4));

        var byKey = new Dictionary<FileKey, long[]>();
        var byPath = new Dictionary<string, (long, FileKey, long[])>(FileIdentity.PathComparer);
        using (var cmd = Cmd("SELECT i.id, i.volume, i.file_id, i.path, group_concat(it.tag_id) FROM items i JOIN item_tags it ON it.item_id = i.id GROUP BY i.id"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var key = new FileKey((uint)r.GetInt64(1), r.GetInt64(2));
                var ids = r.GetString(4).Split(',').Select(long.Parse).ToArray();
                if (key.IsValid) byKey[key] = ids;
                byPath[r.GetString(3)] = (r.GetInt64(0), key, ids);
            }
        _tags = tags; _byKey = byKey; _byPath = byPath;
        _dirty = false;
    }

    private void Touched() { _dirty = true; _seenDataVersion = (long)Scalar("PRAGMA data_version")!; }

    // ---------- tags ----------

    public IReadOnlyList<Tag> GetTags()
    {
        lock (_lock) { EnsureCache(); return _tags.Values.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public Tag? GetTag(long id) { lock (_lock) { EnsureCache(); return _tags.GetValueOrDefault(id); } }

    public Tag? FindTag(string name)
    {
        lock (_lock) { EnsureCache(); return _tags.Values.FirstOrDefault(t => t.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)); }
    }

    /// <summary>Creates a tag, or returns the existing tag with that name.</summary>
    public Tag CreateTag(string name, string? color = null, string icon = "●")
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Tag name cannot be empty.");
        lock (_lock)
        {
            var existing = FindTag(name);
            if (existing != null) return existing;
            color = TagPalette.Parse(color) ?? NextColor();
            using var cmd = Cmd("INSERT INTO tags(name, color, icon) VALUES(@n, @c, @i) RETURNING id", ("@n", name), ("@c", color), ("@i", icon));
            var id = (long)cmd.ExecuteScalar()!;
            Touched();
            return new Tag(id, name, color, icon, 0);
        }
    }

    private string NextColor()
    {
        var used = _tags.Values.GroupBy(t => t.Color).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return TagPalette.Colors.OrderBy(c => used.GetValueOrDefault(c.Hex)).First().Hex;
    }

    public void RenameTag(long id, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("Tag name cannot be empty.");
        lock (_lock)
        {
            var clash = FindTag(newName);
            if (clash != null && clash.Id != id) throw new InvalidOperationException($"A tag named '{clash.Name}' already exists.");
            Exec("UPDATE tags SET name=@n WHERE id=@id", ("@n", newName), ("@id", id));
            Touched();
        }
    }

    public void SetTagColor(long id, string color)
    {
        var hex = TagPalette.Parse(color) ?? throw new ArgumentException($"Unknown color '{color}'.");
        lock (_lock) { Exec("UPDATE tags SET color=@c WHERE id=@id", ("@c", hex), ("@id", id)); Touched(); }
    }

    public void SetTagIcon(long id, string icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) icon = "●";
        lock (_lock) { Exec("UPDATE tags SET icon=@i WHERE id=@id", ("@i", icon), ("@id", id)); Touched(); }
    }

    public void DeleteTag(long id)
    {
        lock (_lock)
        {
            Exec("DELETE FROM tags WHERE id=@id", ("@id", id));
            Exec("DELETE FROM items WHERE id NOT IN (SELECT item_id FROM item_tags)");
            Touched();
        }
    }

    // ---------- tagging ----------

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsMacOS()) full = NativeUnix.WithoutPrivatePrefix(full); // /private/tmp/x → /tmp/x
        var root = Path.GetPathRoot(full);
        if (full.Length <= (root?.Length ?? 0)) return full;
        // On macOS and Linux a backslash is an ordinary character in a file name, so only '/' is trimmed there.
        return OperatingSystem.IsWindows() ? full.TrimEnd('\\', '/') : full.TrimEnd('/');
    }

    /// <summary>Adds a tag to each path. Returns how many items newly got the tag.</summary>
    public int AddTag(IEnumerable<string> paths, long tagId)
    {
        lock (_lock)
        {
            using var tx = Begin();
            var n = 0;
            foreach (var raw in paths)
            {
                var path = Normalize(raw);
                if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException($"Not found: {path}");
                var itemId = GetOrCreateItem(path);
                n += Exec("INSERT OR IGNORE INTO item_tags(item_id, tag_id) VALUES(@i, @t)", ("@i", itemId), ("@t", tagId));
            }
            tx.Commit();
            Touched();
            return n;
        }
    }

    /// <summary>Removes a tag from each path. Returns how many items lost the tag.</summary>
    public int RemoveTag(IEnumerable<string> paths, long tagId)
    {
        lock (_lock)
        {
            using var tx = Begin();
            var n = 0;
            foreach (var raw in paths)
            {
                var itemId = FindItem(Normalize(raw));
                if (itemId == null) continue;
                n += Exec("DELETE FROM item_tags WHERE item_id=@i AND tag_id=@t", ("@i", itemId), ("@t", tagId));
            }
            Exec("DELETE FROM items WHERE id NOT IN (SELECT item_id FROM item_tags)");
            tx.Commit();
            Touched();
            return n;
        }
    }

    /// <summary>
    /// Tags on <paramref name="root"/> and on every tagged item below it, as paths relative to the root ("" is the root).
    /// Lets a copy of a file or folder get the same tags (a copy is a new file, so it doesn't share the original's id).
    /// </summary>
    public List<(string RelativePath, long[] TagIds)> TagsUnder(string root)
    {
        root = Normalize(root);
        var list = new List<(string, long[])>();
        if (GetTagIds(root) is { Length: > 0 } own) list.Add(("", own));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar; // "/" and "C:\\" already do
        lock (_lock)
        {
            EnsureCache();
            foreach (var (path, hit) in _byPath)
                if (path.StartsWith(prefix, FileIdentity.PathComparison))
                    list.Add((path[prefix.Length..], hit.Tags));
        }
        return list;
    }

    /// <summary>Adds tags to existing paths in one go (missing paths are skipped). Returns how many tags were newly added.</summary>
    public int AddTags(IEnumerable<(string Path, IEnumerable<long> TagIds)> items)
    {
        lock (_lock)
        {
            EnsureCache();
            using var tx = Begin();
            var n = 0;
            foreach (var (raw, tagIds) in items)
            {
                var path = Normalize(raw);
                if (!File.Exists(path) && !Directory.Exists(path)) continue;
                var ids = tagIds.Where(_tags.ContainsKey).ToList();
                if (ids.Count == 0) continue;
                var itemId = GetOrCreateItem(path);
                foreach (var t in ids)
                    n += Exec("INSERT OR IGNORE INTO item_tags(item_id, tag_id) VALUES(@i, @t)", ("@i", itemId), ("@t", t));
            }
            tx.Commit();
            Touched();
            return n;
        }
    }

    /// <summary>
    /// Drops the tags of items that were at or below these paths and are gone for good (no file has their id any more),
    /// e.g. after a move to another drive, where the tags were given to the new copies.
    /// </summary>
    public int ForgetGone(IEnumerable<string> paths)
    {
        var roots = paths.Select(Normalize).ToList();
        var candidates = new List<(long Id, FileKey Key, string Path)>();
        lock (_lock)
        {
            using var cmd = Cmd("SELECT id, volume, file_id, path FROM items");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = r.GetString(3);
                if (roots.Any(root => p.Equals(root, FileIdentity.PathComparison)
                                      || p.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, FileIdentity.PathComparison)))
                    candidates.Add((r.GetInt64(0), new FileKey((uint)r.GetInt64(1), r.GetInt64(2)), p));
            }
        }
        var gone = candidates.Where(c => !File.Exists(c.Path) && !Directory.Exists(c.Path)
                                         && (!c.Key.IsValid || FileIdentity.ResolvePath(c.Key) == null)).Select(c => c.Id).ToList();
        if (gone.Count == 0) return 0;
        lock (_lock)
        {
            using var tx = Begin();
            foreach (var id in gone) Exec("DELETE FROM items WHERE id=@id", ("@id", id));
            tx.Commit();
            Touched();
        }
        return gone.Count;
    }

    private long? FindItem(string path)
    {
        var key = FileIdentity.GetKey(path);
        if (key.IsValid)
        {
            using var c = Cmd("SELECT id FROM items WHERE volume=@v AND file_id=@f", ("@v", (long)key.Volume), ("@f", key.FileId));
            if (c.ExecuteScalar() is long id) return id;
        }
        using var c2 = Cmd("SELECT id FROM items WHERE path=@p", ("@p", path));
        return c2.ExecuteScalar() as long?;
    }

    private long GetOrCreateItem(string path)
    {
        var key = FileIdentity.GetKey(path);
        var isDir = Directory.Exists(path) ? 1 : 0;
        if (key.IsValid)
        {
            using var c = Cmd("SELECT id FROM items WHERE volume=@v AND file_id=@f", ("@v", (long)key.Volume), ("@f", key.FileId));
            if (c.ExecuteScalar() is long id)
            {
                Exec("UPDATE items SET path=@p WHERE id=@id", ("@p", path), ("@id", id));
                return id;
            }
        }
        // Same path but stale/unknown id (e.g. file replaced by an app's "safe save"): adopt the new id.
        using (var c = Cmd("SELECT id FROM items WHERE path=@p", ("@p", path)))
            if (c.ExecuteScalar() is long id)
            {
                Exec("UPDATE items SET volume=@v, file_id=@f WHERE id=@id", ("@v", (long)key.Volume), ("@f", key.FileId), ("@id", id));
                return id;
            }
        using var ins = Cmd("INSERT INTO items(volume, file_id, path, is_dir) VALUES(@v, @f, @p, @d) RETURNING id",
            ("@v", (long)key.Volume), ("@f", key.FileId), ("@p", path), ("@d", isDir));
        return (long)ins.ExecuteScalar()!;
    }

    // ---------- lookups ----------

    /// <summary>Tag ids on a listed entry. Uses the file id when known, otherwise the path. Never touches the disk.</summary>
    public long[] GetTagIds(FileEntry e)
    {
        lock (_lock)
        {
            EnsureCache();
            if (e.Key.IsValid && _byKey.TryGetValue(e.Key, out var ids)) return ids;
            if (_byPath.TryGetValue(e.FullPath, out var hit))
            {
                // Path matches but id differs: the file was likely replaced in place. Only trust it if the old id is gone.
                if (!e.Key.IsValid || !hit.Key.IsValid) return hit.Tags;
                if (FileIdentity.ResolvePath(hit.Key) == null)
                {
                    Exec("UPDATE items SET volume=@v, file_id=@f WHERE id=@id", ("@v", (long)e.Key.Volume), ("@f", e.Key.FileId), ("@id", hit.ItemId));
                    _byKey[e.Key] = hit.Tags;
                    return hit.Tags;
                }
            }
            return [];
        }
    }

    public long[] GetTagIds(string path)
    {
        var e = FileIdentity.GetEntry(Normalize(path));
        if (e != null) return GetTagIds(e);
        lock (_lock) { EnsureCache(); return _byPath.TryGetValue(Normalize(path), out var h) ? h.Tags : []; }
    }

    /// <summary>
    /// Every item that matches the tag filter, wherever it is now. Moved items are found by file id and their stored path updated.
    /// </summary>
    public List<TaggedItem> Query(IReadOnlyCollection<long> include, TagMatch match, IReadOnlyCollection<long>? exclude = null)
    {
        exclude ??= [];
        var rows = new List<(long Id, FileKey Key, string Path, long[] Tags)>();
        lock (_lock)
        {
            var where = new List<string>();
            var args = new List<(string, object)>();
            if (include.Count > 0)
            {
                var inList = string.Join(",", include.Select((t, i) => { args.Add(($"@i{i}", t)); return $"@i{i}"; }));
                where.Add(match == TagMatch.All
                    ? $"i.id IN (SELECT item_id FROM item_tags WHERE tag_id IN ({inList}) GROUP BY item_id HAVING COUNT(DISTINCT tag_id) = {include.Count})"
                    : $"i.id IN (SELECT item_id FROM item_tags WHERE tag_id IN ({inList}))");
            }
            if (exclude.Count > 0)
            {
                var exList = string.Join(",", exclude.Select((t, i) => { args.Add(($"@x{i}", t)); return $"@x{i}"; }));
                where.Add($"i.id NOT IN (SELECT item_id FROM item_tags WHERE tag_id IN ({exList}))");
            }
            var sql = "SELECT i.id, i.volume, i.file_id, i.path, (SELECT group_concat(tag_id) FROM item_tags WHERE item_id = i.id) FROM items i"
                      + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "");
            using var cmd = Cmd(sql, args.ToArray());
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add((r.GetInt64(0), new FileKey((uint)r.GetInt64(1), r.GetInt64(2)), r.GetString(3),
                    r.IsDBNull(4) ? [] : r.GetString(4).Split(',').Select(long.Parse).ToArray()));
        }

        var results = new TaggedItem[rows.Count];
        var pathUpdates = new System.Collections.Concurrent.ConcurrentBag<(long Id, string Path, FileKey Key)>();
        Parallel.For(0, rows.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var (id, key, path, tags) = rows[i];
            string? current = null;
            var newKey = key;
            if (key.IsValid)
            {
                var atPath = FileIdentity.GetKey(path);
                if (atPath == key) current = path;
                else
                {
                    current = FileIdentity.ResolvePath(key);          // moved or renamed
                    if (current == null && atPath.IsValid)           // replaced in place
                    {
                        current = path;
                        newKey = atPath;
                    }
                }
            }
            else if (File.Exists(path) || Directory.Exists(path)) current = path;

            if (current != null && (!current.Equals(path, StringComparison.Ordinal) || newKey != key))
                pathUpdates.Add((id, current, newKey));
            var entry = current == null ? null : FileIdentity.GetEntry(current, newKey.IsValid ? newKey : null);
            results[i] = new TaggedItem(id, entry, current ?? path, entry == null, tags);
        });

        if (!pathUpdates.IsEmpty)
            lock (_lock)
            {
                using var tx = Begin();
                foreach (var u in pathUpdates)
                    Exec("UPDATE items SET path=@p, volume=@v, file_id=@f WHERE id=@id",
                        ("@p", u.Path), ("@v", (long)u.Key.Volume), ("@f", u.Key.FileId), ("@id", u.Id));
                tx.Commit();
                Touched();
            }
        return results.ToList();
    }

    /// <summary>Removes items whose files no longer exist. Items on drives that are not connected are kept.</summary>
    public int Prune()
    {
        var missing = Query([], TagMatch.Any).Where(i => i.Missing).ToList();
        var removed = 0;
        lock (_lock)
        {
            using var tx = Begin();
            foreach (var m in missing)
            {
                var root = FileIdentity.VolumeRootOf(m.LastKnownPath);
                if (root == null || !Directory.Exists(root)) continue; // drive offline: keep
                removed += Exec("DELETE FROM items WHERE id=@id", ("@id", m.ItemId));
            }
            tx.Commit();
            Touched();
        }
        return removed;
    }

    // ---------- sql helpers ----------

    private SqliteTransaction? _tx;

    private sealed class Tx(TagStore s) : IDisposable
    {
        public void Commit() { s._tx!.Commit(); s._tx.Dispose(); s._tx = null; }
        public void Dispose() { s._tx?.Dispose(); s._tx = null; }
    }

    private Tx Begin()
    {
        _tx = _db.BeginTransaction();
        return new Tx(this);
    }

    private SqliteCommand Cmd(string sql, params (string Name, object Value)[] args)
    {
        var c = _db.CreateCommand();
        c.Transaction = _tx;
        c.CommandText = sql;
        foreach (var (n, v) in args) c.Parameters.AddWithValue(n, v);
        return c;
    }

    private int Exec(string sql, params (string, object)[] args)
    {
        using var c = Cmd(sql, args);
        return c.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var c = Cmd(sql);
        return c.ExecuteScalar();
    }
}
