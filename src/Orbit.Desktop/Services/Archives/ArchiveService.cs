using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace Orbit.Desktop.Services.Archives;

/// <summary>
/// Archives as folders, extracting and compressing. ZIP is handled in-process (System.IO.Compression), so it works the same
/// everywhere and can carry values in its comment; 7z, RAR, tar(.gz/.xz/.bz2/.zst), ISO and CAB go through the system's
/// bsdtar (see <see cref="Tar"/>). Paths inside an archive use '/', with no leading or trailing '/'; "" is the root.
/// </summary>
/// <remarks>
/// Values travel with archives: compressing stores them (<see cref="ArchiveTags"/>), extracting puts them back. Everything
/// that creates files returns what it created, so the caller can undo it by deleting that.
/// </remarks>
public sealed class ArchiveService(AppServices services)
{
    private static readonly string[] Extensions = [".zip", ".7z", ".rar", ".tar", ".tgz", ".tbz2", ".txz", ".gz", ".bz2", ".xz", ".zst", ".iso", ".cab"];
    private static readonly StringComparison Cmp = StringComparison.OrdinalIgnoreCase;

    /// <summary>An existing file Orbit can open like a folder, by its extension.</summary>
    public static bool IsArchive(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && File.Exists(path);

    /// <summary>
    /// Double-click opens it like a folder. Only zip: other archives (an .iso, a .tar.gz) are more often meant for another
    /// app, so they open as folders from the context menu instead.
    /// </summary>
    public static bool OpensOnDoubleClick(string path) => IsZip(path) && File.Exists(path);

    private static bool IsZip(string path) => Path.GetExtension(path).Equals(".zip", Cmp);

    /// <summary>Name without archive extensions, for the folder it's extracted to: "photos.tar.gz" → "photos".</summary>
    public static string StemOf(string archive)
    {
        var name = Path.GetFileName(archive);
        foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst" })
            if (name.EndsWith(ext, Cmp)) return name[..^ext.Length];
        return Path.GetFileNameWithoutExtension(name);
    }

    // ---------- paths ----------

    /// <summary>
    /// The path an item inside an archive carries in the file list: the archive's path, a separator, then the inner path
    /// with the system's separators ("C:\x\a.zip\docs\brief.txt").
    /// </summary>
    public static string ItemPath(string archive, string inner) =>
        inner.Length == 0 ? archive : archive + Path.DirectorySeparatorChar + inner.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>The inner path of an item made by <see cref="ItemPath"/>.</summary>
    public static string InnerOf(string archive, string itemPath) =>
        itemPath.Length > archive.Length + 1 ? itemPath[(archive.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/').Trim('/') : "";

    /// <summary>A typed path that goes into an archive ("C:\x\a.zip\docs") → the archive and the folder inside it; null if none.</summary>
    public static (string Archive, string Inner)? Locate(string path)
    {
        for (var p = Path.TrimEndingDirectorySeparator(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if (IsArchive(p)) return (p, InnerOf(p, path));
        return null;
    }

    /// <summary>An entry name as tar or zip store it → our inner path: '/' between folders, no "./", no leading or trailing '/'.</summary>
    public static string Normalize(string name) =>
        string.Join('/', name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "."));

    /// <summary>
    /// An entry that would be written outside the folder it's extracted to ("zip slip"): "../x", "/etc/x" or "C:\x".
    /// </summary>
    internal static bool IsUnsafe(string name)
    {
        var n = name.Replace('\\', '/');
        if (n.StartsWith('/') || (n.Length >= 2 && char.IsAsciiLetter(n[0]) && n[1] == ':')) return true;
        return n.Split('/').Any(s => s == "..");
    }

    private static string NameOf(string inner) => inner[(inner.LastIndexOf('/') + 1)..];
    private static string ParentOf(string inner) => inner.LastIndexOf('/') is var slash and >= 0 ? inner[..slash] : "";

    // ---------- listing ----------

    private sealed record Raw(string Name, bool IsFolder, long Size, DateTime Modified);
    private sealed record Listing(DateTime Stamp, long Length, List<Raw> Raw, IReadOnlyList<ArchiveEntry> Entries);

    // Browsing into a folder of an archive lists it again; a big 7z takes a while to list, so keep it until the file changes.
    private static readonly ConcurrentDictionary<string, Listing> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every entry, with folders that only exist as part of a path added, sorted by path. Orbit's hidden value list is left out.</summary>
    public static async Task<IReadOnlyList<ArchiveEntry>> ListAsync(string archive, CancellationToken ct) => (await ListingAsync(archive, ct).ConfigureAwait(false)).Entries;

    private static async Task<Listing> ListingAsync(string archive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        archive = Path.GetFullPath(archive);
        var info = new FileInfo(archive);
        if (!info.Exists) throw new ArchiveException($"“{info.Name}” isn't there any more.");
        if (Cache.TryGetValue(archive, out var cached) && cached.Stamp == info.LastWriteTimeUtc && cached.Length == info.Length) return cached;

        var archiveTime = info.LastWriteTime;
        var raw = IsZip(archive)
            ? await Task.Run(() => ListZip(archive, ct), ct).ConfigureAwait(false)
            : (await Tar.ListAsync(archive, ct).ConfigureAwait(false)).Select(l => new Raw(l.Name, l.IsFolder, l.Size, l.Modified ?? archiveTime)).ToList();

        var map = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in raw)
        {
            if (IsUnsafe(r.Name)) continue; // never extracted, so not shown either
            var p = Normalize(r.Name);
            if (p.Length == 0 || p.Equals(ArchiveTags.ManifestName, Cmp)) continue;
            map[p] = new ArchiveEntry(p, NameOf(p), r.IsFolder, r.IsFolder ? -1 : r.Size, r.Modified);
            for (var parent = ParentOf(p); parent.Length > 0; parent = ParentOf(parent))
                map.TryAdd(parent, new ArchiveEntry(parent, NameOf(parent), true, -1, archiveTime));
        }
        var listing = new Listing(info.LastWriteTimeUtc, info.Length, raw, map.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToList());
        Cache[archive] = listing;
        return listing;
    }

    /// <summary>What's directly inside <paramref name="innerFolder"/> ("" for the root): an archive's folder, browsed like a folder.</summary>
    public static IReadOnlyList<ArchiveEntry> Children(IReadOnlyList<ArchiveEntry> all, string innerFolder)
    {
        var folder = Normalize(innerFolder);
        return all.Where(e => e.Parent.Equals(folder, Cmp)).ToList();
    }

    private static ZipArchive OpenZip(string archive)
    {
        try { return ZipFile.OpenRead(archive); }
        catch (InvalidDataException e) { throw new ArchiveException($"“{Path.GetFileName(archive)}” isn't a zip file, or it's damaged.", e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveException($"Couldn't open “{Path.GetFileName(archive)}”: {e.Message}", e);
        }
    }

    private static List<Raw> ListZip(string archive, CancellationToken ct)
    {
        using var zip = OpenZip(archive);
        var list = new List<Raw>();
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            list.Add(new Raw(e.FullName, e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'), e.Length, e.LastWriteTime.LocalDateTime));
        }
        return list;
    }

    // ---------- extracting ----------

    /// <summary>
    /// Extracts entries (folders with what's in them) into a fresh temp folder and returns it: each entry lands at its top,
    /// by its name. For opening a file or dragging it out of the archive. The copies get no values (they are throwaway, and
    /// shouldn't show up in tag views); the caller deletes the folder when done with it.
    /// </summary>
    public async Task<string> ExtractToTempAsync(string archive, IReadOnlyList<string> innerPaths, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Orbit", "Archives", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            await PlaceAsync(archive, innerPaths, dir, applyTags: false, ct).ConfigureAwait(false);
            return dir;
        }
        catch { TryDelete(dir); throw; }
    }

    /// <summary>
    /// Extracts entries into an existing folder, each by its name (" (2)" when the name is taken), with their values. For
    /// pasting or dragging items from an archive into a folder. Returns the created paths (delete them to undo).
    /// </summary>
    public async Task<IReadOnlyList<string>> ExtractIntoAsync(string archive, IReadOnlyList<string> innerPaths, string folder, CancellationToken ct) =>
        (await PlaceAsync(archive, innerPaths, folder, applyTags: true, ct).ConfigureAwait(false)).Select(p => p.Target).ToList();

    /// <summary>
    /// "Extract here": one item at the top of the archive goes straight into the archive's folder; several get their own
    /// folder named after the archive. " (2)" when the name is taken. Returns the new top-level path (delete it to undo).
    /// </summary>
    public async Task<string> ExtractHereAsync(string archive, CancellationToken ct)
    {
        archive = Path.GetFullPath(archive);
        var folder = Path.GetDirectoryName(archive)!;
        var top = Children(await ListAsync(archive, ct).ConfigureAwait(false), "");
        if (top.Count != 1) return await ExtractToFolderAsync(archive, folder, ct).ConfigureAwait(false);
        var placed = await PlaceAsync(archive, null, folder, applyTags: true, ct).ConfigureAwait(false);
        return placed.Count > 0 ? placed[0].Target : throw new ArchiveException($"Nothing could be extracted from “{Path.GetFileName(archive)}”.");
    }

    /// <summary>
    /// "Extract to "name\"": everything into a new folder in <paramref name="folder"/> named after the archive (" (2)" when
    /// taken). Returns that folder (delete it to undo).
    /// </summary>
    public async Task<string> ExtractToFolderAsync(string archive, string folder, CancellationToken ct)
    {
        var dest = UniqueName(folder, StemOf(archive), isFolder: true);
        Directory.CreateDirectory(dest);
        try
        {
            await PlaceAsync(archive, null, dest, applyTags: true, ct).ConfigureAwait(false);
            return dest;
        }
        catch { TryDelete(dest); throw; }
    }

    /// <summary>
    /// Extracts <paramref name="innerPaths"/> (null: everything) into <paramref name="dest"/>, each by its name. Works in a
    /// hidden staging folder inside the destination first, so a failed or cancelled extract leaves nothing behind, and moving
    /// out of it is a rename (same drive). Returns where each entry ended up.
    /// </summary>
    private async Task<List<(string Inner, string Target)>> PlaceAsync(string archive, IReadOnlyList<string>? innerPaths, string dest, bool applyTags, CancellationToken ct)
    {
        archive = Path.GetFullPath(archive);
        var listing = await ListingAsync(archive, ct).ConfigureAwait(false);
        var bad = listing.Raw.FirstOrDefault(r => IsUnsafe(r.Name));
        if (bad != null)
            throw new ArchiveException($"“{Path.GetFileName(archive)}” has an entry that would be written outside the folder it's extracted to (“{bad.Name}”). Orbit doesn't extract archives like that.");

        var tops = innerPaths?.Select(Normalize).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                   ?? Children(listing.Entries, "").Select(e => e.Path).ToList();
        var manifest = applyTags ? await ReadManifestAsync(archive, ct).ConfigureAwait(false) : null;

        Directory.CreateDirectory(dest);
        var staging = Directory.CreateDirectory(Path.Combine(dest, ".orbit-extracting-" + Guid.NewGuid().ToString("N")[..8]));
        if (OperatingSystem.IsWindows()) staging.Attributes |= FileAttributes.Hidden; // the dot hides it on macOS
        var placed = new List<(string Inner, string Target)>();
        try
        {
            if (IsZip(archive)) await ExtractZipAsync(archive, innerPaths == null ? null : tops, staging.FullName, ct).ConfigureAwait(false);
            else
            {
                List<string> args = ["-xf", archive, "-C", staging.FullName, "--exclude", ArchiveTags.ManifestName];
                if (innerPaths != null) args.AddRange(tops);
                await Tar.RunAsync(args, archive, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();

            // From here on files land in the destination: no more cancelling, so the caller always learns what was created.
            foreach (var inner in tops)
            {
                var from = Path.Combine(staging.FullName, inner.Replace('/', Path.DirectorySeparatorChar));
                var isFolder = Directory.Exists(from);
                if (!isFolder && !File.Exists(from)) continue; // e.g. a link tar refused to create
                var to = UniqueName(dest, NameOf(inner), isFolder);
                if (isFolder) Directory.Move(from, to);
                else File.Move(from, to);
                placed.Add((inner, to));
            }
        }
        finally { TryDelete(staging.FullName); }

        if (manifest != null && ArchiveTags.Apply(services.Store, manifest, placed) > 0) services.RaiseTagsChanged();
        return placed;
    }

    /// <summary>Extracts zip entries with their full inner paths into <paramref name="dir"/>, which is fresh and empty.</summary>
    private static Task ExtractZipAsync(string archive, IReadOnlyList<string>? selection, string dir, CancellationToken ct) => Task.Run(async () =>
    {
        using var zip = OpenZip(archive);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var p = Normalize(e.FullName);
            if (p.Length == 0 || p.Equals(ArchiveTags.ManifestName, Cmp)) continue;
            if (selection != null && !selection.Any(s => p.Equals(s, Cmp) || p.StartsWith(s + "/", Cmp))) continue;
            var target = Path.GetFullPath(Path.Combine(dir, p.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, Cmp)) // checked by name before; this catches whatever the system resolves differently
                throw new ArchiveException($"“{Path.GetFileName(archive)}” has an entry that would be written outside the folder it's extracted to (“{e.FullName}”).");
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            if (e.IsEncrypted) throw new ArchiveException($"“{Path.GetFileName(archive)}” is password-protected. Orbit can't open password-protected archives.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                await using (var src = e.Open())
                await using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                throw new ArchiveException($"“{Path.GetFileName(archive)}” is damaged, or uses a kind of compression Orbit can't read ({e.FullName}).", ex);
            }
            File.SetLastWriteTime(target, e.LastWriteTime.LocalDateTime);
        }
    }, ct);

    /// <summary>The value list Orbit stored in the archive: a zip's comment (or an entry, when too long for one), or a hidden entry. Null if none.</summary>
    private static async Task<string?> ReadManifestAsync(string archive, CancellationToken ct)
    {
        try
        {
            if (IsZip(archive))
            {
                using var zip = OpenZip(archive);
                if (zip.Comment.StartsWith(ArchiveTags.CommentPrefix, StringComparison.Ordinal)) return zip.Comment[ArchiveTags.CommentPrefix.Length..];
                if (zip.GetEntry(ArchiveTags.ManifestName) is not { } entry) return null;
                using var r = new StreamReader(entry.Open(), Encoding.UTF8);
                return await r.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            var listing = await ListingAsync(archive, ct).ConfigureAwait(false);
            if (!listing.Raw.Any(e => Normalize(e.Name).Equals(ArchiveTags.ManifestName, Cmp))) return null;
            var tmp = Path.Combine(Path.GetTempPath(), "Orbit", "tags-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                await Tar.RunAsync(["-xf", archive, "-C", tmp, ArchiveTags.ManifestName], archive, ct).ConfigureAwait(false);
                return await File.ReadAllTextAsync(Path.Combine(tmp, ArchiveTags.ManifestName), Encoding.UTF8, ct).ConfigureAwait(false);
            }
            finally { TryDelete(tmp); }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null; // no values is better than a failed extract
        }
    }

    // ---------- compressing ----------

    /// <summary>
    /// Creates a .zip or .7z next to the first item, named after it (after the folder for several items), " (2)" when the
    /// name is taken. The values of the items, and of tagged items inside folders, go into the archive. Returns the archive's
    /// path (delete it to undo).
    /// </summary>
    public async Task<string> CompressAsync(IReadOnlyList<string> paths, ArchiveFormat format, CancellationToken ct)
    {
        if (paths.Count == 0) throw new ArgumentException("Nothing to compress.", nameof(paths));
        var items = paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToList();
        var folder = Path.GetDirectoryName(items[0])!;
        var baseName = items.Count > 1 ? Path.GetFileName(folder)
            : Directory.Exists(items[0]) ? Path.GetFileName(items[0]) // "v1.2" is a folder's whole name
            : Path.GetFileNameWithoutExtension(items[0]);
        if (string.IsNullOrEmpty(baseName)) baseName = "Archive"; // the items are at the top of a drive
        var dest = UniqueName(folder, baseName + (format == ArchiveFormat.Zip ? ".zip" : ".7z"), isFolder: false);
        var manifest = ArchiveTags.Build(services.Store, items);

        if (format == ArchiveFormat.Zip) await CompressZipAsync(items, dest, manifest, ct).ConfigureAwait(false);
        else await Compress7zAsync(items, dest, manifest, ct).ConfigureAwait(false);
        return dest;
    }

    private static Task CompressZipAsync(IReadOnlyList<string> items, string dest, string? manifest, CancellationToken ct) => Task.Run(async () =>
    {
        // CreateNew: never overwrite a file that appeared since the name was picked.
        var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
        try
        {
            // UTF-8 names and comment, so names and values outside ASCII survive.
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Encoding.UTF8);
            await WriteZipAsync(zip, items, manifest, ct).ConfigureAwait(false);
        }
        catch
        {
            await fs.DisposeAsync().ConfigureAwait(false);
            TryDeleteFile(dest); // half an archive is worse than none
            throw;
        }
        await fs.DisposeAsync().ConfigureAwait(false);
    }, ct);

    private static async Task WriteZipAsync(ZipArchive zip, IReadOnlyList<string> items, string? manifest, CancellationToken ct)
    {
        if (manifest != null)
        {
            // In the zip's comment, invisible to other tools; a list too long for a comment (64 KB) becomes an entry.
            var comment = ArchiveTags.CommentPrefix + manifest;
            if (Encoding.UTF8.GetByteCount(comment) < 60_000) zip.Comment = comment;
            else
            {
                await using var w = new StreamWriter(zip.CreateEntry(ArchiveTags.ManifestName).Open(), new UTF8Encoding(false));
                await w.WriteAsync(manifest.AsMemory(), ct).ConfigureAwait(false);
            }
        }

        async Task AddFile(string file, string name)
        {
            ct.ThrowIfCancellationRequested();
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(file);
            await using var dst = entry.Open();
            await using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }

        foreach (var p in items)
        {
            var name = Path.GetFileName(p);
            if (File.Exists(p)) { await AddFile(p, name).ConfigureAwait(false); continue; }
            var any = false;
            foreach (var f in Directory.EnumerateFileSystemEntries(p, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
            {
                any = true;
                var rel = name + "/" + Path.GetRelativePath(p, f).Replace(Path.DirectorySeparatorChar, '/');
                if (!Directory.Exists(f)) await AddFile(f, rel).ConfigureAwait(false);
                else if (!Directory.EnumerateFileSystemEntries(f).Any()) zip.CreateEntry(rel + "/"); // empty folders need their own entry
            }
            if (!any) zip.CreateEntry(name + "/");
        }
    }

    private static async Task Compress7zAsync(IReadOnlyList<string> items, string dest, string? manifest, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows' tar.exe crashes on names outside the system's code page: say which one instead.
            var bad = await Task.Run(() => items.SelectMany(p => Directory.Exists(p)
                    ? Directory.EnumerateFileSystemEntries(p, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }).Prepend(p)
                    : [p])
                .FirstOrDefault(p => !Tar.CanPass(Path.GetFileName(p))), ct).ConfigureAwait(false);
            if (bad != null)
                throw new ArchiveException($"Windows' tar can't put “{Path.GetFileName(bad)}” in a 7z: the name has letters outside your system's language. Compress to ZIP instead.");
        }

        List<string> args = ["--format", "7zip", "-cf", dest];
        foreach (var p in items) args.AddRange(["-C", Path.GetDirectoryName(p)!, Path.GetFileName(p)]);
        string? tmp = null;
        try
        {
            if (manifest != null)
            {
                // 7z has no comment: store the list as a small entry, which Orbit hides when browsing the archive.
                tmp = Path.Combine(Path.GetTempPath(), "Orbit", "tags-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmp);
                await File.WriteAllTextAsync(Path.Combine(tmp, ArchiveTags.ManifestName), manifest, new UTF8Encoding(false), ct).ConfigureAwait(false);
                args.AddRange(["-C", tmp, ArchiveTags.ManifestName]);
            }
            await Tar.RunAsync(args, dest, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(dest); // half an archive is worse than none
            throw;
        }
        finally { if (tmp != null) TryDelete(tmp); }
    }

    // ---------- helpers ----------

    /// <summary>A free name in <paramref name="dir"/>: the name itself, else "name (2).ext", "name (3).ext"… (folders keep dots in their names).</summary>
    internal static string UniqueName(string dir, string name, bool isFolder)
    {
        var candidate = Path.Combine(dir, name);
        if (!Path.Exists(candidate)) return candidate;
        var ext = isFolder ? "" : Path.GetExtension(name);
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        for (var i = 2; ; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Path.Exists(candidate)) return candidate;
        }
    }

    private static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* left in temp or as a hidden folder; harmless */ }
    }
}
