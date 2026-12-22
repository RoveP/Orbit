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
    /// Runs a search over the whole computer. On Windows the query is full Everything syntax. On macOS it takes the search
    /// box's language (<see cref="SearchQuery"/>): plain words (matched against file names, like Everything), <c>-word</c>,
    /// <c>ext:</c>, <c>type:</c>, <c>size:</c>, <c>dm:</c>, <c>content:</c> and, given <paramref name="tags"/>, <c>tag:</c>
    /// and attribute terms; or a raw Spotlight query (anything containing <c>kMDItem</c>).
    /// </summary>
    public static async Task<EverythingResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default, TagStore? tags = null)
    {
        if (OperatingSystem.IsWindows()) return await EverythingAsync(query, maxResults, ct);
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Whole-computer search isn't supported on this OS yet.");
        if (query.Contains("kMDItem", StringComparison.Ordinal)) return await Spotlight.RunAsync(query, null, maxResults, null, ct);
        var q = SearchQuery.Parse(query, tags);
        if (tags == null && q.UnknownTags.Count > 0) throw new ArgumentException("tag: needs the tag database.");
        var r = await SearchAsync(q, null, tags, maxResults, ct);
        if (r.Items.Count == 0 && r.Note != null) throw new ArgumentException(r.Note);
        return new EverythingResult(r.Total, r.Items) { RawSizes = r.Items.Select(i => i.Size).ToList() };
    }

    private static async Task<EverythingResult> EverythingAsync(string query, int maxResults, CancellationToken ct)
    {
        if (!await Task.Run(() => EverythingClient.EnsureRunning(TimeSpan.FromSeconds(5)), ct)) // blocks while it starts
            throw new InvalidOperationException(EverythingClient.FindExe() == null ? "Everything (voidtools.com) is not installed." : "Everything is not running and didn't start.");
        using var ev = new EverythingClient();
        return await ev.SearchAsync(query, maxResults, ct);
    }

    /// <summary>What a search found. <paramref name="Total"/> counts matches beyond the limit too; <paramref name="Note"/> is for the status bar.</summary>
    public sealed record Found(List<FileEntry> Items, int Total, string? Note = null);

    /// <summary>
    /// The app's search: the whole computer, or everything below <paramref name="folder"/>. With value terms the tag database is
    /// asked, which finds every match; otherwise the search index (Everything, Spotlight). Spotlight skips some places and can lag
    /// behind, so on macOS a folder is also read directly, for a few seconds at most.
    /// </summary>
    public static async Task<Found> SearchAsync(SearchQuery q, string? folder, TagStore? tags, int maxResults, CancellationToken ct)
    {
        if (q.UnknownTags.Count > 0) return new([], 0, "no value called " + string.Join(", ", q.UnknownTags.Select(t => $"\"{t}\"")));
        if (q.IsEmpty) return new([], 0, q.Incomplete.Count > 0 ? $"{q.Incomplete[0]} needs a value" : null);
        folder = folder == null ? null : TagStore.Normalize(folder);

        if (tags != null && q.Tags.Count > 0)
        {
            var hits = await Task.Run(() => tags.QueryGroups(q.Tags, TagMatch.All, q.NotTags), ct);
            var indexed = await IndexedContentAsync(q, ct);
            var items = await Task.Run(() => hits.Where(h => h.Entry != null && !ct.IsCancellationRequested && IsBelow(h.Entry.FullPath, folder)
                && q.Matches(h.Entry, h.TagIds) && q.MatchesContent(h.Entry, indexed)).Select(h => h.Entry!).ToList(), ct);
            return new(items, items.Count);
        }

        // Without anything else to go on, content: would read every file on the computer.
        if (q.HasContent && folder == null && !q.HasFileTerms)
        {
            if (OperatingSystem.IsWindows() || q.Contents.Count == 0)
                return new([], 0, "searching inside files needs a folder, or something to narrow it, like ext:txt or dm:thisyear");
        }
        // Only "-tag:x": nothing to look for on the whole computer.
        if (!q.HasFileTerms && !q.HasContent && folder == null) return new([], 0, "add a word, ext: or another value to look for");

        bool NotExcluded(FileEntry e) => q.NotTags.Count == 0 || tags == null || q.MatchesTags(tags.GetTagIds(e));
        Found Kept(EverythingResult r)
        {
            var items = r.Items.Where(NotExcluded).ToList();
            return new(items, r.TotalCount - (r.Items.Count - items.Count), FirstOf(r.Items.Count, r.TotalCount));
        }

        if (OperatingSystem.IsWindows())
        {
            var scope = folder == null ? "" : $"\"{folder.TrimEnd('\\')}\\\" ";
            var r = await EverythingAsync(scope + q.EverythingQuery, maxResults, ct);
            return Kept(r);
        }

        if (folder == null)
        {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Whole-computer search isn't supported on this OS yet.");
            var r = await Spotlight.RunAsync(q.ToSpotlight(), null, maxResults, q, ct);
            return Kept(r);
        }

        // The home folder and what's above it are too big to read, and well covered by Spotlight.
        var home = TagStore.Normalize(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var walk = IsBelow(home, folder) || home.Equals(folder, FileIdentity.PathComparison)
            ? null
            : Task.Run(() => FileWalk.Find(folder, e => q.Matches(e, q.NotTags.Count == 0 || tags == null ? [] : tags.GetTagIds(e)) && q.MatchesContent(e),
                maxResults, TimeSpan.FromSeconds(q.HasContent ? 8 : 4), ct), ct);
        var index = new EverythingResult(0, []);
        if (OperatingSystem.IsMacOS() && (q.HasFileTerms || q.HasContent))
        {
            try { index = await Spotlight.RunAsync(q.ToSpotlight(), folder, maxResults, q, ct); }
            catch (Exception ex) when (walk != null && ex is InvalidOperationException or TimeoutException) { /* the folder is still read below */ }
        }
        if (walk == null)
        {
            if (index.Items.Count == 0 && !q.HasFileTerms && !q.HasContent) return new([], 0, "add a word, ext: or another value to look for");
            return Kept(index);
        }
        var (walked, complete) = await walk;
        var all = index.Items.Where(NotExcluded).Concat(walked).DistinctBy(e => e.FullPath.Normalize(), FileIdentity.PathComparer).ToList();
        var total = Math.Max(all.Count, index.TotalCount);
        if (all.Count > maxResults) all = all.Take(maxResults).ToList();
        return new(all, total, FirstOf(all.Count, total, all.Count >= maxResults)
            ?? (complete || index.Items.Count > 0 ? null : "this folder is big and not in the search index: only part of it was searched"));
    }

    private static string? FirstOf(int shown, int total, bool capped = true) =>
        capped && total > shown && shown > 0 ? total >= Spotlight.MaxCounted - shown && OperatingSystem.IsMacOS()
            ? $"showing the first {shown:N0} of many matches: type more to narrow it down"
            : $"showing the first {shown:N0} of {total:N0} matches" : null;

    private static bool IsBelow(string path, string? folder)
    {
        if (folder == null) return true;
        var root = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return TagStore.Normalize(path).StartsWith(root, FileIdentity.PathComparison);
    }

    /// <summary>
    /// macOS: for each content: text, the files Spotlight's index has it in (PDFs and Office documents included), for views that
    /// aren't searched by Spotlight themselves. Null elsewhere: files are read directly.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, HashSet<string>>?> IndexedContentAsync(SearchQuery q, CancellationToken ct)
    {
        if (!q.HasContent || !OperatingSystem.IsMacOS()) return null;
        var map = new Dictionary<string, HashSet<string>>();
        foreach (var text in q.Contents.Concat(q.NotContents).Distinct())
        {
            try
            {
                var paths = (await Spotlight.PathsAsync(SearchQuery.ContentQuery(text), null, 50_000, ct)).Paths;
                map[text] = paths.ToHashSet(FileIdentity.PathComparer);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
        }
        return map;
    }
}

/// <summary>Looks through a folder and everything below it, for what a search index doesn't cover.</summary>
public static class FileWalk
{
    // Folders shown as one file, and libraries with thousands of internal files.
    private static readonly string[] Packages = [".app", ".framework", ".bundle", ".photoslibrary", ".musiclibrary", ".tvlibrary", ".imovielibrary", ".fcpbundle", ".xcodeproj", ".plugin", ".kext"];

    /// <summary>Matches, at most <paramref name="max"/>, and whether everything was looked at within <paramref name="budget"/>. Hidden items are skipped, links not followed.</summary>
    public static (List<FileEntry> Items, bool Complete) Find(string folder, Func<FileEntry, bool> matches, int max, TimeSpan budget, CancellationToken ct)
    {
        var found = new List<FileEntry>();
        var clock = Stopwatch.StartNew();
        var todo = new Queue<string>(); // nearest folders first
        todo.Enqueue(folder);
        while (todo.TryDequeue(out var dir))
        {
            List<FileEntry> entries;
            try { entries = FileIdentity.ListDirectory(dir); }
            catch { continue; } // no access, or gone
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (clock.Elapsed > budget) return (found, false);
                if (e.Name.StartsWith('.') || (e.Attributes & FileAttributes.Hidden) != 0) continue;
                if (matches(e)) { found.Add(e); if (found.Count >= max) return (found, false); }
                if (e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) == 0 && !Packages.Any(p => e.Name.EndsWith(p, StringComparison.OrdinalIgnoreCase)))
                    todo.Enqueue(e.FullPath);
            }
        }
        return (found, true);
    }
}

/// <summary>Searches with macOS Spotlight by running /usr/bin/mdfind.</summary>
public static class Spotlight
{
    public const string Mdfind = "/usr/bin/mdfind";

    /// <summary>Counting stops here (or at the number asked for), so a query that matches most of the disk doesn't take long.</summary>
    internal const int MaxCounted = 20_000;

    /// <summary>
    /// Runs a query in Spotlight's own language, below <paramref name="folder"/> or everywhere. With <paramref name="check"/>, results
    /// are checked against the files as they are now (the index can lag), and phrases inside text files are looked up.
    /// </summary>
    internal static async Task<EverythingResult> RunAsync(string spotlightQuery, string? folder, int maxResults, SearchQuery? check, CancellationToken ct)
    {
        var (paths, total) = await PathsAsync(spotlightQuery, folder, maxResults, ct);
        paths.Sort(FileIdentity.PathComparer);
        return await Task.Run(() =>
        {
            var items = new List<FileEntry>(paths.Count);
            // Spotlight only knows which words are in a file, not whether they follow each other.
            var phrases = check?.Contents.Where(c => SearchQuery.ContentWords(c) is not [var w] || w != c).ToList() ?? [];
            foreach (var p in paths)
            {
                ct.ThrowIfCancellationRequested();
                // Null: deleted since Spotlight indexed it.
                if (FileIdentity.GetEntry(p) is { } e && (check == null || check.MatchesFacts(e)) && phrases.All(t => HasPhrase(e, t))) items.Add(e);
                else total--;
            }
            return new EverythingResult(Math.Max(total, items.Count), items) { RawSizes = items.Select(i => i.Size).ToList() };
        }, ct);
    }

    /// <summary>True unless this is a plain text file without the phrase. PDFs, documents and web pages can't be checked this way: Spotlight's word is taken.</summary>
    private static bool HasPhrase(FileEntry e, string phrase) =>
        e.Size > 10 * 1024 * 1024 || Path.GetExtension(e.Name).ToLowerInvariant() is ".rtf" or ".html" or ".htm" or ".pdf" or ".webloc" or ".eml" or ".emlx"
        || FileText.IsOnlineOnly(e.FullPath, e.Attributes) || !FileText.LooksLikeText(e.FullPath) || FileText.Contains(e.FullPath, phrase);

    /// <summary>The paths mdfind prints, at most <paramref name="maxResults"/>, and how many there were in all.</summary>
    internal static async Task<(List<string> Paths, int Total)> PathsAsync(string spotlightQuery, string? folder, int maxResults, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Mdfind)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-0"); // NUL-separated: file names can contain newlines
        if (folder != null) { psi.ArgumentList.Add("-onlyin"); psi.ArgumentList.Add(folder); }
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
            if (total >= Math.Max(MaxCounted, maxResults)) { try { proc.Kill(); } catch { } break; }
        }
        await proc.WaitForExitAsync(CancellationToken.None);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (timeout.IsCancellationRequested && total == 0) throw new TimeoutException("Spotlight did not answer.");
        if (proc.ExitCode != 0 && total == 0)
        {
            var err = (await stderr).Trim();
            if (err.Length > 0) throw new InvalidOperationException("Spotlight: " + err);
        }

        return (paths, total);
    }

    /// <summary>Turns a search (without value terms) into a Spotlight query. Raw Spotlight queries pass through.</summary>
    public static string ToSpotlightQuery(string query) =>
        query.Contains("kMDItem", StringComparison.Ordinal) ? query : SearchQuery.Parse(query, null).ToSpotlight();
}
