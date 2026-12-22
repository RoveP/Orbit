using System.Diagnostics;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// Searches by name with Spotlight (<c>mdfind</c>), translating the common part of Everything's syntax:
/// words (all must be in the name, <c>*</c> as a wildcard), <c>!word</c>, <c>"quoted words"</c>, <c>ext:pdf;md</c>,
/// <c>file:</c>, <c>folder:</c>, <c>path:Projects</c> (in the full path), <c>parent:"/some/folder"</c> (directly inside), <c>under:"/some/folder"</c> (anywhere below), <c>content:word</c> (in the text), <c>size:</c> (left for the caller to check),
/// and <c>dm:</c>/<c>dc:</c> with today, yesterday, thisweek, thismonth or thisyear.
/// Spotlight leaves out folders it doesn't index (system folders, ones excluded in System Settings, most hidden ones).
/// </summary>
public sealed class SpotlightSearch : IFileSearch
{
    public string Name => "Spotlight";

    public async Task<FileSearchResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default)
    {
        var q = Translate(query);
        var psi = new ProcessStartInfo("/usr/bin/mdfind") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("-0");
        if (q.OnlyIn != null)
        {
            psi.ArgumentList.Add("-onlyin");
            psi.ArgumentList.Add(q.OnlyIn);
        }
        psi.ArgumentList.Add(q.Spotlight);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Spotlight (mdfind) didn't start.");
        using var reg = ct.Register(() => { try { p.Kill(); } catch { /* already gone */ } });
        _ = p.StandardError.ReadToEndAsync(ct);

        var items = new List<FileEntry>();
        var total = 0;
        var sb = new StringBuilder();
        var buf = new char[16 * 1024];
        int n;
        while ((n = await p.StandardOutput.ReadAsync(buf, ct)) > 0)
        {
            for (var i = 0; i < n; i++)
            {
                if (buf[i] != '\0') { sb.Append(buf[i]); continue; }
                var path = sb.ToString();
                sb.Clear();
                if (!q.Accepts(path)) continue;
                total++;
                if (items.Count < maxResults && FileIdentity.GetEntry(path) is { } e) items.Add(e);
            }
        }
        await p.WaitForExitAsync(ct);
        return new FileSearchResult(total, items);
    }

    public void Dispose() { }

    /// <summary>A translated query: the Spotlight query string, an optional folder to search in, and filters mdfind can't do.</summary>
    public sealed record Translated(string Spotlight, string? OnlyIn, string? DirectParent, List<string> PathContains)
    {
        public bool Accepts(string path)
        {
            if (DirectParent != null && !string.Equals(Path.GetDirectoryName(path.TrimEnd('/')), DirectParent, StringComparison.OrdinalIgnoreCase)) return false;
            return PathContains.All(s => path.Contains(s, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Turns an Everything-style query into a Spotlight one. Throws <see cref="ArgumentException"/> for an empty query.</summary>
    public static Translated Translate(string query)
    {
        var parts = new List<string>();
        string? onlyIn = null, parent = null;
        var pathContains = new List<string>();
        foreach (var token in Tokenize(query))
        {
            var neg = token.StartsWith('!');
            var t = neg ? token[1..] : token;
            var colon = t.IndexOf(':');
            var key = colon > 0 ? t[..colon].ToLowerInvariant() : "";
            var val = colon > 0 ? t[(colon + 1)..] : t;
            string? clause = key switch
            {
                "ext" => "(" + string.Join(" || ", val.Split(';', StringSplitOptions.RemoveEmptyEntries)
                             .Select(x => $"kMDItemFSName == \"*.{Escape(x.TrimStart('.'))}\"c")) + ")",
                "folder" => "kMDItemContentType == \"public.folder\"",
                "file" => "kMDItemContentType != \"public.folder\"",
                "dm" => DateClause("kMDItemFSContentChangeDate", val),
                "dc" => DateClause("kMDItemFSCreationDate", val),
                "content" => $"kMDItemTextContent == \"{Escape(val)}\"cd",
                "path" or "parent" or "under" or "size" => null, // size: Orbit checks the results itself
                _ => NameClause(colon > 0 && !IsKnownPrefix(key) ? t : val),
            };
            if (key == "path") { pathContains.Add(val); continue; }
            if (key == "under") { onlyIn = Path.GetFullPath(val).TrimEnd('/') is { Length: > 0 } u ? u : "/"; continue; }
            if (key == "parent") { parent = onlyIn = Path.GetFullPath(val).TrimEnd('/') is { Length: > 0 } f ? f : "/"; continue; }
            if (clause == null || clause == "()") continue;
            parts.Add(neg ? $"!({clause})" : clause);
        }
        if (parts.Count == 0 && onlyIn == null && pathContains.Count == 0) throw new ArgumentException("Give a search query.");
        // A query with only a parent: or path: still needs a Spotlight clause: every item has a name.
        if (parts.Count == 0) parts.Add("kMDItemFSName == \"*\"");
        return new Translated(string.Join(" && ", parts), onlyIn, parent, pathContains);
    }

    private static bool IsKnownPrefix(string key) => key is "ext" or "folder" or "file" or "dm" or "dc" or "path" or "parent" or "under" or "size" or "content";

    private static string NameClause(string word)
    {
        var w = Escape(word);
        var pattern = word.Contains('*') ? w : $"*{w}*";
        return $"kMDItemFSName == \"{pattern.Replace('?', '*')}\"cd";
    }

    private static string? DateClause(string attr, string when) => when.ToLowerInvariant() switch
    {
        "today" => $"{attr} >= $time.today",
        "yesterday" => $"({attr} >= $time.today(-1) && {attr} < $time.today)",
        "thisweek" => $"{attr} >= $time.this_week",
        "thismonth" => $"{attr} >= $time.this_month",
        "thisyear" => $"{attr} >= $time.this_year",
        "lastweek" => $"({attr} >= $time.this_week(-1) && {attr} < $time.this_week)",
        "lastmonth" => $"({attr} >= $time.this_month(-1) && {attr} < $time.this_month)",
        _ => null, // other date forms aren't translated: ignore rather than match nothing
    };

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Splits on spaces, keeping "quoted parts" together (quotes removed), like Everything.</summary>
    private static IEnumerable<string> Tokenize(string query)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in query)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) yield return sb.ToString();
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
