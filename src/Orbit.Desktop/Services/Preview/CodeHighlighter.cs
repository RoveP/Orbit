using Avalonia.Media;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace Orbit.Desktop.Services.Preview;

/// <summary>A piece of a highlighted line: its text, and its color and style when the theme gives one.</summary>
public readonly record struct CodeSpan(string Text, Color? Color, bool Bold, bool Italic);

/// <summary>
/// TextMate grammars and themes (VS Code's Light+ and Dark+, from TextMateSharp.Grammars): picks a grammar by file
/// extension or a Markdown fence's language, and colors code for places the editor isn't used (code blocks in Markdown).
/// </summary>
public static class CodeHighlighter
{
    private static readonly Lock Sync = new();
    private static readonly Dictionary<bool, (RegistryOptions Options, Registry Registry)> ByTheme = [];

    public static ThemeName ThemeFor(bool dark) => dark ? ThemeName.DarkPlus : ThemeName.LightPlus;

    /// <summary>The grammars' options for a theme. Loading a theme or grammar parses JSON, so they're made once.</summary>
    public static RegistryOptions Options(bool dark) => Get(dark).Options;

    private static (RegistryOptions Options, Registry Registry) Get(bool dark)
    {
        lock (Sync)
        {
            if (!ByTheme.TryGetValue(dark, out var r))
            {
                var options = new RegistryOptions(ThemeFor(dark));
                ByTheme[dark] = r = (options, new Registry(options));
            }
            return r;
        }
    }

    // Extensions the bundled grammars don't list under their own, mapped to one that's close enough.
    private static readonly Dictionary<string, string> ExtensionAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        [".axaml"] = ".xml", [".xaml"] = ".xml", [".csproj"] = ".xml", [".fsproj"] = ".xml", [".vbproj"] = ".xml", [".props"] = ".xml",
        [".targets"] = ".xml", [".resx"] = ".xml", [".config"] = ".xml", [".slnx"] = ".xml", [".svg"] = ".xml", [".plist"] = ".xml",
        [".jsonc"] = ".json", [".mjs"] = ".js", [".cjs"] = ".js", [".psm1"] = ".ps1", [".psd1"] = ".ps1", [".h"] = ".cpp",
        [".zsh"] = ".sh", [".bash"] = ".sh", [".cmd"] = ".bat", [".razor"] = ".cshtml", [".kts"] = ".kt", [".markdown"] = ".md",
    };

    // Names people write after ``` that aren't a grammar's id or alias.
    private static readonly Dictionary<string, string> FenceAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs"] = ".cs", ["c#"] = ".cs", ["csharp"] = ".cs", ["ps"] = ".ps1", ["pwsh"] = ".ps1", ["powershell"] = ".ps1",
        ["js"] = ".js", ["ts"] = ".ts", ["py"] = ".py", ["sh"] = ".sh", ["shell"] = ".sh", ["bash"] = ".sh", ["zsh"] = ".sh",
        ["console"] = ".sh", ["cmd"] = ".bat", ["batch"] = ".bat", ["xaml"] = ".xml", ["axaml"] = ".xml", ["html"] = ".html",
        ["yml"] = ".yaml", ["md"] = ".md", ["c++"] = ".cpp", ["jsonc"] = ".json", ["rs"] = ".rs", ["kt"] = ".kt",
    };

    /// <summary>The grammar's scope for a file extension (".cs" → "source.cs"), or null for plain text.</summary>
    public static string? ScopeForExtension(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        if (ExtensionAliases.TryGetValue(extension, out var alias)) extension = alias;
        try { return Options(false).GetScopeByExtension(extension.ToLowerInvariant()); }
        catch { return null; }
    }

    /// <summary>The scope for a fence's language ("csharp", "json", "sh"), or null.</summary>
    public static string? ScopeForFence(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        language = language.Trim().Split(' ', '{')[0];
        if (FenceAliases.TryGetValue(language, out var ext)) return ScopeForExtension(ext);
        try
        {
            var options = Options(false);
            var lang = options.GetAvailableLanguages().FirstOrDefault(l =>
                string.Equals(l.Id, language, StringComparison.OrdinalIgnoreCase)
                || (l.Aliases?.Any(a => string.Equals(a, language, StringComparison.OrdinalIgnoreCase)) ?? false));
            return lang != null ? options.GetScopeByLanguageId(lang.Id) : ScopeForExtension("." + language);
        }
        catch { return null; }
    }

    /// <summary>
    /// Colors <paramref name="code"/> line by line in the theme's colors. Lines without a grammar (or past the time a
    /// pathological line may take) come back as plain text.
    /// </summary>
    public static List<List<CodeSpan>> Highlight(string code, string? scope, bool dark)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var result = new List<List<CodeSpan>>(lines.Length);
        IGrammar? grammar = null;
        Theme? theme = null;
        if (scope != null)
        {
            try
            {
                lock (Sync)
                {
                    var r = Get(dark).Registry;
                    grammar = r.LoadGrammar(scope);
                    theme = r.GetTheme();
                }
            }
            catch { grammar = null; }
        }
        IStateStack? state = null;
        foreach (var line in lines)
        {
            if (grammar == null || theme == null) { result.Add([new CodeSpan(line, null, false, false)]); continue; }
            var spans = new List<CodeSpan>();
            try
            {
                var tokens = grammar.TokenizeLine(line, state, TimeSpan.FromMilliseconds(200));
                state = tokens.RuleStack;
                foreach (var t in tokens.Tokens)
                {
                    var start = Math.Min(t.StartIndex, line.Length);
                    var end = Math.Min(t.EndIndex, line.Length);
                    if (end <= start) continue;
                    Color? color = null;
                    bool bold = false, italic = false;
                    foreach (var rule in theme.Match(t.Scopes))
                    {
                        if (color == null && rule.foreground > 0 && Color.TryParse(theme.GetColor(rule.foreground), out var c)) color = c;
                        if (rule.fontStyle > 0)
                        {
                            bold |= (rule.fontStyle & TextMateSharp.Themes.FontStyle.Bold) != 0;
                            italic |= (rule.fontStyle & TextMateSharp.Themes.FontStyle.Italic) != 0;
                        }
                    }
                    spans.Add(new CodeSpan(line[start..end], color, bold, italic));
                }
            }
            catch { spans = [new CodeSpan(line, null, false, false)]; }
            result.Add(spans);
        }
        return result;
    }
}
