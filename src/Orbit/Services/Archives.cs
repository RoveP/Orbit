using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Orbit.Services;

public sealed record ArchiveEntry(string Path, bool IsDirectory, long Size, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Parent => System.IO.Path.GetDirectoryName(Path)?.Replace('/', '\\') ?? "";
}

/// <summary>
/// Archives as folders, extraction and compression. ZIP is handled in-process; 7z, RAR, tar(.gz/.xz/.bz2/.zst), ISO and CAB
/// go through Windows' own tar.exe (libarchive), which ships with Windows 10 1803 and later.
/// Inner paths use '\' and no leading or trailing separator; "" is the archive's root.
/// </summary>
public static partial class Archives
{
    private static readonly string[] Extensions = [".zip", ".7z", ".rar", ".tar", ".tgz", ".tbz2", ".txz", ".gz", ".bz2", ".xz", ".zst", ".iso", ".cab"];

    static Archives() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static bool IsArchive(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && File.Exists(path);

    private static bool IsZip(string path) => System.IO.Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    // ---------- listing ----------

    private static readonly Dictionary<string, (DateTime Stamp, List<ArchiveEntry> Entries)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every entry, with folders that only exist implicitly (as part of a path) added.</summary>
    public static List<ArchiveEntry> List(string archive)
    {
        var stamp = File.GetLastWriteTimeUtc(archive);
        lock (Cache)
            if (Cache.TryGetValue(archive, out var c) && c.Stamp == stamp) return c.Entries;

        var raw = IsZip(archive) ? ListZip(archive) : ListTar(archive);
        var map = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var archiveTime = File.GetLastWriteTime(archive);
        foreach (var e in raw)
        {
            var p = Normalize(e.Path);
            if (p.Length == 0 || p.Equals(TagCarry.ManifestName, StringComparison.OrdinalIgnoreCase)) continue; // Orbit's tag list
            map[p] = e with { Path = p };
            for (var parent = System.IO.Path.GetDirectoryName(p); !string.IsNullOrEmpty(parent); parent = System.IO.Path.GetDirectoryName(parent))
                map.TryAdd(parent, new ArchiveEntry(parent, true, -1, archiveTime));
        }
        var list = map.Values.ToList();
        lock (Cache) Cache[archive] = (stamp, list);
        return list;
    }

    public static IEnumerable<ArchiveEntry> Children(string archive, string inner) =>
        List(archive).Where(e => string.Equals(e.Parent, inner, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string p) => p.Replace('/', '\\').Trim('\\');

    private static List<ArchiveEntry> ListZip(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return zip.Entries.Select(e => new ArchiveEntry(e.FullName, e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'), e.Length, e.LastWriteTime.LocalDateTime)).ToList();
    }

    // "-rw-r--r--  0 user group   1234 Dec 21 08:12 path/inside"
    [GeneratedRegex(@"^(?<type>\S)\S*\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+\S+\s+\S+\s+\S+\s(?<name>.+)$")]
    private static partial Regex TarLine();

    private static List<ArchiveEntry> ListTar(string archive)
    {
        var output = RunTar(["-tvf", archive]);
        var when = File.GetLastWriteTime(archive);
        var list = new List<ArchiveEntry>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = TarLine().Match(line.TrimEnd('\r'));
            if (!m.Success) continue;
            var name = m.Groups["name"].Value;
            var arrow = name.IndexOf(" -> ", StringComparison.Ordinal); // symlink
            if (arrow > 0) name = name[..arrow];
            list.Add(new ArchiveEntry(name, m.Groups["type"].Value == "d", long.Parse(m.Groups["size"].Value), when));
        }
        return list;
    }

    // ---------- extracting ----------

    /// <summary>
    /// Extracts <paramref name="entries"/> (all when null) into <paramref name="destDir"/>, relative to <paramref name="fromInner"/>:
    /// extracting "docs\a.txt" from inside "docs" gives destDir\a.txt. Returns the top-level paths created.
    /// </summary>
    /// <remarks>Tags saved in the archive by Orbit are put back on what's extracted, unless <paramref name="applyTags"/> is false
    /// (temporary copies for opening or previewing).</remarks>
    public static List<string> Extract(string archive, IReadOnlyCollection<string>? entries, string destDir, string fromInner = "", bool applyTags = true)
    {
        Directory.CreateDirectory(destDir);
        var before = new HashSet<string>(Directory.EnumerateFileSystemEntries(destDir), StringComparer.OrdinalIgnoreCase);
        var prefix = fromInner.Length == 0 ? "" : fromInner + "\\";
        if (IsZip(archive)) ExtractZip(archive, entries, destDir, prefix);
        else
        {
            var args = new List<string> { "-xf", archive, "-C", destDir, "--exclude", TagCarry.ManifestName };
            if (fromInner.Length > 0) args.Add("--strip-components=" + fromInner.Split('\\').Length);
            if (entries != null) args.AddRange(entries.Select(e => e.Replace('\\', '/')));
            RunTar(args);
        }
        if (applyTags && ReadTagManifest(archive) is { } manifest)
            TagCarry.ApplyManifest(manifest, destDir, fromInner, entries);
        return Directory.EnumerateFileSystemEntries(destDir).Where(p => !before.Contains(p)).ToList();
    }

    /// <summary>The tag list Orbit saved in the archive when it made it: a zip's comment, or a hidden entry in a 7z.</summary>
    public static string? ReadTagManifest(string archive)
    {
        try
        {
            if (IsZip(archive))
            {
                using var zip = ZipFile.OpenRead(archive);
                if (zip.Comment.StartsWith(TagCarry.CommentPrefix, StringComparison.Ordinal)) return zip.Comment[TagCarry.CommentPrefix.Length..];
                if (zip.GetEntry(TagCarry.ManifestName) is { } entry)
                {
                    using var r = new StreamReader(entry.Open(), Encoding.UTF8);
                    return r.ReadToEnd();
                }
                return null;
            }
            if (!ListTar(archive).Any(e => Normalize(e.Path).Equals(TagCarry.ManifestName, StringComparison.OrdinalIgnoreCase))) return null;
            var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Orbit", "tags-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                RunTar(["-xf", archive, "-C", tmp, TagCarry.ManifestName]);
                return File.ReadAllText(System.IO.Path.Combine(tmp, TagCarry.ManifestName), Encoding.UTF8);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }
        catch { return null; } // no tags is better than a failed extract
    }

    private static void ExtractZip(string archive, IReadOnlyCollection<string>? entries, string destDir, string prefix)
    {
        using var zip = ZipFile.OpenRead(archive);
        var root = System.IO.Path.GetFullPath(destDir.TrimEnd('\\') + "\\");
        foreach (var e in zip.Entries)
        {
            var p = Normalize(e.FullName);
            if (p.Equals(TagCarry.ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
            if (entries != null && !entries.Any(sel => p.Equals(sel, StringComparison.OrdinalIgnoreCase) || p.StartsWith(sel + "\\", StringComparison.OrdinalIgnoreCase))) continue;
            if (!p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(destDir, p[prefix.Length..]));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // "zip slip": never write outside the destination
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: false);
        }
    }

    /// <summary>
    /// "Extract here", the smart way: one thing at the top of the archive goes straight into the archive's folder;
    /// several go into a new folder named after the archive. Returns what was created.
    /// </summary>
    public static List<string> ExtractSmart(string archive)
    {
        var folder = System.IO.Path.GetDirectoryName(archive)!;
        var top = Children(archive, "").ToList();
        if (top.Count == 1 && !Path.Exists(System.IO.Path.Combine(folder, top[0].Name)))
            return Extract(archive, null, folder);
        return ExtractToNewFolder(archive);
    }

    public static List<string> ExtractToNewFolder(string archive)
    {
        var folder = System.IO.Path.GetDirectoryName(archive)!;
        var dest = Shell.UniqueName(folder, StemOf(archive));
        Extract(archive, null, dest);
        return [dest];
    }

    /// <summary>Name without archive extensions: "photos.tar.gz" → "photos".</summary>
    public static string StemOf(string archive)
    {
        var name = System.IO.Path.GetFileName(archive);
        foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return name[..^ext.Length];
        return System.IO.Path.GetFileNameWithoutExtension(name);
    }

    /// <summary>Extracts entries to a private temp folder (for opening, copying or dragging out). Returns the extracted paths.</summary>
    public static List<string> ExtractToTemp(string archive, IReadOnlyCollection<string> entries, string fromInner)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(archive.ToLowerInvariant() + File.GetLastWriteTimeUtc(archive).Ticks)))[..12];
        var dest = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Orbit", "Archives", hash, fromInner);
        Directory.CreateDirectory(dest);
        var missing = entries.Where(e => !Path.Exists(System.IO.Path.Combine(dest, System.IO.Path.GetFileName(e)))).ToList();
        if (missing.Count > 0) Extract(archive, missing, dest, fromInner, applyTags: false); // throwaway copies: keep them out of the tag database
        return entries.Select(e => System.IO.Path.Combine(dest, System.IO.Path.GetFileName(e))).Where(Path.Exists).ToList();
    }

    // ---------- compressing ----------

    /// <summary>Creates a .zip or .7z next to the first item (named after it, or after the folder for several). Returns the archive's path.</summary>
    public static string Compress(IReadOnlyList<string> paths, string format)
    {
        var first = paths[0].TrimEnd('\\');
        var folder = System.IO.Path.GetDirectoryName(first)!;
        var baseName = paths.Count == 1 ? System.IO.Path.GetFileNameWithoutExtension(first) : System.IO.Path.GetFileName(folder.TrimEnd('\\'));
        if (string.IsNullOrEmpty(baseName)) baseName = "Archive";
        var dest = Shell.UniqueName(folder, baseName + "." + format);
        var manifest = TagCarry.BuildManifest(paths); // tags travel inside the archive, so extracting brings them back
        if (format == "zip") CompressZip(paths, dest, manifest);
        else
        {
            var args = new List<string> { "--format", "7zip", "-cf", dest };
            foreach (var p in paths) { args.Add("-C"); args.Add(System.IO.Path.GetDirectoryName(p.TrimEnd('\\'))!); args.Add(System.IO.Path.GetFileName(p.TrimEnd('\\'))); }
            string? tmp = null;
            if (manifest != null)
            {
                // 7z has no comment: store the list as a small entry, which Orbit hides when browsing the archive.
                tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Orbit", "tags-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmp);
                File.WriteAllText(System.IO.Path.Combine(tmp, TagCarry.ManifestName), manifest, new UTF8Encoding(false));
                args.AddRange(["-C", tmp, TagCarry.ManifestName]);
            }
            try { RunTar(args); }
            finally { if (tmp != null) try { Directory.Delete(tmp, true); } catch { } }
        }
        return dest;
    }

    private static void CompressZip(IReadOnlyList<string> paths, string dest, string? manifest)
    {
        using var fs = new FileStream(dest, FileMode.CreateNew);
        // UTF-8 names and comment, so tag names outside ASCII survive.
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8);
        if (manifest != null)
        {
            // In the zip's comment, invisible to other tools; a tag list too long for a comment (64 KB) becomes an entry.
            var comment = TagCarry.CommentPrefix + manifest;
            if (Encoding.UTF8.GetByteCount(comment) < 60_000) zip.Comment = comment;
            else
            {
                using var w = new StreamWriter(zip.CreateEntry(TagCarry.ManifestName).Open(), new UTF8Encoding(false));
                w.Write(manifest);
            }
        }
        foreach (var p in paths.Select(x => x.TrimEnd('\\')))
        {
            var name = System.IO.Path.GetFileName(p);
            if (File.Exists(p)) { zip.CreateEntryFromFile(p, name, CompressionLevel.Optimal); continue; }
            var any = false;
            foreach (var f in Directory.EnumerateFileSystemEntries(p, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
            {
                any = true;
                var rel = (name + "/" + System.IO.Path.GetRelativePath(p, f)).Replace('\\', '/');
                if (Directory.Exists(f)) { if (!Directory.EnumerateFileSystemEntries(f).Any()) zip.CreateEntry(rel + "/"); }
                else zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
            }
            if (!any) zip.CreateEntry(name + "/");
        }
    }

    // ---------- tar.exe ----------

    private static string RunTar(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "tar.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // bsdtar prints names in the ANSI code page
            StandardOutputEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage),
            StandardErrorEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start tar.exe.");
        var errTask = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        var err = errTask.Result.Trim();
        if (p.ExitCode != 0) throw new IOException(err.Length > 0 ? err.Replace("tar.exe: ", "") : $"tar.exe failed ({p.ExitCode}).");
        return output;
    }
}
