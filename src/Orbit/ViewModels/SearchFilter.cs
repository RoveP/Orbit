using System.Globalization;
using System.Text;

namespace Orbit.ViewModels;

/// <summary>
/// The search box language, shared by tag views (filtered here) and folder/PC searches (sent to Everything):
///   words           name contains all of them
///   tag:Work  #Work  item has the tag;  -tag:Work  !#Work  it doesn't.  tag:"Client: Acme" for spaces
///   squad:red       an attribute's value (squad:red;blue: either; squad:* any value; -squad:red: not it).
///                   Values of one attribute count as either-or, everything else must all match.
///   ext:pdf;docx    extension
///   type:folder  type:file
///   size:>10mb  size:&lt;500kb  size:1mb-5mb
///   dm:today  dm:thisweek  dm:lastmonth  dm:2026  dm:2026-12  dm:&gt;2026-12-01   (also modified:)
///   content:invoice  content:"due date"   the file's text contains it (also text:); Everything reads the files, so keep
///                   it to a folder or narrow it with other terms
/// Everything understands ext:, size: and dm: itself, so only the tag terms are taken out before searching there.
/// </summary>
public sealed class SearchFilter
{
    public List<string> Words { get; } = [];
    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public long? MinSize { get; private set; }
    public long? MaxSize { get; private set; }
    public DateTime? From { get; private set; }
    public DateTime? To { get; private set; }
    public bool? FoldersOnly { get; private set; }
    /// <summary>Values an item must have: one from each group (tag:Red is a group of one; squad:red;blue a group of two).</summary>
    public List<IReadOnlyCollection<long>> Tags { get; } = [];
    public List<long> NotTags { get; } = [];
    public List<string> UnknownTags { get; } = [];
    /// <summary>Text the file must contain (content: / text:).</summary>
    public List<string> Contents { get; } = [];
    /// <summary>The query without tag terms, for Everything.</summary>
    public string EverythingQuery { get; private set; } = "";

    public bool HasTagTerms => Tags.Count > 0 || NotTags.Count > 0 || UnknownTags.Count > 0;
    public bool IsEmpty => Words.Count == 0 && Contents.Count == 0 && Extensions.Count == 0 && MinSize == null && MaxSize == null && From == null && To == null && FoldersOnly == null && !HasTagTerms;

    public static SearchFilter Parse(string text)
    {
        var f = new SearchFilter();
        var rest = new List<string>();
        foreach (var raw in Tokenize(text))
        {
            var neg = raw.StartsWith('-') || raw.StartsWith('!');
            var token = neg ? raw[1..] : raw;
            string key = "", value = token;
            if (token.StartsWith('#') && token.Length > 1) { key = "tag"; value = token[1..]; }
            else
            {
                var colon = token.IndexOf(':');
                if (colon > 0 && !token.StartsWith('"')) { key = token[..colon].ToLowerInvariant(); value = token[(colon + 1)..]; }
            }
            value = value.Trim('"');

            switch (key)
            {
                case "tag" or "tags":
                    if (App.Tags.FindTag(value) is { } tag) { if (neg) f.NotTags.Add(tag.Id); else f.Tags.Add([tag.Id]); }
                    else f.UnknownTags.Add(value);
                    continue; // never sent to Everything
                case "ext":
                    foreach (var e in value.Split(';', ',', '|')) if (e.Trim('.', ' ').Length > 0) f.Extensions.Add("." + e.Trim('.', ' '));
                    break;
                case "type" or "kind":
                    f.FoldersOnly = value.StartsWith("folder", StringComparison.OrdinalIgnoreCase) || value.StartsWith("dir", StringComparison.OrdinalIgnoreCase);
                    // Everything's own spelling
                    rest.Add(f.FoldersOnly == true ? "folder:" : "file:");
                    continue;
                case "content" or "text":
                    if (value.Length == 0) continue;
                    f.Contents.Add(value);
                    rest.Add("content:" + (value.Contains(' ') ? $"\"{value}\"" : value));
                    continue;
                case "folder" when value.Length == 0: f.FoldersOnly = true; break;
                case "file" when value.Length == 0: f.FoldersOnly = false; break;
                case "size":
                    ParseSize(value, f);
                    break;
                case "dm" or "datemodified" or "modified":
                    ParseDate(value, f);
                    if (key != "dm") { rest.Add((neg ? "!" : "") + "dm:" + value); continue; }
                    break;
                case not "" when App.Tags.FindAttribute(key) is { } attr:
                {
                    // squad:red  squad:red;blue  squad:*  (-squad:… excludes)
                    var values = App.Tags.GetValues(attr.Id);
                    var target = new List<long>();
                    if (value.Trim() == "*")
                    {
                        if (values.Count == 0) f.UnknownTags.Add(attr.Name + ": *");
                        target.AddRange(values.Select(v => v.Id));
                    }
                    else
                        foreach (var part in value.Split(';', ',', '|').Select(p => p.Trim()).Where(p => p.Length > 0))
                        {
                            if (values.FirstOrDefault(v => v.Name.Equals(part, StringComparison.CurrentCultureIgnoreCase)) is { } match) target.Add(match.Id);
                            else f.UnknownTags.Add($"{attr.Name}: {part}");
                        }
                    if (neg) f.NotTags.AddRange(target);
                    else if (target.Count > 0) f.Tags.Add(target);
                    continue; // never sent to Everything
                }
                default:
                    if (token.Trim('"').Length > 0) f.Words.Add(token.Trim('"'));
                    break;
            }
            rest.Add(raw);
        }
        f.EverythingQuery = string.Join(' ', rest);
        return f;
    }

    public bool Matches(ItemViewModel i)
    {
        foreach (var w in Words)
            if (!i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)) return false;
        if (Extensions.Count > 0 && (i.IsDirectory || !Extensions.Contains(Path.GetExtension(i.Name)))) return false;
        if (FoldersOnly is { } fo && i.IsDirectory != fo) return false;
        if (MinSize is { } min && (i.IsDirectory || i.Size < min)) return false;
        if (MaxSize is { } max && (i.IsDirectory || i.Size > max)) return false;
        if (From is { } from && i.Modified < from) return false;
        if (To is { } to && i.Modified >= to) return false;
        if (Contents.Count > 0 && (i.IsDirectory || !Contents.All(c => FileText.Contains(i.FullPath, c)))) return false;
        return MatchesTags(i);
    }

    public bool MatchesTags(ItemViewModel i)
    {
        if (UnknownTags.Count > 0) return false;
        foreach (var group in Tags)
            if (!group.Any(t => i.Tags.Any(c => c.Id == t))) return false;
        foreach (var t in NotTags) if (i.Tags.Any(c => c.Id == t)) return false;
        return true;
    }

    // ---------- parsing helpers ----------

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

    private static void ParseSize(string v, SearchFilter f)
    {
        v = v.Trim().ToLowerInvariant();
        if (v.Contains('-') && !v.StartsWith('-'))
        {
            var parts = v.Split('-', 2);
            f.MinSize = Bytes(parts[0]);
            f.MaxSize = Bytes(parts[1]);
            return;
        }
        if (v.StartsWith(">=")) f.MinSize = Bytes(v[2..]);
        else if (v.StartsWith('>')) f.MinSize = Bytes(v[1..]) + 1;
        else if (v.StartsWith("<=")) f.MaxSize = Bytes(v[2..]);
        else if (v.StartsWith('<')) f.MaxSize = Bytes(v[1..]) - 1;
        else if (v == "empty") f.MaxSize = 0;
        else if (Bytes(v) is { } exact) { f.MinSize = exact; f.MaxSize = exact; }
    }

    private static long? Bytes(string v)
    {
        v = v.Trim();
        long mult = 1;
        foreach (var (suffix, m) in new[] { ("kb", 1L << 10), ("mb", 1L << 20), ("gb", 1L << 30), ("tb", 1L << 40), ("k", 1L << 10), ("m", 1L << 20), ("g", 1L << 30), ("b", 1L) })
            if (v.EndsWith(suffix)) { mult = m; v = v[..^suffix.Length]; break; }
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? (long)(n * mult) : null;
    }

    private static void ParseDate(string v, SearchFilter f)
    {
        v = v.Trim().ToLowerInvariant();
        var today = DateTime.Today;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday
        var monthStart = new DateTime(today.Year, today.Month, 1);
        (DateTime?, DateTime?) range = v switch
        {
            "today" => (today, today.AddDays(1)),
            "yesterday" => (today.AddDays(-1), today),
            "thisweek" => (weekStart, null),
            "lastweek" => (weekStart.AddDays(-7), weekStart),
            "pastweek" or "last7days" => (today.AddDays(-7), null),
            "thismonth" => (monthStart, null),
            "lastmonth" => (monthStart.AddMonths(-1), monthStart),
            "pastmonth" or "last30days" => (today.AddDays(-30), null),
            "thisyear" => (new DateTime(today.Year, 1, 1), null),
            "lastyear" => (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year, 1, 1)),
            "pastyear" => (today.AddYears(-1), null),
            _ => (null, null),
        };
        if (range.Item1 != null || range.Item2 != null) { (f.From, f.To) = range; return; }
        if (v.StartsWith('>') && TryDay(v.TrimStart('>', '='), out var after)) { f.From = after; return; }
        if (v.StartsWith('<') && TryDay(v.TrimStart('<', '='), out var before)) { f.To = before; return; }
        if (v.Length == 4 && int.TryParse(v, out var y)) { f.From = new DateTime(y, 1, 1); f.To = f.From.Value.AddYears(1); return; }
        if (v.Length == 7 && DateTime.TryParseExact(v, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) { f.From = m; f.To = m.AddMonths(1); return; }
        if (TryDay(v, out var d)) { f.From = d; f.To = d.AddDays(1); }
    }

    private static bool TryDay(string v, out DateTime d) =>
        DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ||
        DateTime.TryParse(v, CultureInfo.CurrentCulture, DateTimeStyles.None, out d);
}
