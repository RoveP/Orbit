using System.Text.Json;
using Orbit.Core;

// tagx: command-line access to the Orbit tag database, for scripts and AI agents.

const string Help = """
tagx - tag files and folders, and find them by tag (shares its database with Orbit)

  Every tag is a value of an attribute: "Squad: Red" (or squad:red) is the value Red of the attribute Squad, and a
  name without an attribute ("Urgent") is a value of the attribute Tags.

  tagx tags [--json]                          List all tags (values) with colors and item counts
  tagx tag <path>... --tag <name>... [--color <c>]
                                              Add tags to files/folders (missing ones, and their attributes, are created)
  tagx untag <path>... --tag <name>...        Remove tags from files/folders
  tagx show <path>... [--json]                Show the tags on files/folders
  tagx find [--tag <name>]... [--attr <name>]... [--any] [--not <name>]... [--under <folder>]
            [--files | --dirs] [--json]       Find items by tag, wherever they are (default: has ALL tags)
  tagx create <name> [--color <c>]            Create a tag
  tagx rename <name> <new-name>               Rename a tag
  tagx color <name> <color>                   Change a tag's color
  tagx delete <name>                          Delete a tag (removes it from every item)
  tagx move <tag> <attribute>                 Move a tag to another attribute (created if needed)
  tagx attrs [--json]                         List attributes and their values
  tagx attr create <name> [--icon <i>]        (each value has its own color: tagx color "Squad: Red" red)
  tagx attr rename <name> <new-name>
  tagx attr icon <name> <icon>                Its values always share its icon
  tagx attr delete <name>                     Delete an attribute and all its values
  tagx convert [--dry-run]                    Turn tags named "Key: Value" (like "Tags: Client: Acme") into values of Key
  tagx search <query> [--limit N] [--json]
                                              Search the whole computer. Windows: Everything's syntax.
                                              Mac (Spotlight): words, -word, ext:pdf;docx, type:file|folder,
                                              size:>10mb, dm:thisweek (or 2026-12, >2026-12-01), content:text,
                                              tag:Work, squad:red;blue, or a kMDItem query
  tagx prune                                  Forget items whose files were deleted
  tagx colors                                 List color names

Paths: '-' reads paths from stdin, one per line. '*' and '?' work in the last part of a path.
Colors: a name from 'tagx colors' or a hex value like #3E63DD. Icons: a file name in Orbit's TagIcons folder (star, bug…).
Filtering: find needs every --tag (--any: one of them). --attr Squad means any value of Squad:
--attr Squad --tag Urgent finds items with some Squad value that are also Urgent.
Database: {0} (override with TAGX_DB).
""";

var json = new JsonSerializerOptions { WriteIndented = true };

try
{
    return Run(args);
}
catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException or TimeoutException
                               or PlatformNotSupportedException)
{
    Console.Error.WriteLine("error: " + ex.Message);
    return 1;
}

int Run(string[] argv)
{
    if (argv.Length == 0 || argv[0] is "-h" or "--help" or "help")
    {
        Console.WriteLine(Help.Replace("{0}", TagStore.DefaultDbPath));
        return 0;
    }
    var cmd = argv[0].ToLowerInvariant();
    var a = Args.Parse(argv.Skip(1));

    if (cmd == "colors")
    {
        foreach (var (n, h) in TagPalette.Colors) Console.WriteLine($"{n,-8} {h}");
        return 0;
    }

    if (cmd == "search") return Search(a).GetAwaiter().GetResult();

    using var store = new TagStore();
    switch (cmd)
    {
        case "tags":
        {
            var tags = store.GetTags();
            if (a.Json) Print(tags.Select(t => new { Name = t.FullName, Attribute = t.AttributeName, Value = t.Name, t.Color, t.Icon, Items = t.Count }));
            else if (tags.Count == 0) Console.WriteLine("(no tags yet)");
            else foreach (var t in tags) Console.WriteLine($"{t.FullName}  {t.Color}  ({t.Count} items)");
            return 0;
        }
        case "create":
        {
            var name = a.Positional.FirstOrDefault() ?? throw new ArgumentException("Give a tag name.");
            var t = store.CreateTag(name, a.Color);
            Console.WriteLine($"Tag '{t.FullName}' ({t.Color})");
            return 0;
        }
        case "tag":
        {
            var paths = ExpandPaths(a.Positional);
            if (a.Tags.Count == 0) throw new ArgumentException("Give at least one --tag.");
            foreach (var name in a.Tags)
            {
                var before = store.GetTags().Count;
                var t = store.CreateTag(name, a.Color);
                var n = store.AddTag(paths, t.Id);
                var created = store.GetTags().Count > before;
                Console.WriteLine($"{(created ? "Created tag '" + t.FullName + "' (" + t.Color + "). " : "")}Tagged {n} new item(s) with '{t.FullName}' ({paths.Count - n} already had it).");
            }
            return 0;
        }
        case "untag":
        {
            var paths = ExpandPaths(a.Positional);
            if (a.Tags.Count == 0) throw new ArgumentException("Give at least one --tag.");
            foreach (var name in a.Tags)
            {
                var t = store.FindTag(name) ?? throw new ArgumentException($"No tag named '{name}'.");
                Console.WriteLine($"Removed '{t.FullName}' from {store.RemoveTag(paths, t.Id)} item(s).");
            }
            return 0;
        }
        case "show":
        {
            var paths = ExpandPaths(a.Positional);
            var rows = paths.Select(p => new
            {
                Path = TagStore.Normalize(p),
                Tags = store.GetTagIds(p).Select(store.GetTag).Where(t => t != null).Select(t => t!.FullName).OrderBy(n => n).ToArray(),
            }).ToList();
            if (a.Json) Print(rows);
            else foreach (var r in rows) Console.WriteLine($"{r.Path}: {(r.Tags.Length == 0 ? "(no tags)" : string.Join(", ", r.Tags))}");
            return 0;
        }
        case "find":
        {
            var include = a.Tags.Select(n => (IReadOnlyCollection<long>)[store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}'.")])
                .Concat(a.Attrs.Select(n => (IReadOnlyCollection<long>)store.GetValues((store.FindAttribute(n) ?? throw new ArgumentException($"No attribute named '{n}'.")).Id).Select(v => v.Id).ToList()))
                .ToList();
            var exclude = a.Not.Select(n => store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}'.")).ToList();
            if (include.Count == 0 && exclude.Count == 0) throw new ArgumentException("Give --tag, --attr and/or --not.");
            var items = store.QueryGroups(include, a.Any ? TagMatch.Any : TagMatch.All, exclude).Where(i => !i.Missing).ToList();
            if (a.Under != null)
            {
                var root = TagStore.Normalize(a.Under);
                if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar; // "/" and "C:\" already do
                items = items.Where(i => i.LastKnownPath.StartsWith(root, FileIdentity.PathComparison)).ToList();
            }
            if (a.FilesOnly) items = items.Where(i => !i.Entry!.IsDirectory).ToList();
            if (a.DirsOnly) items = items.Where(i => i.Entry!.IsDirectory).ToList();
            items = items.OrderBy(i => i.LastKnownPath, FileIdentity.PathComparer).ToList();
            if (a.Json)
                Print(items.Select(i => new
                {
                    Path = i.LastKnownPath,
                    Type = i.Entry!.IsDirectory ? "folder" : "file",
                    Size = i.Entry.IsDirectory ? (long?)null : i.Entry.Size,
                    Modified = i.Entry.Modified,
                    Tags = i.TagIds.Select(store.GetTag).Where(t => t != null).Select(t => t!.FullName).OrderBy(n => n).ToArray(),
                }));
            else if (items.Count == 0) Console.WriteLine("(nothing found)");
            else foreach (var i in items) Console.WriteLine(i.LastKnownPath + (i.Entry!.IsDirectory ? Path.DirectorySeparatorChar.ToString() : ""));
            return 0;
        }
        case "rename":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: tagx rename <name> <new-name>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            store.RenameTag(t.Id, a.Positional[1]);
            Console.WriteLine($"Renamed '{t.FullName}' to '{store.GetTag(t.Id)!.FullName}'.");
            return 0;
        }
        case "color":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: tagx color <name> <color>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            store.SetTagColor(t.Id, a.Positional[1]);
            Console.WriteLine($"'{t.FullName}' is now {TagPalette.Parse(a.Positional[1])}.");
            return 0;
        }
        case "icon":
            throw new ArgumentException("A tag uses its attribute's icon: tagx attr icon <attribute> <icon>");
        case "move":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: tagx move <tag> <attribute>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            var to = a.Positional[1];
            if (to.Equals("none", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Every tag belongs to an attribute. To make it a loose tag again: tagx move \"{t.FullName}\" {TagStore.DefaultAttribute}");
            store.SetTagAttribute(t.Id, (store.FindAttribute(to) ?? store.CreateAttribute(to)).Id);
            Console.WriteLine($"'{t.FullName}' is now '{store.GetTag(t.Id)!.FullName}'.");
            return 0;
        }
        case "attrs":
        {
            var attrs = store.GetAttributes();
            if (a.Json) Print(attrs.Select(x => new { x.Name, x.Icon, Values = store.GetValues(x.Id).Select(v => new { v.Name, v.Color, Items = v.Count }) }));
            else if (attrs.Count == 0) Console.WriteLine("(no attributes yet)");
            else foreach (var x in attrs)
                Console.WriteLine($"{x.Name}  {x.Icon}: " + string.Join(", ", store.GetValues(x.Id).Select(v => $"{v.Name} {v.Color} ({v.Count})")));
            return 0;
        }
        case "attr":
            return Attr(store, a);
        case "convert":
        {
            var todo = store.ColonTags();
            if (todo.Count == 0) { Console.WriteLine("No tags named \"Key: Value\" to convert."); return 0; }
            foreach (var (t, attr, value) in todo) Console.WriteLine($"{t.FullName}  ->  attribute '{attr}', value '{value}'");
            if (a.DryRun) { Console.WriteLine($"(dry run: {todo.Count} tag(s) would be converted)"); return 0; }
            Console.WriteLine($"Converted {store.ConvertColonTags()} tag(s). Backup: {store.DbPath}.before-convert");
            return 0;
        }
        case "delete":
        {
            var name = a.Positional.FirstOrDefault() ?? throw new ArgumentException("Give a tag name.");
            var t = store.FindTag(name) ?? throw new ArgumentException($"No tag named '{name}'.");
            store.DeleteTag(t.Id);
            Console.WriteLine($"Deleted tag '{t.FullName}' (was on {t.Count} item(s)). Files were not touched.");
            return 0;
        }
        case "prune":
            Console.WriteLine($"Forgot {store.Prune()} deleted item(s).");
            return 0;
        default:
            Console.Error.WriteLine($"Unknown command '{cmd}'. Run 'tagx --help'.");
            return 2;
    }
}

int Attr(TagStore store, Args a)
{
    var sub = a.Positional.FirstOrDefault()?.ToLowerInvariant() ?? throw new ArgumentException("Usage: tagx attr create|rename|icon|delete <name> ...");
    var name = a.Positional.ElementAtOrDefault(1) ?? throw new ArgumentException("Give an attribute name.");
    if (sub == "create")
    {
        var created = store.CreateAttribute(name, a.Icon ?? "orb");
        Console.WriteLine($"Attribute '{created.Name}' ({created.Icon})");
        return 0;
    }
    var x = store.FindAttribute(name) ?? throw new ArgumentException($"No attribute named '{name}'.");
    var arg = a.Positional.ElementAtOrDefault(2);
    switch (sub)
    {
        case "rename": store.RenameAttribute(x.Id, arg ?? throw new ArgumentException("Give the new name.")); Console.WriteLine($"Renamed '{x.Name}' to '{arg}'."); break;
        case "icon": store.SetAttributeIcon(x.Id, arg ?? throw new ArgumentException("Give an icon.")); Console.WriteLine($"'{x.Name}' and its values now have the icon {arg}."); break;
        case "delete":
            var values = store.GetValues(x.Id);
            store.DeleteAttribute(x.Id);
            Console.WriteLine($"Deleted attribute '{x.Name}' and its {values.Count} value(s). Files were not touched.");
            break;
        default: throw new ArgumentException($"Unknown: tagx attr {sub}");
    }
    return 0;
}

async Task<int> Search(Args a)
{
    var q = string.Join(" ", a.Positional);
    if (q.Length == 0) throw new ArgumentException("Give a search query.");
    // Only the Mac search knows tag terms; Everything's own syntax has none.
    using var store = OperatingSystem.IsMacOS() ? new TagStore() : null;
    var r = await FileSearch.SearchAsync(q, a.Limit, tags: store);
    if (a.Json) Print(new { Total = r.TotalCount, Items = r.Items.Select(i => new { Path = i.FullPath, Type = i.IsDirectory ? "folder" : "file", Size = i.IsDirectory ? (long?)null : i.Size, i.Modified }) });
    else
    {
        foreach (var i in r.Items) Console.WriteLine(i.FullPath);
        if (r.TotalCount > r.Items.Count) Console.WriteLine($"... {r.TotalCount - r.Items.Count} more (use --limit)");
    }
    return 0;
}

void Print(object o) => Console.WriteLine(JsonSerializer.Serialize(o, json));

static List<string> ExpandPaths(List<string> raw)
{
    if (raw.Count == 0) throw new ArgumentException("Give at least one path (or '-' to read paths from stdin).");
    var result = new List<string>();
    foreach (var r in raw)
    {
        if (r == "-")
        {
            string? line;
            while ((line = Console.In.ReadLine()) != null)
                if (line.Trim().Trim('"') is { Length: > 0 } l) result.Add(l);
            continue;
        }
        var p = r.Trim('"');
        var name = Path.GetFileName(p);
        if (name.IndexOfAny(['*', '?']) >= 0)
        {
            var dir = Path.GetDirectoryName(p);
            dir = string.IsNullOrEmpty(dir) ? "." : dir;
            var matches = Directory.EnumerateFileSystemEntries(dir, name).ToList();
            if (matches.Count == 0) throw new FileNotFoundException($"Nothing matches {p}");
            result.AddRange(matches);
        }
        else result.Add(p);
    }
    foreach (var p in result)
        if (!File.Exists(p) && !Directory.Exists(p)) throw new FileNotFoundException($"Not found: {p}");
    return result;
}

sealed class Args
{
    public List<string> Positional { get; } = [];
    public List<string> Tags { get; } = [];
    public List<string> Not { get; } = [];
    public List<string> Attrs { get; } = [];
    public string? Color { get; private set; }
    public string? Icon { get; private set; }
    public string? Under { get; private set; }
    public bool Json { get; private set; }
    public bool Any { get; private set; }
    public bool DryRun { get; private set; }
    public bool FilesOnly { get; private set; }
    public bool DirsOnly { get; private set; }
    public int Limit { get; private set; } = 200;

    public static Args Parse(IEnumerable<string> argv)
    {
        var a = new Args();
        var e = argv.GetEnumerator();
        string Next(string flag) => e.MoveNext() ? e.Current : throw new ArgumentException($"{flag} needs a value.");
        while (e.MoveNext())
        {
            switch (e.Current)
            {
                case "--tag" or "-t": a.Tags.Add(Next("--tag")); break;
                case "--not": a.Not.Add(Next("--not")); break;
                case "--attr": a.Attrs.Add(Next("--attr")); break;
                case "--color" or "-c": a.Color = Next("--color"); break;
                case "--icon": a.Icon = Next("--icon"); break;
                case "--under": a.Under = Next("--under"); break;
                case "--limit": a.Limit = int.Parse(Next("--limit")); break;
                case "--json": a.Json = true; break;
                case "--any": a.Any = true; break;
                case "--dry-run": a.DryRun = true; break;
                case "--all": a.Any = false; break;
                case "--files": a.FilesOnly = true; break;
                case "--dirs" or "--folders": a.DirsOnly = true; break;
                default:
                    if (e.Current.StartsWith("--") ) throw new ArgumentException($"Unknown option {e.Current}.");
                    a.Positional.Add(e.Current);
                    break;
            }
        }
        if (a.Color != null && TagPalette.Parse(a.Color) == null) throw new ArgumentException($"Unknown color '{a.Color}'. Run 'tagx colors'.");
        return a;
    }
}
