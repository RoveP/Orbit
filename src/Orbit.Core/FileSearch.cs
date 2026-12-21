using System.Diagnostics;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// Whole-computer file search: Everything on Windows, Spotlight (mdfind) on macOS. Not available on Linux yet.
/// </summary>
public static class FileSearch
{
    /// <summary>"Everything", "Spotlight" or "none".</summary>
    public static string ProviderName =>
        OperatingSystem.IsWindows() ? "Everything" : OperatingSystem.IsMacOS() ? "Spotlight" : "none";

    public static bool IsAvailable =>
        OperatingSystem.IsWindows() ? EverythingClient.IsRunning : OperatingSystem.IsMacOS() && File.Exists(Spotlight.Mdfind);

    /// <summary>
    /// Runs a search. On Windows the query is full Everything syntax. On macOS it takes plain words (matched against
    /// file names, like Everything), <c>ext:pdf;docx</c> and <c>type:file|folder</c>, or a raw Spotlight query
    /// (anything containing <c>kMDItem</c>).
    /// </summary>
    public static async Task<EverythingResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!await Task.Run(() => EverythingClient.EnsureRunning(TimeSpan.FromSeconds(5)), ct)) // blocks while it starts
                throw new InvalidOperationException(EverythingClient.FindExe() == null ? "Everything (voidtools.com) is not installed." : "Everything is not running and didn't start.");
            using var ev = new EverythingClient();
            return await ev.SearchAsync(query, maxResults, ct);
        }
        if (OperatingSystem.IsMacOS()) return await Spotlight.SearchAsync(query, maxResults, ct);
        throw new PlatformNotSupportedException("Whole-computer search isn't supported on this OS yet.");
    }
}

/// <summary>Searches with macOS Spotlight by running /usr/bin/mdfind.</summary>
public static class Spotlight
{
    public const string Mdfind = "/usr/bin/mdfind";

    // Reading stops here so a query that matches most of the disk doesn't run for minutes.
    private const int MaxCounted = 100_000;

    public static async Task<EverythingResult> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        var spotlightQuery = ToSpotlightQuery(query);
        var psi = new ProcessStartInfo(Mdfind)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-0"); // NUL-separated: file names can contain newlines
        psi.ArgumentList.Add(spotlightQuery);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start mdfind.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var reg = linked.Token.Register(() => { try { proc.Kill(); } catch { /* already exited */ } });
        var stderr = proc.StandardError.ReadToEndAsync(CancellationToken.None); // read alongside stdout so neither pipe fills up

        var paths = new List<string>();
        var total = 0;
        var sb = new StringBuilder();
        var buf = new char[8192];
        var reader = proc.StandardOutput;
        int n;
        while ((n = await reader.ReadAsync(buf.AsMemory(), CancellationToken.None)) > 0)
        {
            for (var i = 0; i < n; i++)
            {
                if (buf[i] != '\0') { sb.Append(buf[i]); continue; }
                total++;
                if (paths.Count < maxResults) paths.Add(sb.ToString());
                sb.Clear();
            }
            if (total >= MaxCounted) { try { proc.Kill(); } catch { } break; }
        }
        await proc.WaitForExitAsync(CancellationToken.None);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (timeout.IsCancellationRequested && total == 0) throw new TimeoutException("Spotlight did not answer.");
        if (proc.ExitCode != 0 && total == 0)
        {
            var err = (await stderr).Trim();
            if (err.Length > 0) throw new InvalidOperationException("Spotlight: " + err);
        }

        paths.Sort(FileIdentity.PathComparer);
        var items = new List<FileEntry>(paths.Count);
        var raw = new List<long>(paths.Count);
        foreach (var p in paths)
        {
            var e = FileIdentity.GetEntry(p);
            if (e == null) continue; // deleted since Spotlight indexed it
            items.Add(e);
            raw.Add(e.Size);
        }
        return new EverythingResult(total, items) { RawSizes = raw };
    }

    /// <summary>Turns plain words, ext: and type: into a Spotlight query. Raw Spotlight queries pass through.</summary>
    public static string ToSpotlightQuery(string query)
    {
        if (query.Contains("kMDItem", StringComparison.Ordinal)) return query;
        var parts = new List<string>();
        foreach (var term in SplitTerms(query))
        {
            var colon = term.IndexOf(':');
            var key = colon > 0 ? term[..colon].ToLowerInvariant() : "";
            var value = colon > 0 ? term[(colon + 1)..] : term;
            switch (key)
            {
                case "ext":
                    var exts = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(x => $"kMDItemFSName == \"*.{Escape(x.TrimStart('.'))}\"c").ToList();
                    if (exts.Count == 0) throw new ArgumentException("ext: needs at least one extension.");
                    parts.Add("(" + string.Join(" || ", exts) + ")");
                    break;
                case "type":
                    parts.Add(value.ToLowerInvariant() switch
                    {
                        "folder" or "dir" => "kMDItemContentType == \"public.folder\"",
                        "file" => "kMDItemContentType != \"public.folder\"",
                        _ => throw new ArgumentException($"Unknown type '{value}'. Use type:file or type:folder."),
                    });
                    break;
                case "":
                    if (term.StartsWith('-') || term.StartsWith('!'))
                        throw new ArgumentException($"Excluding words ('{term}') isn't supported on Mac yet.");
                    parts.Add($"kMDItemFSName == \"*{Escape(value)}*\"cd");
                    break;
                default:
                    throw new ArgumentException($"'{key}:' isn't supported on Mac yet. Use plain words, ext: and type:, or a Spotlight query.");
            }
        }
        if (parts.Count == 0) throw new ArgumentException("Give a search query.");
        return string.Join(" && ", parts);
    }

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("*", "\\*").Replace("?", "\\?");

    /// <summary>Splits on spaces, keeping "quoted phrases" (and key:"quoted values") together.</summary>
    private static IEnumerable<string> SplitTerms(string q)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in q)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
