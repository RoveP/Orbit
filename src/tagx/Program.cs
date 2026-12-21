using System.Text.Json;
using Orbit.Core;

// tagx: command-line access to the Orbit tag database, for scripts and AI agents.

const string Help = """
tagx - tag files and folders, and find them by tag (shares its database with Orbit)

  tagx tags [--json]                          List all tags with colors and item counts
  tagx tag <path>... --tag <name>... [--color <c>]
                                              Add tags to files/folders (missing tags are created)
  tagx untag <path>... --tag <name>...        Remove tags from files/folders
  tagx show <path>... [--json]                Show the tags on files/folders
  tagx find [--tag <name>]... [--any] [--not <name>]... [--under <folder>]
            [--files | --dirs] [--json]       Find items by tag, wherever they are (default: has ALL tags)
  tagx create <name> [--color <c>]            Create a tag
  tagx rename <name> <new-name>               Rename a tag
  tagx color <name> <color>                   Change a tag's color
  tagx delete <name>                          Delete a tag (removes it from every item)
  tagx search <query> [--limit N] [--json]
                                              Search the whole computer (Everything on Windows,
                                              Spotlight on Mac: words, ext:, type: or a kMDItem query)
  tagx prune                                  Forget items whose files were deleted
  tagx colors                                 List color names

Paths: '-' reads paths from stdin, one per line. '*' and '?' work in the last part of a path.
Colors: a name from 'tagx colors' or a hex value like #3E63DD.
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
            if (a.Json) Print(tags.Select(t => new { t.Name, t.Color, Items = t.Count }));
            else if (tags.Count == 0) Console.WriteLine("(no tags yet)");
            else foreach (var t in tags) Console.WriteLine($"{t.Name}  {t.Color}  ({t.Count} items)");
            return 0;
        }
        case "create":
        {
            var name = a.Positional.FirstOrDefault() ?? throw new ArgumentException("Give a tag name.");
            var t = store.CreateTag(name, a.Color);
            Console.WriteLine($"Tag '{t.Name}' ({t.Color})");
            return 0;
        }
        case "tag":
        {
            var paths = ExpandPaths(a.Positional);
            if (a.Tags.Count == 0) throw new ArgumentException("Give at least one --tag.");
            foreach (var name in a.Tags)
            {
                var existed = store.FindTag(name) != null;
                var t = store.CreateTag(name, a.Color);
                var n = store.AddTag(paths, t.Id);
                Console.WriteLine($"{(existed ? "" : "Created tag '" + t.Name + "' (" + t.Color + "). ")}Tagged {n} new item(s) with '{t.Name}' ({paths.Count - n} already had it).");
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
                Console.WriteLine($"Removed '{t.Name}' from {store.RemoveTag(paths, t.Id)} item(s).");
            }
            return 0;
        }
        case "show":
        {
            var paths = ExpandPaths(a.Positional);
            var rows = paths.Select(p => new
            {
                Path = TagStore.Normalize(p),
                Tags = store.GetTagIds(p).Select(store.GetTag).Where(t => t != null).Select(t => t!.Name).OrderBy(n => n).ToArray(),
            }).ToList();
            if (a.Json) Print(rows);
            else foreach (var r in rows) Console.WriteLine($"{r.Path}: {(r.Tags.Length == 0 ? "(no tags)" : string.Join(", ", r.Tags))}");
            return 0;
        }
        case "find":
        {
            var include = a.Tags.Select(n => store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}'.")).ToList();
            var exclude = a.Not.Select(n => store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}'.")).ToList();
            if (include.Count == 0 && exclude.Count == 0) throw new ArgumentException("Give --tag and/or --not.");
            var items = store.Query(include, a.Any ? TagMatch.Any : TagMatch.All, exclude).Where(i => !i.Missing).ToList();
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
                    Tags = i.TagIds.Select(store.GetTag).Where(t => t != null).Select(t => t!.Name).OrderBy(n => n).ToArray(),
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
            Console.WriteLine($"Renamed '{t.Name}' to '{a.Positional[1]}'.");
            return 0;
        }
        case "color":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: tagx color <name> <color>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            store.SetTagColor(t.Id, a.Positional[1]);
            Console.WriteLine($"'{t.Name}' is now {TagPalette.Parse(a.Positional[1])}.");
            return 0;
        }
        case "delete":
        {
            var name = a.Positional.FirstOrDefault() ?? throw new ArgumentException("Give a tag name.");
            var t = store.FindTag(name) ?? throw new ArgumentException($"No tag named '{name}'.");
            store.DeleteTag(t.Id);
            Console.WriteLine($"Deleted tag '{t.Name}' (was on {t.Count} item(s)). Files were not touched.");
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

async Task<int> Search(Args a)
{
    var q = string.Join(" ", a.Positional);
    if (q.Length == 0) throw new ArgumentException("Give a search query.");
    var r = await FileSearch.SearchAsync(q, a.Limit);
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
    public string? Color { get; private set; }
    public string? Under { get; private set; }
    public bool Json { get; private set; }
    public bool Any { get; private set; }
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
                case "--color" or "-c": a.Color = Next("--color"); break;
                case "--under": a.Under = Next("--under"); break;
                case "--limit": a.Limit = int.Parse(Next("--limit")); break;
                case "--json": a.Json = true; break;
                case "--any": a.Any = true; break;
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
