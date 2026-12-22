using System.Text.Json;
using Orbit.Core;

// orbitx: command-line access to the Orbit tag database, for scripts and AI agents.

const string Help = """
orbitx - tag files and folders, and find them by tag (shares its database with Orbit)

  Every tag is a value of an attribute: "Team: Red" (or team:red) is the value Red of the attribute Team, and a
  name without an attribute ("Urgent") is a value of the attribute Tags.

  orbitx tags [--json]                          List all tags (values) with colors and item counts
  orbitx tag <path>... --tag <name>... [--color <c>]
                                                Add tags to files/folders (missing ones, and their attributes, are created)
  orbitx untag <path>... --tag <name>...        Remove tags from files/folders
  orbitx show <path>... [--json]                Show the tags on files/folders
  orbitx find [--tag <name>]... [--attr <name>]... [--any] [--not <name>]... [--under <folder>]
              [--files | --dirs] [--json]       Find items by tag, wherever they are (default: has ALL tags)
  orbitx create <name> [--color <c>]            Create a tag
  orbitx rename <name> <new-name>               Rename a tag
  orbitx color <name> <color>                   Change a tag's color
  orbitx delete <name>                          Delete a tag (removes it from every item)
  orbitx move <tag> <attribute>                 Move a tag to another attribute (created if needed)
  orbitx attrs [--json]                         List attributes and their values
  orbitx attr create <name> [--icon <i>]        (each value has its own color: orbitx color "Team: Red" red)
  orbitx attr rename <name> <new-name>
  orbitx attr icon <name> <icon>                Its values always share its icon
  orbitx attr delete <name>                     Delete an attribute and all its values
  orbitx rules [--json]                         List folder rules (what arrives in a folder gets values automatically)
  orbitx rule add <folder> --tag <name>... [--sub] [--ext md,txt] [--name <pattern>] [--files | --dirs] [--apply]
                                                Add a rule: what arrives in <folder> (--sub: or its subfolders) gets the
                                                tags; --ext/--name/--files/--dirs narrow it; --apply also tags what's there now
  orbitx rule remove|on|off <id>                Delete a rule, or switch it on or off (ids from 'orbitx rules')
  orbitx orbits [--json]                        List Orbits (saved views in Orbit's sidebar) and how many items each shows
  orbitx orbit add <name> [--tag <name>]... [--attr <name>]... [--any] [--not <name>]... [--color <c>]
                                                Add an Orbit showing items with every --tag (--any: one of them); --attr
                                                means any value of that attribute; --not hides items with that value
  orbitx orbit rename <name> <new-name>         (an Orbit's name, or the start of its id from 'orbitx orbits')
  orbitx orbit color <name> <color>
  orbitx orbit remove <name>                    Delete an Orbit (its files and their tags stay)
  orbitx convert [--dry-run]                    Turn tags named "Key: Value" (like "Tags: Client: Acme") into values of Key
  orbitx search <query> [--limit N] [--json]
                                                Search the whole computer. Windows: Everything's syntax.
                                                Mac (Spotlight): words, -word, ext:pdf;docx, type:file|folder,
                                                size:>10mb, dm:thisweek (or 2026-12, >2026-12-01), content:text,
                                                tag:Work, team:red;blue, or a kMDItem query
  orbitx prune                                  Forget items whose files were deleted
  orbitx mcp                                    Run as an MCP server (stdio) so AI apps can use Orbit
  orbitx colors                                 List color names

Paths: '-' reads paths from stdin, one per line. '*' and '?' work in the last part of a path.
Colors: a name from 'orbitx colors' or a hex value like #3E63DD. Icons: a file name in Orbit's TagIcons folder (star, bug…).
Filtering: find needs every --tag (--any: one of them). --attr Team means any value of Team:
--attr Team --tag Urgent finds items with some Team value that are also Urgent.
Rules: Orbit for Windows applies them while it runs (it stays in the tray) and catches up when it starts; they only add tags.
Database: {0} (override with ORBIT_DB).
""";

var json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; // "æøå", "−" as they are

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
    if (cmd == "mcp") return Mcp.Serve(Run);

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
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: orbitx rename <name> <new-name>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            store.RenameTag(t.Id, a.Positional[1]);
            Console.WriteLine($"Renamed '{t.FullName}' to '{store.GetTag(t.Id)!.FullName}'.");
            return 0;
        }
        case "color":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: orbitx color <name> <color>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            store.SetTagColor(t.Id, a.Positional[1]);
            Console.WriteLine($"'{t.FullName}' is now {TagPalette.Parse(a.Positional[1])}.");
            return 0;
        }
        case "icon":
            throw new ArgumentException("A tag uses its attribute's icon: orbitx attr icon <attribute> <icon>");
        case "move":
        {
            if (a.Positional.Count != 2) throw new ArgumentException("Usage: orbitx move <tag> <attribute>");
            var t = store.FindTag(a.Positional[0]) ?? throw new ArgumentException($"No tag named '{a.Positional[0]}'.");
            var to = a.Positional[1];
            if (to.Equals("none", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Every tag belongs to an attribute. To make it a loose tag again: orbitx move \"{t.FullName}\" {TagStore.DefaultAttribute}");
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
        case "rules":
        {
            var rules = store.GetRules();
            string? Name(long id) => store.GetTag(id)?.FullName;
            if (a.Json)
                Print(rules.Select(r => new
                {
                    r.Id, r.Folder, r.Subfolders, Target = r.Target.ToString().ToLowerInvariant(), r.Extensions, Name = r.NamePattern, r.Enabled,
                    Tags = r.Values.Select(Name).OfType<string>().ToArray(), Description = r.Describe(Name),
                }));
            else if (rules.Count == 0) Console.WriteLine("(no rules yet)");
            else foreach (var r in rules) Console.WriteLine($"{r.Id}  {(r.Enabled ? "" : "(off) ")}{r.Describe(Name)}  [{r.Folder}]");
            return 0;
        }
        case "rule":
            return Rule(store, a);
        case "orbits":
        {
            var orbits = store.GetOrbits();
            string? Name(long id) => store.GetTag(id)?.FullName;
            string? AttrName(long id) => store.GetAttribute(id)?.Name;
            int Count(OrbitDef o)
            {
                var (values, match, exclude, attrs) = o.Parts();
                var groups = values.Select(v => (IReadOnlyCollection<long>)[v])
                    .Concat(attrs.Select(x => (IReadOnlyCollection<long>)store.GetValues(x).Select(v => v.Id).ToList())).ToList();
                return groups.Count == 0 && exclude.Length == 0 ? 0 : store.QueryGroups(groups, match, exclude).Count(i => !i.Missing);
            }
            if (a.Json)
                Print(orbits.Select(o => new { o.Id, o.Name, Shows = o.Describe(Name, AttrName), o.Color, Items = Count(o) }));
            else if (orbits.Count == 0) Console.WriteLine("(no Orbits yet)");
            else foreach (var o in orbits) Console.WriteLine($"{o.Id}  {o.Name}: {o.Describe(Name, AttrName)} ({Count(o)} items)");
            return 0;
        }
        case "orbit":
            return OrbitCommand(store, a);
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
            Console.Error.WriteLine($"Unknown command '{cmd}'. Run 'orbitx --help'.");
            return 2;
    }
}

int Attr(TagStore store, Args a)
{
    var sub = a.Positional.FirstOrDefault()?.ToLowerInvariant() ?? throw new ArgumentException("Usage: orbitx attr create|rename|icon|delete <name> ...");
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
        default: throw new ArgumentException($"Unknown: orbitx attr {sub}");
    }
    return 0;
}

int Rule(TagStore store, Args a)
{
    var sub = a.Positional.FirstOrDefault()?.ToLowerInvariant() ?? throw new ArgumentException("Usage: orbitx rule add|remove|on|off ...");
    var arg = a.Positional.ElementAtOrDefault(1) ?? throw new ArgumentException(sub == "add" ? "Give the folder." : "Give the rule id (see orbitx rules).");
    string? Name(long id) => store.GetTag(id)?.FullName;
    if (sub == "add")
    {
        var folder = RuleDef.CleanFolder(arg);
        if (!Directory.Exists(folder)) throw new FileNotFoundException($"Not a folder: {folder}");
        if (a.Tags.Count == 0) throw new ArgumentException("Give at least one --tag.");
        var values = a.Tags.Select(n => store.CreateTag(n, a.Color).Id).ToArray();
        var exts = a.Ext?.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(e => e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).ToArray();
        var rule = store.SaveRule(new RuleDef("", folder, a.Sub, values, exts is { Length: > 0 } ? exts : null, a.NamePattern,
            a.FilesOnly ? RuleTarget.Files : a.DirsOnly ? RuleTarget.Folders : RuleTarget.Both));
        Console.WriteLine($"Rule {rule.Id}: {rule.Describe(Name)}.");
        if (a.Apply)
        {
            var existing = rule.Existing();
            var n = store.AddTags(existing.Select(p => (p, (IEnumerable<long>)values)));
            Console.WriteLine($"Gave {n} value(s) to {existing.Count} item(s) already there.");
        }
        else Console.WriteLine("Orbit applies it to what arrives from now on (add --apply to also tag what's there now).");
        return 0;
    }
    var match = store.GetRules().Where(r => r.Id.StartsWith(arg, StringComparison.OrdinalIgnoreCase)).ToList();
    if (match.Count != 1) throw new ArgumentException(match.Count == 0 ? $"No rule {arg} (see orbitx rules)." : $"More than one rule starts with {arg}.");
    var it = match[0];
    switch (sub)
    {
        case "remove" or "delete": store.DeleteRule(it.Id); Console.WriteLine($"Deleted rule {it.Id} ({it.Describe(Name)}). Tags it gave stay."); break;
        case "on": store.SaveRule(it with { Enabled = true }); Console.WriteLine($"Rule {it.Id} is on."); break;
        case "off": store.SaveRule(it with { Enabled = false }); Console.WriteLine($"Rule {it.Id} is off."); break;
        default: throw new ArgumentException($"Unknown: orbitx rule {sub}");
    }
    return 0;
}

int OrbitCommand(TagStore store, Args a)
{
    var sub = a.Positional.FirstOrDefault()?.ToLowerInvariant() ?? throw new ArgumentException("Usage: orbitx orbit add|remove|rename|color ...");
    var arg = a.Positional.ElementAtOrDefault(1) ?? throw new ArgumentException(sub == "add" ? "Give the Orbit a name." : "Give the Orbit's name or id (see orbitx orbits).");
    string? Name(long id) => store.GetTag(id)?.FullName;
    string? AttrName(long id) => store.GetAttribute(id)?.Name;
    var orbits = store.GetOrbits();
    bool Taken(string name, string? except) => orbits.Any(o => o.Id != except && o.Name.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase));
    if (sub == "add")
    {
        if (Taken(arg, null)) throw new ArgumentException($"There is already an Orbit called '{arg.Trim()}'.");
        var values = a.Tags.Select(n => store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}' (see orbitx tags).")).ToList();
        var attrs = a.Attrs.Select(n => store.FindAttribute(n)?.Id ?? throw new ArgumentException($"No attribute named '{n}' (see orbitx attrs).")).ToList();
        var exclude = a.Not.Select(n => store.FindTag(n)?.Id ?? throw new ArgumentException($"No tag named '{n}'.")).ToList();
        if (values.Count == 0 && attrs.Count == 0) throw new ArgumentException("Give what it shows: --tag and/or --attr (any value of an attribute).");
        var color = a.Color != null ? TagPalette.Parse(a.Color) : null;
        var o = store.SaveOrbit(new OrbitDef("", arg, OrbitDef.ViewOf(values, a.Any ? TagMatch.Any : TagMatch.All, exclude, attrs), color ?? "#8E4EC6"));
        Console.WriteLine($"Orbit {o.Id}: {o.Name} shows {o.Describe(Name, AttrName)}. It's in Orbit's sidebar now.");
        return 0;
    }
    var match = orbits.Where(o => o.Name.Equals(arg.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
    if (match.Count == 0) match = orbits.Where(o => o.Id.StartsWith(arg, StringComparison.OrdinalIgnoreCase)).ToList();
    if (match.Count != 1) throw new ArgumentException(match.Count == 0 ? $"No Orbit '{arg}' (see orbitx orbits)." : $"More than one Orbit matches '{arg}'.");
    var it = match[0];
    switch (sub)
    {
        case "remove" or "delete":
            store.DeleteOrbit(it.Id);
            Console.WriteLine($"Deleted the Orbit '{it.Name}'. Its files and their tags are unchanged.");
            break;
        case "rename":
            var newName = a.Positional.ElementAtOrDefault(2) ?? throw new ArgumentException("Usage: orbitx orbit rename <name> <new-name>");
            if (Taken(newName, it.Id)) throw new ArgumentException($"There is already an Orbit called '{newName.Trim()}'.");
            store.SaveOrbit(it with { Name = newName });
            Console.WriteLine($"Renamed '{it.Name}' to '{newName.Trim()}'.");
            break;
        case "color":
            var c = TagPalette.Parse(a.Positional.ElementAtOrDefault(2)) ?? throw new ArgumentException("Usage: orbitx orbit color <name> <color> (see orbitx colors)");
            store.SaveOrbit(it with { Color = c });
            Console.WriteLine($"'{it.Name}' is {c} now.");
            break;
        default: throw new ArgumentException($"Unknown: orbitx orbit {sub}");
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
    public bool Sub { get; private set; }
    public bool Apply { get; private set; }
    public string? Ext { get; private set; }
    public string? NamePattern { get; private set; }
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
                case "--sub" or "--subfolders": a.Sub = true; break;
                case "--apply": a.Apply = true; break;
                case "--ext": a.Ext = Next("--ext"); break;
                case "--name": a.NamePattern = Next("--name"); break;
                default:
                    if (e.Current.StartsWith("--") ) throw new ArgumentException($"Unknown option {e.Current}.");
                    a.Positional.Add(e.Current);
                    break;
            }
        }
        if (a.Color != null && TagPalette.Parse(a.Color) == null) throw new ArgumentException($"Unknown color '{a.Color}'. Run 'orbitx colors'.");
        return a;
    }
}
