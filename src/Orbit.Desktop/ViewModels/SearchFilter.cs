using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Orbit.Core;

namespace Orbit.Desktop.ViewModels;

/// <summary>
/// The search box language, shared by value views (filtered here) and searches of the computer (sent to Everything or
/// Spotlight):
///   words           name contains all of them
///   tag:Work  #Work  item has the value;  -tag:Work  !#Work  it doesn't.  tag:"Client: Acme" for spaces
///   team:red       an attribute's value (team:red;blue: either; team:* any value; -team:red: not it).
///                   Values of one attribute count as either-or, everything else must all match.
///   ext:pdf;docx    extension
///   type:folder  type:file
///   size:>10mb  size:&lt;500kb  size:1mb-5mb
///   dm:today  dm:thisweek  dm:lastmonth  dm:2026  dm:2026-12  dm:&gt;2026-12-01   (also modified:)
///   content:invoice  content:"due date"   the file's text contains it (also text:)
/// The search engines understand ext:, size: and dm: themselves, so only the value terms are taken out before searching there.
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
    /// <summary>Values an item must have: one from each group (tag:Red is a group of one; team:red;blue a group of two).</summary>
    public List<IReadOnlyCollection<long>> Tags { get; } = [];
    public List<long> NotTags { get; } = [];
    public List<string> UnknownTags { get; } = [];
    public List<string> Contents { get; } = [];
    /// <summary>The query without value terms, for the search engine.</summary>
    public string EngineQuery { get; private set; } = "";

    public bool HasTagTerms => Tags.Count > 0 || NotTags.Count > 0 || UnknownTags.Count > 0;
    /// <summary>Terms other than words: worth searching below a folder rather than just filtering what's in it.</summary>
    public bool HasTerms => HasTagTerms || Extensions.Count > 0 || MinSize != null || MaxSize != null || From != null || To != null || FoldersOnly != null || Contents.Count > 0;
    public bool IsEmpty => Words.Count == 0 && !HasTerms;

    public static SearchFilter Parse(string text, TagStore store)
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
                    if (store.FindTag(value) is { } tag) { if (neg) f.NotTags.Add(tag.Id); else f.Tags.Add([tag.Id]); }
                    else f.UnknownTags.Add(value);
                    continue; // never sent to the search engine
                case "ext":
                    foreach (var e in value.Split(';', ',', '|')) if (e.Trim('.', ' ').Length > 0) f.Extensions.Add("." + e.Trim('.', ' '));
                    break;
                case "type" or "kind":
                    f.FoldersOnly = value.StartsWith("folder", StringComparison.OrdinalIgnoreCase) || value.StartsWith("dir", StringComparison.OrdinalIgnoreCase);
                    rest.Add(f.FoldersOnly == true ? "folder:" : "file:"); // the engines' own spelling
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
                case not "" when store.FindAttribute(key) is { } attr:
                {
                    var values = store.GetValues(attr.Id);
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
                    continue;
                }
                default:
                    if (token.Trim('"').Length > 0) f.Words.Add(token.Trim('"'));
                    break;
            }
            rest.Add(raw);
        }
        f.EngineQuery = string.Join(' ', rest);
        return f;
    }

    /// <summary>Whether a row matches; <paramref name="contents"/> false skips content: (the search engine already checked it).</summary>
    public bool Matches(ItemRow i) => Matches(i, contents: true);

    public bool Matches(ItemRow i, bool contents)
    {
        foreach (var w in Words)
            if (!i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)) return false;
        if (Extensions.Count > 0 && (i.IsDirectory || !Extensions.Contains(Path.GetExtension(i.Name)))) return false;
        if (FoldersOnly is { } fo && i.IsDirectory != fo) return false;
        if (MinSize is { } min && (i.IsDirectory || i.Entry.Size < min)) return false;
        if (MaxSize is { } max && (i.IsDirectory || i.Entry.Size > max)) return false;
        if (From is { } from && i.Entry.Modified < from) return false;
        if (To is { } to && i.Entry.Modified >= to) return false;
        if (contents && Contents.Count > 0 && (i.IsDirectory || !Contents.All(c => FileText.Contains(i.Path, c)))) return false;
        return MatchesTags(i);
    }

    public bool MatchesTags(ItemRow i)
    {
        if (UnknownTags.Count > 0) return false;
        foreach (var group in Tags)
            if (!group.Any(t => i.Chips.Any(c => c.Id == t))) return false;
        foreach (var t in NotTags) if (i.Chips.Any(c => c.Id == t)) return false;
        return true;
    }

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

/// <summary>
/// "Does this file's text contain X?" for content: in value views, where the search engine doesn't look. Reads UTF-8 or
/// UTF-16 (by BOM), ignoring case. Files over 10 MB and online-only cloud files are skipped (never downloaded). Cached
/// until the file changes.
/// </summary>
public static class FileText
{
    private const long MaxSize = 10 * 1024 * 1024;
    private static readonly ConcurrentDictionary<(string Path, DateTime Modified, long Size, string Text), bool> Cache = new();

    public static bool IsOnlineOnly(FileAttributes a) =>
        (a & FileAttributes.Offline) != 0 || ((int)a & 0x400000) != 0; // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS

    public static bool Contains(string path, string text)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxSize || IsOnlineOnly(info.Attributes)) return false;
            var key = (path.ToLowerInvariant(), info.LastWriteTimeUtc, info.Length, text.ToLowerInvariant());
            if (Cache.TryGetValue(key, out var hit)) return hit;
            if (Cache.Count > 20_000) Cache.Clear();
            var bytes = File.ReadAllBytes(path);
            var encoding = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode
                : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? Encoding.BigEndianUnicode
                : Encoding.UTF8;
            var found = encoding.GetString(bytes).Contains(text, StringComparison.CurrentCultureIgnoreCase);
            Cache[key] = found;
            return found;
        }
        catch { return false; } // locked or unreadable: not a match
    }
}
