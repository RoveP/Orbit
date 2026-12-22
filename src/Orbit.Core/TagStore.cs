using Microsoft.Data.Sqlite;

namespace Orbit.Core;

/// <summary>
/// A value of an attribute (Squad: Red). <see cref="Name"/> is the value ("Red"), <see cref="FullName"/> includes the
/// attribute. Every tag belongs to an attribute; loose ones go in the attribute Tags (Tags: Urgent).
/// (<see cref="AttributeId"/> is only null while an old database is being upgraded.)
/// </summary>
public sealed record Tag(long Id, string Name, string Color, string Icon, int Count, long? AttributeId = null, string? AttributeName = null)
{
    public string FullName => AttributeName == null ? Name : $"{AttributeName}: {Name}";
}

/// <summary>
/// A group of values, like Squad (Red, Blue, Green). A file can have several values of the same attribute. The attribute
/// decides the icon (all its values have it); each value has its own color. (<see cref="Color"/> is unused, kept for old databases.)
/// </summary>
public sealed record TagAttribute(long Id, string Name, string Color, string Icon);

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
/// The tag database. Shared by the app and the orbitx command-line tool; safe to use from both at once.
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
    private Dictionary<long, TagAttribute> _attributes = new();

    public string DbPath { get; }

    public static string DefaultDbPath =>
        Environment.GetEnvironmentVariable("ORBIT_DB") is { Length: > 0 } p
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
            CREATE TABLE IF NOT EXISTS orbits(
                id TEXT PRIMARY KEY,
                json TEXT NOT NULL,
                position INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS rules(
                id TEXT PRIMARY KEY,
                json TEXT NOT NULL,
                position INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS attributes(
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                color TEXT NOT NULL,
                icon TEXT NOT NULL DEFAULT 'orb',
                created TEXT NOT NULL DEFAULT (datetime('now')));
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
        MigrateToAttributes();
        MigrateToTagsAttribute();
    }

    /// <summary>The attribute for loose tags, created with every new database (it can be deleted).</summary>
    public const string DefaultAttribute = "Tags";

    /// <summary>
    /// Version 2: no more plain tags. A new database starts with the attribute Tags (icon "tag"), and the plain tags of an
    /// older one become its values, keeping their colors and files (their own
    /// icons give way to Tags'). Backed up first (tags.db.before-tags) when there are plain tags.
    /// </summary>
    private void MigrateToTagsAttribute()
    {
        if ((long)Scalar("PRAGMA user_version")! >= 2) return;
        if ((long)Scalar("SELECT COUNT(*) FROM tags WHERE attribute_id IS NULL")! > 0)
        {
            var backup = DbPath + ".before-tags";
            if (!File.Exists(backup)) Exec("VACUUM INTO @p", ("@p", backup));
        }
        Exec("BEGIN IMMEDIATE");
        try
        {
            if ((long)Scalar("PRAGMA user_version")! < 2) // another process may have done it while we waited
            {
                long id;
                using (var find = Cmd("SELECT id FROM attributes WHERE name=@n", ("@n", DefaultAttribute)))
                    if (find.ExecuteScalar() is long found) id = found;
                    else
                    {
                        using var ins = Cmd("INSERT INTO attributes(name, color, icon) VALUES(@n, '#8B8D98', 'tag') RETURNING id", ("@n", DefaultAttribute));
                        id = (long)ins.ExecuteScalar()!;
                    }
                Exec("UPDATE tags SET attribute_id=@a, icon=(SELECT icon FROM attributes WHERE id=@a) WHERE attribute_id IS NULL", ("@a", id));
                Exec("PRAGMA user_version=2");
            }
            Exec("COMMIT");
        }
        catch { Exec("ROLLBACK"); throw; }
    }

    /// <summary>
    /// Version 1: tags can belong to an attribute, so a name only has to be unique within its attribute ("Red" can be in
    /// Squad and in Team). SQLite can't drop the old UNIQUE(name), so the tags table is rebuilt, keeping every id and link.
    /// The database is backed up first (tags.db.before-attributes). Safe when Orbit and orbitx open it at the same time.
    /// </summary>
    private void MigrateToAttributes()
    {
        if ((long)Scalar("PRAGMA user_version")! >= 1) return;
        var hasTags = (long)Scalar("SELECT COUNT(*) FROM tags")! > 0;
        if (hasTags)
        {
            var backup = DbPath + ".before-attributes";
            if (!File.Exists(backup)) Exec("VACUUM INTO @p", ("@p", backup));
        }
        Exec("PRAGMA foreign_keys=OFF"); // or dropping the old table would delete every link in item_tags
        try
        {
            Exec("BEGIN IMMEDIATE");
            try
            {
                if ((long)Scalar("PRAGMA user_version")! < 1) // another process may have done it while we waited
                {
                    Exec("""
                        CREATE TABLE tags_new(
                            id INTEGER PRIMARY KEY,
                            name TEXT NOT NULL COLLATE NOCASE,
                            color TEXT NOT NULL,
                            created TEXT NOT NULL DEFAULT (datetime('now')),
                            icon TEXT NOT NULL DEFAULT 'orb',
                            attribute_id INTEGER REFERENCES attributes(id) ON DELETE CASCADE);
                        INSERT INTO tags_new(id, name, color, created, icon) SELECT id, name, color, created, icon FROM tags;
                        DROP TABLE tags;
                        ALTER TABLE tags_new RENAME TO tags;
                        CREATE UNIQUE INDEX ux_tags_name ON tags(IFNULL(attribute_id, 0), name COLLATE NOCASE);
                        CREATE INDEX ix_tags_attribute ON tags(attribute_id);
                        PRAGMA user_version=1;
                        """);
                }
                Exec("COMMIT");
            }
            catch { Exec("ROLLBACK"); throw; }
        }
        finally { Exec("PRAGMA foreign_keys=ON"); }
    }

    public void Dispose() => _db.Dispose();

    // ---------- change detection ----------

    /// <summary>True when the database was changed by another process (e.g. orbitx) since last check.</summary>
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
        using (var cmd = Cmd("SELECT t.id, t.name, t.color, t.icon, (SELECT COUNT(*) FROM item_tags it JOIN items i ON i.id = it.item_id WHERE it.tag_id = t.id AND " + NotRecycled + "), t.attribute_id, a.name FROM tags t LEFT JOIN attributes a ON a.id = t.attribute_id"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                tags[r.GetInt64(0)] = new Tag(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4),
                    r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(6) ? null : r.GetString(6));
        var attributes = new Dictionary<long, TagAttribute>();
        using (var cmd = Cmd("SELECT id, name, color, icon FROM attributes"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) attributes[r.GetInt64(0)] = new TagAttribute(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));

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
        _tags = tags; _attributes = attributes; _byKey = byKey; _byPath = byPath;
        _dirty = false;
    }

    private void Touched() { _dirty = true; _seenDataVersion = (long)Scalar("PRAGMA data_version")!; }

    // ---------- tags ----------

    public IReadOnlyList<Tag> GetTags()
    {
        lock (_lock) { EnsureCache(); return _tags.Values.OrderBy(t => t.FullName, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public Tag? GetTag(long id) { lock (_lock) { EnsureCache(); return _tags.GetValueOrDefault(id); } }

    /// <summary>
    /// Finds a value by what someone typed: "Squad: Red" (or "squad:red"), a value of Tags by its name ("Urgent", also older
    /// ones with a colon like "Client: Acme"), or any value's name alone ("Red") when only one attribute has a value with that name.
    /// </summary>
    public Tag? FindTag(string name)
    {
        name = name.Trim();
        lock (_lock)
        {
            EnsureCache();
            if (SplitAttribute(name) is var (attr, value))
            {
                var v = _tags.Values.FirstOrDefault(t => t.AttributeName != null && t.AttributeName.Equals(attr, StringComparison.OrdinalIgnoreCase)
                                                        && t.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (v != null) return v;
            }
            var loose = _tags.Values.FirstOrDefault(t => DefaultAttribute.Equals(t.AttributeName, StringComparison.OrdinalIgnoreCase) && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (loose != null) return loose;
            var values = _tags.Values.Where(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            return values.Count == 1 ? values[0] : null;
        }
    }

    /// <summary>"Squad: Red" or "squad:red" → ("Squad", "Red"); null when there's no colon with text on both sides.</summary>
    public static (string Attribute, string Value)? SplitAttribute(string name)
    {
        var colon = name.IndexOf(':');
        if (colon <= 0) return null;
        var a = name[..colon].Trim();
        var v = name[(colon + 1)..].Trim();
        return a.Length == 0 || v.Length == 0 ? null : (a, v);
    }

    /// <summary>
    /// Creates a value, or returns the existing one. "Squad: Red" makes Red a value of the attribute Squad (created too if
    /// needed, with <paramref name="icon"/>); a name without an attribute ("Urgent") is a value of Tags (created if it was deleted).
    /// </summary>
    public Tag CreateTag(string name, string? color = null, string? icon = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Name cannot be empty.");
        lock (_lock)
        {
            EnsureCache();
            if (SplitAttribute(name) is var (attrName, value))
            {
                var attr = FindAttribute(attrName) ?? CreateAttribute(attrName, icon ?? "orb");
                return CreateValue(attr.Id, value, color);
            }
            var tags = FindAttribute(DefaultAttribute) ?? CreateAttribute(DefaultAttribute, "tag");
            return CreateValue(tags.Id, name, color);
        }
    }

    /// <summary>Creates a value of an attribute (or returns it if it exists). It has the attribute's icon, and its own color: the one given, or one its siblings use least.</summary>
    public Tag CreateValue(long attributeId, string value, string? color = null)
    {
        value = value.Trim();
        if (value.Length == 0) throw new ArgumentException("Value cannot be empty.");
        lock (_lock)
        {
            EnsureCache();
            var attr = _attributes.GetValueOrDefault(attributeId) ?? throw new ArgumentException("No such attribute.");
            var existing = _tags.Values.FirstOrDefault(t => t.AttributeId == attributeId && t.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;
            return Insert(value, TagPalette.Parse(color) ?? NextColor(attributeId), attr.Icon, attr);
        }
    }

    private Tag Insert(string name, string color, string icon, TagAttribute attr)
    {
        using var cmd = Cmd("INSERT INTO tags(name, color, icon, attribute_id) VALUES(@n, @c, @i, @a) RETURNING id",
            ("@n", name), ("@c", color), ("@i", icon), ("@a", attr.Id));
        var id = (long)cmd.ExecuteScalar()!;
        Touched();
        return new Tag(id, name, color, icon, 0, attr.Id, attr.Name);
    }

    /// <summary>The palette color least used by the values of <paramref name="attributeId"/>.</summary>
    private string NextColor(long attributeId)
    {
        EnsureCache();
        var used = _tags.Values.Where(t => t.AttributeId == attributeId).Select(t => t.Color)
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return TagPalette.Colors.OrderBy(c => used.GetValueOrDefault(c.Hex)).First().Hex;
    }

    /// <summary>Renames a tag (for a value: the value part, "Red"). Names only clash within the same attribute.</summary>
    public void RenameTag(long id, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("Name cannot be empty.");
        lock (_lock)
        {
            EnsureCache();
            var tag = _tags.GetValueOrDefault(id) ?? throw new ArgumentException("No such tag.");
            var clash = _tags.Values.FirstOrDefault(t => t.Id != id && t.AttributeId == tag.AttributeId && t.Name.Equals(newName, StringComparison.OrdinalIgnoreCase));
            if (clash != null) throw new InvalidOperationException($"'{clash.FullName}' already exists.");
            Exec("UPDATE tags SET name=@n WHERE id=@id", ("@n", newName), ("@id", id));
            Touched();
        }
    }

    /// <summary>Moves a value to another attribute (it takes that attribute's icon), keeping its files and color.</summary>
    public void SetTagAttribute(long id, long attributeId)
    {
        lock (_lock)
        {
            EnsureCache();
            var tag = _tags.GetValueOrDefault(id) ?? throw new ArgumentException("No such value.");
            var attr = _attributes.GetValueOrDefault(attributeId) ?? throw new ArgumentException("No such attribute.");
            var clash = _tags.Values.FirstOrDefault(t => t.Id != id && t.AttributeId == attributeId && t.Name.Equals(tag.Name, StringComparison.OrdinalIgnoreCase));
            if (clash != null) throw new InvalidOperationException($"'{clash.FullName}' already exists.");
            Exec("UPDATE tags SET attribute_id=@a, icon=@i WHERE id=@id", ("@a", attributeId), ("@i", attr.Icon), ("@id", id));
            Touched();
        }
    }

    public void SetTagColor(long id, string color)
    {
        var hex = TagPalette.Parse(color) ?? throw new ArgumentException($"Unknown color '{color}'.");
        lock (_lock) { Exec("UPDATE tags SET color=@c WHERE id=@id", ("@c", hex), ("@id", id)); Touched(); }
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

    // ---------- converting "Key: Value" tags ----------

    /// <summary>Values named like "Client: Acme" (from the days of plain tags) that could become a value (Acme) of an attribute (Client).</summary>
    public List<(Tag Tag, string Attribute, string Value)> ColonTags()
    {
        lock (_lock)
        {
            EnsureCache();
            return _tags.Values
                .Select(t => (Tag: t, Split: SplitAttribute(t.Name)))
                .Where(x => x.Split is var (a, _) && !ReservedAttributeNames.Contains(a, StringComparer.OrdinalIgnoreCase) && !a.Equals(x.Tag.AttributeName, StringComparison.OrdinalIgnoreCase))
                .Select(x => (x.Tag, x.Split!.Value.Attribute, x.Split.Value.Value))
                .OrderBy(x => x.Attribute, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Turns every "Key: Value" value (see <see cref="ColonTags"/>) into a value of the attribute Key, keeping its items and
    /// color. A new attribute takes the icon of its first tag. If the value already exists, the two are merged.
    /// Backs up the database first (tags.db.before-convert). Returns how many tags were converted.
    /// </summary>
    public int ConvertColonTags()
    {
        var todo = ColonTags();
        if (todo.Count == 0) return 0;
        lock (_lock)
        {
            var backup = DbPath + ".before-convert";
            if (File.Exists(backup)) File.Delete(backup);
            Exec("VACUUM INTO @p", ("@p", backup));
            using var tx = Begin();
            var attrs = new Dictionary<string, (long Id, string Icon)>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in _attributes.Values) attrs[a.Name] = (a.Id, a.Icon);
            foreach (var (tag, attrName, value) in todo)
            {
                if (!attrs.TryGetValue(attrName, out var attr))
                {
                    var icon = tag.Icon is "●" or "" ? "orb" : tag.Icon;
                    using var ins = Cmd("INSERT INTO attributes(name, color, icon) VALUES(@n, @c, @i) RETURNING id", ("@n", attrName), ("@c", "#8B8D98"), ("@i", icon));
                    attrs[attrName] = attr = ((long)ins.ExecuteScalar()!, icon);
                }
                using var find = Cmd("SELECT id FROM tags WHERE attribute_id=@a AND name=@n", ("@a", attr.Id), ("@n", value));
                if (find.ExecuteScalar() is long existing)
                {
                    // Already a value: give it this tag's items, then drop this tag.
                    Exec("INSERT OR IGNORE INTO item_tags(item_id, tag_id) SELECT item_id, @to FROM item_tags WHERE tag_id=@from", ("@to", existing), ("@from", tag.Id));
                    Exec("DELETE FROM tags WHERE id=@id", ("@id", tag.Id));
                }
                else Exec("UPDATE tags SET name=@n, attribute_id=@a, icon=@i WHERE id=@id", ("@n", value), ("@a", attr.Id), ("@i", attr.Icon), ("@id", tag.Id));
            }
            tx.Commit();
            Touched();
        }
        return todo.Count;
    }

    // ---------- attributes ----------

    /// <summary>Names the search box already uses (ext:, size:, …), so an attribute can't be called that.</summary>
    public static readonly string[] ReservedAttributeNames =
        ["tag", "ext", "type", "kind", "folder", "file", "size", "dm", "datemodified", "modified", "content", "text"];

    public IReadOnlyList<TagAttribute> GetAttributes()
    {
        lock (_lock) { EnsureCache(); return _attributes.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public TagAttribute? GetAttribute(long id) { lock (_lock) { EnsureCache(); return _attributes.GetValueOrDefault(id); } }

    public TagAttribute? FindAttribute(string name)
    {
        lock (_lock) { EnsureCache(); return _attributes.Values.FirstOrDefault(a => a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)); }
    }

    /// <summary>The values of an attribute (its tags), by name.</summary>
    public IReadOnlyList<Tag> GetValues(long attributeId)
    {
        lock (_lock) { EnsureCache(); return _tags.Values.Where(t => t.AttributeId == attributeId).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    /// <summary>Creates an attribute, or returns the existing one with that name.</summary>
    public TagAttribute CreateAttribute(string name, string icon = "orb")
    {
        name = CheckAttributeName(name);
        lock (_lock)
        {
            if (FindAttribute(name) is { } existing) return existing;
            const string color = "#8B8D98"; // unused: values have their own colors
            using var cmd = Cmd("INSERT INTO attributes(name, color, icon) VALUES(@n, @c, @i) RETURNING id", ("@n", name), ("@c", color), ("@i", icon));
            var id = (long)cmd.ExecuteScalar()!;
            Touched();
            return new TagAttribute(id, name, color, icon);
        }
    }

    private static string CheckAttributeName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Attribute name cannot be empty.");
        if (name.Contains(':')) throw new ArgumentException("An attribute name can't contain ':'.");
        if (ReservedAttributeNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"'{name}' is a search word ({name}:…), so it can't be an attribute name.");
        return name;
    }

    public void RenameAttribute(long id, string newName)
    {
        newName = CheckAttributeName(newName);
        lock (_lock)
        {
            var clash = FindAttribute(newName);
            if (clash != null && clash.Id != id) throw new InvalidOperationException($"An attribute named '{clash.Name}' already exists.");
            Exec("UPDATE attributes SET name=@n WHERE id=@id", ("@n", newName), ("@id", id));
            Touched();
        }
    }

    /// <summary>Changes an attribute's icon, and so that of all its values.</summary>
    public void SetAttributeIcon(long id, string icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) icon = "orb";
        lock (_lock)
        {
            if (GetAttribute(id) == null) throw new ArgumentException("No such attribute.");
            Exec("UPDATE tags SET icon=@i WHERE attribute_id=@id", ("@i", icon), ("@id", id));
            Exec("UPDATE attributes SET icon=@i WHERE id=@id", ("@i", icon), ("@id", id));
            Touched();
        }
    }

    /// <summary>Deletes an attribute and all its values (removing them from every item). Files aren't touched.</summary>
    public void DeleteAttribute(long id)
    {
        lock (_lock)
        {
            Exec("DELETE FROM attributes WHERE id=@id", ("@id", id)); // its tags go with it (ON DELETE CASCADE)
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
    public List<TaggedItem> Query(IReadOnlyCollection<long> include, TagMatch match, IReadOnlyCollection<long>? exclude = null) =>
        QueryGroups(include.Distinct().Select(id => (IReadOnlyCollection<long>)[id]).ToList(), match, exclude);

    /// <summary>
    /// Every item that matches the filter, wherever it is now. Each group is "has any of these values" (one value, or all
    /// the values of an attribute): All needs every group, Any at least one. Moved items are found by file id and their stored path updated.
    /// </summary>
    public List<TaggedItem> QueryGroups(IReadOnlyList<IReadOnlyCollection<long>> include, TagMatch match, IReadOnlyCollection<long>? exclude = null)
    {
        exclude ??= [];
        include = include.Where(g => g.Count > 0).ToList();
        var rows = new List<(long Id, FileKey Key, string Path, long[] Tags)>();
        lock (_lock)
        {
            var where = new List<string>();
            var args = new List<(string, object)>();
            if (include.Count > 0)
            {
                // All: every group (Red + Black = both). Any: at least one value of any group.
                var n = 0;
                string List(IEnumerable<long> ids) => string.Join(",", ids.Select(t => { var p = $"@i{n++}"; args.Add((p, t)); return p; }));
                var groups = match == TagMatch.All ? include.Select(g => g.Distinct().ToList()) : [include.SelectMany(g => g).Distinct().ToList()];
                foreach (var g in groups)
                    where.Add($"i.id IN (SELECT item_id FROM item_tags WHERE tag_id IN ({List(g)}))");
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
        if (!pathUpdates.IsEmpty) PathsUpdated?.Invoke(); // counts may differ now (moved into or out of the Recycle Bin)
        // Recycled items keep their file id, so they resolve to C:\$Recycle.Bin\...: leave them out, but keep their tags for
        // when they're restored.
        return results.Where(r => !IsInRecycleBin(r.LastKnownPath)).ToList();
    }

    /// <summary>A query found items moved, renamed or recycled and stored their new paths. Raised on the querying thread.</summary>
    public event Action? PathsUpdated;

    /// <summary>
    /// True for paths inside a drive's Recycle Bin (X:\$Recycle.Bin\...), or on macOS the Trash (~/.Trash/..., or
    /// /Volumes/X/.Trashes/... on other drives).
    /// </summary>
    public static bool IsInRecycleBin(string path) => OperatingSystem.IsWindows()
        ? path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)
        : path.Contains("/.Trash/", FileIdentity.PathComparison) || path.Contains("/.Trashes/", FileIdentity.PathComparison);

    /// <summary>The same test in SQL, on items i: counts leave out what is in the Recycle Bin or Trash.</summary>
    private static readonly string NotRecycled = OperatingSystem.IsWindows()
        ? @"i.path NOT LIKE '%\$Recycle.Bin\%'"
        : "i.path NOT LIKE '%/.Trash/%' AND i.path NOT LIKE '%/.Trashes/%'";

    /// <summary>Forgets these items (by id) and their tags. Returns how many there were.</summary>
    public int ForgetItems(IEnumerable<long> ids)
    {
        var removed = 0;
        lock (_lock)
        {
            using var tx = Begin();
            foreach (var id in ids) removed += Exec("DELETE FROM items WHERE id=@id", ("@id", id));
            tx.Commit();
            Touched();
        }
        return removed;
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

    // ---------- orbits ----------

    /// <summary>Every Orbit, in sidebar order.</summary>
    public List<OrbitDef> GetOrbits()
    {
        lock (_lock)
        {
            var list = new List<OrbitDef>();
            using var cmd = Cmd("SELECT json FROM orbits ORDER BY position, rowid");
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (OrbitDef.FromJson(r.GetString(0)) is { } o) list.Add(o);
            return list;
        }
    }

    /// <summary>Saves an Orbit (a new one gets an id and goes last). Returns it as saved.</summary>
    public OrbitDef SaveOrbit(OrbitDef orbit)
    {
        if (string.IsNullOrWhiteSpace(orbit.Name)) throw new ArgumentException("An Orbit needs a name.");
        orbit = orbit with { Id = string.IsNullOrEmpty(orbit.Id) ? Guid.NewGuid().ToString("N")[..10] : orbit.Id, Name = orbit.Name.Trim() };
        lock (_lock)
        {
            Exec("""
                INSERT INTO orbits(id, json, position) VALUES(@id, @json, (SELECT COALESCE(MAX(position), 0) + 1 FROM orbits))
                ON CONFLICT(id) DO UPDATE SET json = excluded.json
                """, ("@id", orbit.Id), ("@json", orbit.ToJson()));
            Touched();
        }
        return orbit;
    }

    /// <summary>Puts the Orbits in this order (ids not listed keep their place after them).</summary>
    public void SetOrbitOrder(IReadOnlyList<string> ids)
    {
        lock (_lock)
        {
            using var tx = Begin();
            for (var i = 0; i < ids.Count; i++) Exec("UPDATE orbits SET position=@p WHERE id=@id", ("@p", i + 1), ("@id", ids[i]));
            tx.Commit();
            Touched();
        }
    }

    public bool DeleteOrbit(string id)
    {
        lock (_lock)
        {
            var n = Exec("DELETE FROM orbits WHERE id = @id", ("@id", id));
            Touched();
            return n > 0;
        }
    }

    // ---------- rules ----------

    /// <summary>Every folder rule, in the order they were made.</summary>
    public List<RuleDef> GetRules()
    {
        lock (_lock)
        {
            var list = new List<RuleDef>();
            using var cmd = Cmd("SELECT json FROM rules ORDER BY position, rowid");
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (RuleDef.FromJson(r.GetString(0)) is { } rule) list.Add(rule);
            return list;
        }
    }

    /// <summary>Saves a rule (a new one gets an id). Returns it as saved.</summary>
    public RuleDef SaveRule(RuleDef rule)
    {
        if (rule.Values.Length == 0) throw new ArgumentException("A rule needs at least one value.");
        rule = rule with
        {
            Id = string.IsNullOrEmpty(rule.Id) ? Guid.NewGuid().ToString("N")[..10] : rule.Id,
            Folder = RuleDef.CleanFolder(rule.Folder),
        };
        lock (_lock)
        {
            Exec("""
                INSERT INTO rules(id, json, position) VALUES(@id, @json, (SELECT COALESCE(MAX(position), 0) + 1 FROM rules))
                ON CONFLICT(id) DO UPDATE SET json = excluded.json
                """, ("@id", rule.Id), ("@json", rule.ToJson()));
            Touched();
        }
        return rule;
    }

    /// <summary>Deletes a rule by id (or the start of one). Returns whether there was one.</summary>
    public bool DeleteRule(string id)
    {
        lock (_lock)
        {
            var n = Exec("DELETE FROM rules WHERE id = @id", ("@id", id));
            Touched();
            return n > 0;
        }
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
