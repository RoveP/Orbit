using System.Globalization;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// The search box language, as in the WPF app's SearchFilter:
///   words           name contains all of them;  -word  it doesn't
///   tag:Work  #Work  item has the value;  -tag:Work  !#Work  it doesn't.  tag:"Client: Acme" for spaces
///   squad:red       an attribute's value (squad:red;blue: either; squad:* any value; -squad:red: not it).
///                   Values of one attribute count as either-or, everything else must all match.
///   ext:pdf;docx    extension
///   type:folder  type:file  (also folder:  file:)
///   size:>10mb  size:&lt;500kb  size:1mb-5mb  size:empty   (1 KB is 1000 bytes on a Mac, 1024 elsewhere, like the Size column)
///   dm:today  dm:thisweek  dm:lastmonth  dm:2026  dm:2026-12  dm:&gt;2026-12-01   (also modified:)
///   content:invoice  content:"due date"   the file's text contains it (also text:)
/// It can test an item itself (<see cref="Matches"/>), and be written as a Spotlight or an Everything query without its value terms.
/// </summary>
public sealed class SearchQuery
{
    /// <summary>One term other than a value: tests an entry, and says the same in Spotlight's language.</summary>
    private sealed record Term(string Kind, bool Not, Func<FileEntry, bool> Test, string Spotlight)
    {
        public bool Matches(FileEntry e) => Test(e) != Not;
        public string ToSpotlight() => Not ? $"!({Spotlight})" : Spotlight;
    }

    private readonly List<Term> _terms = [];

    /// <summary>Values an item must have: one from each group (tag:Red is a group of one; squad:red;blue a group of two).</summary>
    public List<IReadOnlyCollection<long>> Tags { get; } = [];
    public List<long> NotTags { get; } = [];
    public List<string> UnknownTags { get; } = [];
    /// <summary>Text the file must contain (content: / text:), and text it must not.</summary>
    public List<string> Contents { get; } = [];
    public List<string> NotContents { get; } = [];
    /// <summary>Terms without a usable value yet ("ext:", "size:big"): they filter nothing.</summary>
    public List<string> Incomplete { get; } = [];
    /// <summary>Keys this language doesn't have ("path"). They count as part of a word here; Everything may know them.</summary>
    public List<string> UnknownKeys { get; } = [];
    /// <summary>The query without value terms, for Everything.</summary>
    public string EverythingQuery { get; private set; } = "";

    public bool HasTagTerms => Tags.Count > 0 || NotTags.Count > 0 || UnknownTags.Count > 0;
    public bool HasContent => Contents.Count > 0 || NotContents.Count > 0;
    /// <summary>Has a term besides values and content: a name, extension, type, size or date.</summary>
    public bool HasFileTerms => _terms.Count > 0;
    public bool IsEmpty => _terms.Count == 0 && !HasTagTerms && !HasContent;

    /// <summary>Reads what's typed. Without <paramref name="tags"/> (no tag database at hand) value terms count as unknown.</summary>
    public static SearchQuery Parse(string text, TagStore? tags)
    {
        var q = new SearchQuery();
        var rest = new List<string>();
        foreach (var raw in Tokenize(text))
        {
            var not = raw.Length > 1 && raw[0] is ('-' or '!'); // a lone "-" is just that
            var token = not ? raw[1..] : raw;
            string key = "", value = token;
            if (token.StartsWith('#') && token.Length > 1) { key = "tag"; value = token[1..]; }
            else
            {
                var colon = token.IndexOf(':');
                if (colon > 0 && !token.StartsWith('"')) { key = token[..colon].Trim('"').ToLowerInvariant(); value = token[(colon + 1)..]; }
            }
            value = value.Trim('"').Trim();

            switch (key)
            {
                case "tag" or "tags":
                    if (value.Length == 0) q.Incomplete.Add(raw);
                    else if (tags?.FindTag(value) is { } tag) { if (not) q.NotTags.Add(tag.Id); else q.Tags.Add([tag.Id]); }
                    else q.UnknownTags.Add(value);
                    continue; // never sent to Everything
                case "ext":
                    var exts = value.Split(';', ',', '|').Select(e => e.Trim('.', ' ')).Where(e => e.Length > 0).Select(e => "." + e).ToList();
                    if (exts.Count == 0) { q.Incomplete.Add(raw); continue; }
                    q.Add("ext", not, e => !e.IsDirectory && exts.Any(x => e.Name.EndsWith(x, StringComparison.OrdinalIgnoreCase)),
                        "(" + string.Join(" || ", exts.Select(x => $"kMDItemFSName == \"*{Escape(x)}\"c")) + ")");
                    break;
                case "type" or "kind":
                case "folder" or "file" when value.Length == 0:
                {
                    var v = key is "type" or "kind" ? value.ToLowerInvariant() : key;
                    var folders = v.StartsWith("folder") || v.StartsWith("dir");
                    if (!folders && v is not ("file" or "files")) { q.Incomplete.Add(raw); continue; }
                    q.Add("type", not, e => e.IsDirectory == folders, $"kMDItemContentTypeTree {(folders ? "==" : "!=")} \"public.directory\"");
                    rest.Add((not ? "!" : "") + (folders ? "folder:" : "file:")); // Everything's own spelling
                    continue;
                }
                case "content" or "text":
                    if (value.Length == 0) { q.Incomplete.Add(raw); continue; }
                    (not ? q.NotContents : q.Contents).Add(value);
                    rest.Add((not ? "!" : "") + "content:" + (value.Contains(' ') ? $"\"{value}\"" : value));
                    continue;
                case "size":
                    var (min, max) = ParseSize(value);
                    if (min == null && max == null) { q.Incomplete.Add(raw); continue; }
                    // Folders have no size of their own, so they never match, also not "-size:…".
                    q.Add("size", false, e => !e.IsDirectory && ((min == null || e.Size >= min) && (max == null || e.Size <= max)) != not,
                        Not(not, Range("kMDItemFSSize", min?.ToString(CultureInfo.InvariantCulture), max?.ToString(CultureInfo.InvariantCulture), "<=")));
                    break;
                case "dm" or "datemodified" or "modified":
                    var (from, to) = ParseDate(value);
                    if (from == null && to == null) { q.Incomplete.Add(raw); continue; }
                    q.Add("dm", not, e => (from == null || e.Modified >= from) && (to == null || e.Modified < to),
                        Range("kMDItemFSContentChangeDate", Iso(from), Iso(to), "<"));
                    if (key != "dm") { rest.Add((not ? "!" : "") + "dm:" + value); continue; }
                    break;
                case not "" when tags?.FindAttribute(key) is { } attr:
                {
                    // squad:red  squad:red;blue  squad:*  (-squad:… excludes)
                    var values = tags.GetValues(attr.Id);
                    var target = new List<long>();
                    if (value.Length == 0) { q.Incomplete.Add(raw); continue; }
                    if (value == "*")
                    {
                        if (values.Count == 0) q.UnknownTags.Add(attr.Name + ": *");
                        target.AddRange(values.Select(v => v.Id));
                    }
                    else
                        foreach (var part in value.Split(';', ',', '|').Select(p => p.Trim()).Where(p => p.Length > 0))
                        {
                            if (values.FirstOrDefault(v => v.Name.Equals(part, StringComparison.CurrentCultureIgnoreCase)) is { } match) target.Add(match.Id);
                            else q.UnknownTags.Add($"{attr.Name}: {part}");
                        }
                    if (not) q.NotTags.AddRange(target);
                    else if (target.Count > 0) q.Tags.Add(target);
                    continue; // never sent to Everything
                }
                default:
                    if (key.Length > 1 && key.All(char.IsLetter)) q.UnknownKeys.Add(key);
                    var word = token.Replace("\"", "");
                    if (word.Length == 0) continue;
                    q.Add("word", not, e => NameContains(e.Name, word), $"kMDItemFSName == \"*{Escape(word)}*\"cd");
                    break;
            }
            rest.Add(raw.StartsWith('-') ? "!" + raw[1..] : raw); // Everything negates with !
        }
        q.EverythingQuery = string.Join(' ', rest);
        return q;
    }

    private void Add(string kind, bool not, Func<FileEntry, bool> test, string spotlight) => _terms.Add(new Term(kind, not, test, spotlight));

    /// <summary>Ignores case and accents, as Spotlight does ("resume" finds "Résumé").</summary>
    private static bool NameContains(string name, string word) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    // ---------- testing items ----------

    /// <summary>
    /// Everything except content: (see <see cref="MatchesContent"/>) and unknown values, which match nothing.
    /// <paramref name="tagIds"/> are the item's values.
    /// </summary>
    public bool Matches(FileEntry e, IReadOnlyCollection<long> tagIds) => _terms.All(t => t.Matches(e)) && MatchesTags(tagIds);

    /// <summary>For results of a search index: its name matches are trusted, the rest is checked against the file as it is now.</summary>
    internal bool MatchesFacts(FileEntry e) => _terms.All(t => t.Kind == "word" || t.Matches(e));

    public bool MatchesTags(IReadOnlyCollection<long> tagIds) =>
        UnknownTags.Count == 0 && Tags.All(g => g.Any(tagIds.Contains)) && !NotTags.Any(tagIds.Contains);

    /// <summary>
    /// Reads the file for content: terms. <paramref name="indexed"/>: per text, files a search index already found it in
    /// (Spotlight also reads PDFs and Office documents).
    /// </summary>
    public bool MatchesContent(FileEntry e, IReadOnlyDictionary<string, HashSet<string>>? indexed = null)
    {
        if (!HasContent) return true;
        if (e.IsDirectory) return false;
        bool Has(string text) => indexed?.GetValueOrDefault(text)?.Contains(e.FullPath) == true || FileText.Contains(e.FullPath, text);
        return Contents.All(Has) && !NotContents.Any(Has);
    }

    // ---------- Spotlight ----------

    /// <summary>The query without its value terms, in Spotlight's language.</summary>
    public string ToSpotlight()
    {
        if (UnknownKeys.Count > 0)
            throw new ArgumentException($"'{UnknownKeys[0]}:' isn't supported on Mac. Use words, ext:, type:, size:, dm:, content:, tag: or an attribute's name.");
        var parts = _terms.Select(t => t.ToSpotlight())
            .Concat(Contents.Select(ContentQuery))
            .Concat(NotContents.Select(c => $"!({ContentQuery(c)})")).ToList();
        if (parts.Count == 0) throw new ArgumentException(Incomplete.Count > 0 ? $"'{Incomplete[0]}' needs a value." : "Give a search query.");
        return string.Join(" && ", parts);
    }

    /// <summary>Spotlight indexes text word by word: a phrase becomes "has all these words" (<see cref="Spotlight"/> then checks text files).</summary>
    internal static string ContentQuery(string text)
    {
        var words = ContentWords(text);
        return "(" + string.Join(" && ", (words.Count > 0 ? words : [text]).Select(w => $"kMDItemTextContent == \"*{Escape(w)}*\"cd")) + ")";
    }

    internal static List<string> ContentWords(string text)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in text + " ")
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(c); continue; }
            if (sb.Length > 0) { words.Add(sb.ToString()); sb.Clear(); }
        }
        return words;
    }

    private static string Not(bool not, string s) => not ? $"!({s})" : s;

    private static string Range(string attribute, string? from, string? to, string upTo) => "(" + string.Join(" && ",
        new[] { from == null ? null : $"{attribute} >= {from}", to == null ? null : $"{attribute} {upTo} {to}" }.OfType<string>()) + ")";

    private static string? Iso(DateTime? local) =>
        local is { } d ? $"$time.iso({d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)})" : null;

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("*", "\\*").Replace("?", "\\?");

    // ---------- parsing helpers ----------

    /// <summary>Splits on spaces, keeping "quoted phrases" (and key:"quoted values") together, with their quotes.</summary>
    private static IEnumerable<string> Tokenize(string text)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static (long? Min, long? Max) ParseSize(string v)
    {
        v = v.Trim().ToLowerInvariant();
        if (v.Contains('-') && !v.StartsWith('-'))
        {
            var parts = v.Split('-', 2);
            return (Bytes(parts[0]), Bytes(parts[1]));
        }
        if (v.StartsWith(">=")) return (Bytes(v[2..]), null);
        if (v.StartsWith('>')) return (Bytes(v[1..]) + 1, null);
        if (v.StartsWith("<=")) return (null, Bytes(v[2..]));
        if (v.StartsWith('<')) return (null, Bytes(v[1..]) - 1);
        if (v == "empty") return (null, 0);
        return Bytes(v) is { } exact ? (exact, exact) : (null, null);
    }

    private static long? Bytes(string v)
    {
        v = v.Trim();
        long mult = 1;
        // Same unit as the Size column: Finder counts in thousands, Explorer in 1024s.
        long k = OperatingSystem.IsMacOS() ? 1000 : 1024;
        foreach (var (suffix, m) in new[] { ("kb", k), ("mb", k * k), ("gb", k * k * k), ("tb", k * k * k * k), ("k", k), ("m", k * k), ("g", k * k * k), ("b", 1L) })
            if (v.EndsWith(suffix)) { mult = m; v = v[..^suffix.Length]; break; }
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n * mult is >= 0 and < long.MaxValue ? (long)(n * mult) : null;
    }

    private static (DateTime? From, DateTime? To) ParseDate(string v)
    {
        v = v.Trim().ToLowerInvariant();
        var today = DateTime.Today;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday
        var monthStart = new DateTime(today.Year, today.Month, 1);
        switch (v)
        {
            case "today": return (today, today.AddDays(1));
            case "yesterday": return (today.AddDays(-1), today);
            case "thisweek": return (weekStart, null);
            case "lastweek": return (weekStart.AddDays(-7), weekStart);
            case "pastweek" or "last7days": return (today.AddDays(-7), null);
            case "thismonth": return (monthStart, null);
            case "lastmonth": return (monthStart.AddMonths(-1), monthStart);
            case "pastmonth" or "last30days": return (today.AddDays(-30), null);
            case "thisyear": return (new DateTime(today.Year, 1, 1), null);
            case "lastyear": return (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year, 1, 1));
            case "pastyear": return (today.AddYears(-1), null);
        }
        if (v.StartsWith('>') && TryDay(v.TrimStart('>', '='), out var after)) return (after, null);
        if (v.StartsWith('<') && TryDay(v.TrimStart('<', '='), out var before)) return (null, before);
        if (v.Length == 4 && int.TryParse(v, out var y) && y is > 1600 and < 9999) return (new DateTime(y, 1, 1), new DateTime(y + 1, 1, 1));
        if (v.Length == 7 && DateTime.TryParseExact(v, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) return (m, m.AddMonths(1));
        return TryDay(v, out var d) ? (d, d.AddDays(1)) : (null, null);
    }

    private static bool TryDay(string v, out DateTime d) =>
        DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ||
        v.Length >= 6 && DateTime.TryParse(v, CultureInfo.CurrentCulture, DateTimeStyles.None, out d);
}
