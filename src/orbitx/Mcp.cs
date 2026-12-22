using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// `orbitx mcp`: a Model Context Protocol server over stdio, so AI apps (Claude Desktop, ChatGPT's desktop app, Copilot in
/// VS Code, Cursor…) can use Orbit. Each tool builds the arguments of an orbitx command and runs it in this process, so
/// the server and the command line always behave the same. Deleting tags and attributes is left out on purpose.
/// </summary>
static class Mcp
{
    const string Instructions = """
        Orbit is the user's file explorer: they organize files and folders with attributes and values, like "Team: Red"
        (the value Red of the attribute Team). A value without an attribute ("Urgent") belongs to the attribute Tags.
        Orbits are saved views in Orbit's sidebar; rules give values to files that arrive in a folder.
        Changes show up in Orbit within a couple of seconds. Nothing here changes or deletes the files themselves.
        - Before tagging with a name the user didn't spell out, call list_attributes and reuse an existing value
          (in the attribute it already lives in) rather than creating a near-duplicate.
        - When the files to tag come from search_pc, tell the user how many and show a few paths before tagging more
          than about 20, unless they clearly asked for all of them.
        - Before add_rule, say the rule in one sentence, and how many existing items apply_to_existing would tag.
        - Ask before untag_items on many items, and before remove_rule or remove_orbit on something the user made.
        - After a change, say what changed in one line.
        """;

    static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    sealed record Tool(string Name, string Title, string Description, JsonObject Input, Func<JsonObject, List<string>> Args,
        bool ReadOnly = false, bool Destructive = false, string? LimitArray = null);

    static readonly Tool[] Tools =
    [
        new("list_attributes", "List attributes", "Lists the user's attributes and their values, with item counts.",
            Schema([]), _ => ["attrs", "--json"], ReadOnly: true),
        new("find_items", "Find items", "Finds files and folders by their values, wherever they are on the PC.",
            Schema([
                ("tags", StrArr("Values the items must have, like \"Team: Red\" or \"Urgent\".")),
                ("attributes", StrArr("Attributes the items must have some value of, like \"Team\".")),
                ("match", Enum("\"all\" (default): every value and attribute; \"any\": at least one.", "all", "any")),
                ("exclude", StrArr("Values the items must not have.")),
                ("under", Str("Only items inside this folder.")),
                ("kind", Enum("Only files, or only folders.", "files", "folders")),
                ("limit", Int("Most items to return (default 200).")),
            ]),
            a => ["find", "--json", ..Many("--tag", a, "tags"), ..Many("--attr", a, "attributes"), ..Many("--not", a, "exclude"),
                  ..Flag(a, "match", "any", "--any"), ..One("--under", a, "under"), ..Kind(a)],
            ReadOnly: true, LimitArray: "items"),
        new("get_item_tags", "Get values on items", "Shows the values on files or folders.",
            Schema([("paths", StrArr("Absolute paths. * and ? work in the last part."))], "paths"),
            a => ["show", "--json", ..Paths(a)], ReadOnly: true),
        new("tag_items", "Give items values", "Gives values to files or folders. Values (and attributes) that don't exist yet are created.",
            Schema([
                ("paths", StrArr("Absolute paths. * and ? work in the last part.")),
                ("tags", StrArr("Values to give, like \"Team: Red\" or \"Urgent\".")),
                ("color", Str("Color for values that get created: a name like red or blue, or a hex value.")),
            ], "paths", "tags"),
            a => ["tag", ..Paths(a), ..Many("--tag", a, "tags"), ..One("--color", a, "color")]),
        new("untag_items", "Remove values from items", "Removes values from files or folders.",
            Schema([
                ("paths", StrArr("Absolute paths. * and ? work in the last part.")),
                ("tags", StrArr("Values to remove.")),
            ], "paths", "tags"),
            a => ["untag", ..Paths(a), ..Many("--tag", a, "tags")], Destructive: true),
        new("search_pc", "Search the PC", OperatingSystem.IsWindows()
                ? "Searches every file and folder on the PC by name with Everything. Use it to find what to tag."
                : "Searches every file and folder on the computer with Spotlight. Use it to find what to tag.",
            Schema([
                ("query", Str(OperatingSystem.IsWindows()
                    ? "An Everything query, like \"ext:pdf invoice\", \"path:Projects ext:md\" or \"dm:thisweek\"."
                    : "Words in the name and/or terms, like \"ext:pdf invoice\", \"type:folder Projects\", \"size:>10mb\", \"dm:thisweek\" or \"content:budget\".")),
                ("limit", Int("Most results to return (default 200).")),
            ], "query"),
            a => ["search", Text(a, "query"), "--json", ..One("--limit", a, "limit")], ReadOnly: true),
        new("list_orbits", "List Orbits", "Lists Orbits (saved views in Orbit's sidebar), what each shows and how many items.",
            Schema([]), _ => ["orbits", "--json"], ReadOnly: true),
        new("create_orbit", "Create an Orbit", "Saves a view as an Orbit in Orbit's sidebar. Check what it shows with find_items first.",
            Schema([
                ("name", Str("The Orbit's name.")),
                ("tags", StrArr("Values items must have.")),
                ("attributes", StrArr("Attributes items must have some value of.")),
                ("match", Enum("\"all\" (default) or \"any\".", "all", "any")),
                ("exclude", StrArr("Values that hide an item.")),
                ("color", Str("A color name or hex value.")),
            ], "name"),
            a => ["orbit", "add", Text(a, "name"), ..Many("--tag", a, "tags"), ..Many("--attr", a, "attributes"),
                  ..Many("--not", a, "exclude"), ..Flag(a, "match", "any", "--any"), ..One("--color", a, "color")]),
        new("remove_orbit", "Remove an Orbit", "Deletes an Orbit. Its files and their values stay.",
            Schema([("name", Str("The Orbit's name or id."))], "name"),
            a => ["orbit", "remove", Text(a, "name")], Destructive: true),
        new("list_rules", "List rules", "Lists folder rules: what arrives in a folder gets values automatically.",
            Schema([]), _ => ["rules", "--json"], ReadOnly: true),
        new("add_rule", "Add a rule", "Adds a folder rule: what arrives in the folder from now on gets the values. Orbit applies rules while it runs.",
            Schema([
                ("folder", Str("The folder.")),
                ("tags", StrArr("Values to give.")),
                ("include_subfolders", Bool("Also what arrives in its subfolders.")),
                ("extensions", StrArr("Only these file types, like \"pdf\" or \"md\".")),
                ("name_pattern", Str("Only names containing this word, or matching a pattern with * and ?.")),
                ("kind", Enum("Only files, or only folders.", "files", "folders")),
                ("apply_to_existing", Bool("Also give the values to what is in the folder now.")),
            ], "folder", "tags"),
            a => ["rule", "add", Text(a, "folder"), ..Many("--tag", a, "tags"), ..Flag(a, "include_subfolders", true, "--sub"),
                  ..(Strs(a, "extensions") is { Count: > 0 } e ? ["--ext", string.Join(",", e)] : Array.Empty<string>()),
                  ..One("--name", a, "name_pattern"), ..Kind(a), ..Flag(a, "apply_to_existing", true, "--apply")]),
        new("remove_rule", "Remove a rule", "Deletes a folder rule. Values it already gave stay.",
            Schema([("id", Str("The rule's id from list_rules (its start is enough)."))], "id"),
            a => ["rule", "remove", Text(a, "id")], Destructive: true),
    ];

    public static int Serve(Func<string[], int> run)
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        // Only protocol messages go to stdout; whatever else is written (the commands' own output) is caught.
        Console.SetOut(TextWriter.Null);

        string? line;
        while ((line = input.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            JsonNode? msg;
            try { msg = JsonNode.Parse(line); }
            catch (JsonException) { Send(output, Error(null, -32700, "Parse error")); continue; }
            if (msg is JsonArray batch)
            {
                var replies = new JsonArray();
                foreach (var m in batch) if (m is JsonObject o && Handle(o, run) is { } r) replies.Add(r);
                if (replies.Count > 0) Send(output, replies);
            }
            else if (msg is JsonObject o && Handle(o, run) is { } reply) Send(output, reply);
        }
        return 0;
    }

    static void Send(StreamWriter output, JsonNode reply) => output.WriteLine(reply.ToJsonString(Compact));

    /// <summary>Answers one request; notifications (no id) get no answer.</summary>
    static JsonObject? Handle(JsonObject msg, Func<string[], int> run)
    {
        var id = msg["id"]?.DeepClone();
        var method = msg["method"]?.GetValue<string>();
        var p = msg["params"] as JsonObject ?? [];
        if (id == null) return null;
        switch (method)
        {
            case "initialize":
                var asked = p["protocolVersion"]?.GetValue<string>();
                string[] known = ["2024-11-05", "2025-03-26", "2025-06-18"];
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = known.Contains(asked) ? asked : known[^1],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "orbit", ["title"] = "Orbit", ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" },
                    ["instructions"] = Instructions,
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject { ["tools"] = new JsonArray(Tools.Select(Describe).ToArray<JsonNode?>()) });
            case "tools/call":
                var name = p["name"]?.GetValue<string>();
                var tool = Tools.FirstOrDefault(t => t.Name == name);
                if (tool == null) return Error(id, -32602, $"Unknown tool: {name}");
                var (text, failed) = Call(tool, p["arguments"] as JsonObject ?? [], run);
                return Result(id, new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                    ["isError"] = failed,
                });
            default:
                return Error(id, -32601, $"Method not found: {method}");
        }
    }

    /// <summary>Runs the tool's orbitx command and returns what it printed (or the error).</summary>
    static (string Text, bool Failed) Call(Tool tool, JsonObject args, Func<string[], int> run)
    {
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            var argv = tool.Args(args);
            var code = run(argv.ToArray());
            var text = captured.ToString().Trim();
            if (tool.LimitArray != null) text = Limit(text, tool.LimitArray, args["limit"]?.GetValue<int>() ?? 200);
            return (text.Length > 0 ? text : "Done.", code != 0);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException or TimeoutException
                                       or FormatException or JsonException or DirectoryNotFoundException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return ("error: " + ex.Message, true);
        }
        finally { Console.SetOut(TextWriter.Null); }
    }

    /// <summary>Keeps a long JSON list to the first few, and says how many there were.</summary>
    static string Limit(string text, string key, int limit)
    {
        if (JsonNode.Parse(text) is not JsonArray all) return text;
        var shown = new JsonArray(all.Take(Math.Max(1, limit)).Select(n => n?.DeepClone()).ToArray());
        return new JsonObject { ["total"] = all.Count, ["shown"] = shown.Count, [key] = shown }.ToJsonString(Compact);
    }

    static JsonObject Describe(Tool t)
    {
        var annotations = new JsonObject { ["title"] = t.Title, ["readOnlyHint"] = t.ReadOnly, ["openWorldHint"] = false };
        if (!t.ReadOnly) { annotations["destructiveHint"] = t.Destructive; annotations["idempotentHint"] = !t.Destructive; }
        return new JsonObject
        {
            ["name"] = t.Name,
            ["title"] = t.Title,
            ["description"] = t.Description,
            ["inputSchema"] = t.Input.DeepClone(),
            ["annotations"] = annotations,
        };
    }

    static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    // ---------- schemas ----------

    static JsonObject Schema((string Name, JsonObject Prop)[] props, params string[] required)
    {
        var o = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(props.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Prop))) };
        if (required.Length > 0) o["required"] = new JsonArray(required.Select(r => (JsonNode?)r).ToArray());
        return o;
    }

    static JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };
    static JsonObject StrArr(string d) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = d };
    static JsonObject Bool(string d) => new() { ["type"] = "boolean", ["description"] = d };
    static JsonObject Int(string d) => new() { ["type"] = "integer", ["minimum"] = 1, ["description"] = d };
    static JsonObject Enum(string d, params string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode?)v).ToArray()), ["description"] = d };

    // ---------- arguments to orbitx options ----------

    /// <summary>A string or a list of strings (some apps send one value where a list is asked for).</summary>
    static List<string> Strs(JsonObject a, string key) => a[key] switch
    {
        JsonArray arr => arr.Select(x => x?.ToString() ?? "").Where(s => s.Trim().Length > 0).ToList(),
        JsonValue v when v.ToString().Trim().Length > 0 => [v.ToString()],
        _ => [],
    };

    static string Text(JsonObject a, string key) =>
        a[key]?.ToString() is { } s && s.Trim().Length > 0 ? s : throw new ArgumentException($"Give {key}.");

    static IEnumerable<string> Many(string option, JsonObject a, string key) => Strs(a, key).SelectMany(v => new[] { option, v });

    static IEnumerable<string> One(string option, JsonObject a, string key) =>
        a[key]?.ToString() is { } s && s.Trim().Length > 0 ? [option, s] : [];

    static IEnumerable<string> Flag(JsonObject a, string key, object on, string option) =>
        a[key] is JsonValue v && (on is bool b ? v.TryGetValue<bool>(out var x) && x == b : string.Equals(v.ToString(), (string)on, StringComparison.OrdinalIgnoreCase))
            ? [option] : [];

    static IEnumerable<string> Kind(JsonObject a) => a["kind"]?.ToString()?.ToLowerInvariant() switch
    {
        "files" => ["--files"],
        "folders" => ["--dirs"],
        _ => [],
    };

    /// <summary>Paths for tag/untag/show: never "-" (stdin is the protocol here).</summary>
    static List<string> Paths(JsonObject a)
    {
        var paths = Strs(a, "paths");
        if (paths.Count == 0) throw new ArgumentException("Give at least one path.");
        if (paths.Any(p => p.Trim() == "-")) throw new ArgumentException("Give the paths themselves.");
        return paths;
    }
}
