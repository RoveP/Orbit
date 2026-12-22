using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Orbit.Core;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Services;

public sealed record ArchiveEntry(string Path, bool IsDirectory, long Size, DateTime Modified)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Parent => Archives.ParentOf(Path);

    /// <summary>As a list item: its path is the archive's path plus the path inside it.</summary>
    public FileEntry ToFileEntry(string archive) => new(System.IO.Path.Combine(archive, Path.Replace('/', System.IO.Path.DirectorySeparatorChar)), Name, IsDirectory,
        IsDirectory ? -1 : Size, Modified, Modified, IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, default);
}

/// <summary>
/// Archives as folders, extraction and compression, as in the WPF app. ZIP is handled in-process; 7z, RAR, tar(.gz/.xz/.bz2/.zst),
/// ISO and CAB go through the system's own tar, which is libarchive on both macOS (/usr/bin/tar) and Windows (tar.exe).
/// Paths inside an archive use '/' and no leading or trailing one; "" is the archive's root.
/// </summary>
public static partial class Archives
{
    private static readonly string[] Extensions =
        [".zip", ".7z", ".rar", ".tar", ".tgz", ".tbz2", ".txz", ".tzst", ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".iso", ".cab"];

    static Archives() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static bool IsArchive(string path) => HasArchiveName(path) && File.Exists(path);
    public static bool HasArchiveName(string path) => Extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    private static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    public static string ParentOf(string inner) => inner.LastIndexOf('/') is >= 0 and var i ? inner[..i] : "";

    /// <summary>"/x/a.zip" or "/x/a.zip/docs": that place inside the archive. Null when no archive is on the way.</summary>
    public static Location? LocationOf(string fullPath)
    {
        for (var p = fullPath; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if (IsArchive(p))
            {
                var inner = fullPath[p.Length..].Replace(Path.DirectorySeparatorChar, '/').Trim('/');
                return inner.Length == 0 || List(p).Any(e => e.IsDirectory && e.Path.Equals(inner, StringComparison.OrdinalIgnoreCase)) ? Location.ForArchive(TagStore.Normalize(p), inner) : null;
            }
        return null;
    }

    // ---------- listing ----------

    private sealed record Listing(DateTime Stamp, List<ArchiveEntry> Entries, bool HasManifest);
    private static readonly Dictionary<string, Listing> Cache = new(FileIdentity.PathComparer);

    /// <summary>Every entry, with folders that only exist implicitly (as part of a path) added.</summary>
    public static List<ArchiveEntry> List(string archive) => Read(archive).Entries;

    private static Listing Read(string archive)
    {
        var stamp = File.GetLastWriteTimeUtc(archive);
        lock (Cache)
            if (Cache.TryGetValue(archive, out var c) && c.Stamp == stamp) return c;

        var raw = IsZip(archive) ? ListZip(archive) : ListTar(archive);
        var map = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
        var archiveTime = File.GetLastWriteTime(archive);
        var manifest = false;
        foreach (var e in raw)
        {
            var p = Normalize(e.Path);
            if (p == TagCarry.ManifestName) { manifest = true; continue; } // Orbit's list of values
            if (IsHiddenEntry(p)) continue;
            map[p] = e with { Path = p };
            for (var parent = ParentOf(p); parent.Length > 0; parent = ParentOf(parent))
                map.TryAdd(parent, new ArchiveEntry(parent, true, -1, archiveTime));
        }
        var listing = new Listing(stamp, map.Values.ToList(), manifest);
        lock (Cache)
        {
            if (Cache.Count > 50) Cache.Clear();
            Cache[archive] = listing;
        }
        return listing;
    }

    /// <summary>Entries never shown or extracted: ones pointing outside the archive, and macOS' own side files (__MACOSX/._name).</summary>
    private static bool IsHiddenEntry(string p) =>
        p.Length == 0 || p.Split('/').Any(s => s is ".." or "") || p == "__MACOSX" || p.StartsWith("__MACOSX/", StringComparison.Ordinal);

    public static IEnumerable<ArchiveEntry> Children(string archive, string inner) => List(archive).Where(e => e.Parent == inner);

    /// <summary>"./docs/" → "docs". Zips made on Windows by old tools separate with '\'.</summary>
    public static string Normalize(string p)
    {
        if (OperatingSystem.IsWindows() || !p.Contains('/')) p = p.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        p = p.Trim('/');
        return p == "." ? "" : p;
    }

    private static List<ArchiveEntry> ListZip(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return zip.Entries.Select(e => new ArchiveEntry(e.FullName, IsFolder(e), e.Length, e.LastWriteTime.LocalDateTime)).ToList();
    }

    private static bool IsFolder(ZipArchiveEntry e) => e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');

    // "-rw-r--r--  0 501 20   1234 Dec 21 08:12 path/inside", or with the year instead of the time
    [GeneratedRegex(@"^(?<type>\S)\S*\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+(?<date>\S+\s+\S+\s+\S+)\s(?<name>.+)$")]
    private static partial Regex TarLine();

    private static List<ArchiveEntry> ListTar(string archive)
    {
        var output = RunTar(["--numeric-owner", "-tvf", archive]);
        var when = File.GetLastWriteTime(archive);
        var list = new List<ArchiveEntry>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = TarLine().Match(line.TrimEnd('\r'));
            if (!m.Success) continue;
            var type = m.Groups["type"].Value;
            var name = Unescape(m.Groups["name"].Value);
            if (type == "l" && name.IndexOf(" -> ", StringComparison.Ordinal) is > 0 and var arrow) name = name[..arrow];
            else if (type == "h" && name.IndexOf(" link to ", StringComparison.Ordinal) is > 0 and var link) name = name[..link];
            list.Add(new ArchiveEntry(name, type == "d", long.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture), TarDate(m.Groups["date"].Value) ?? when));
        }
        return list;
    }

    private static DateTime? TarDate(string s)
    {
        s = Regex.Replace(s, @"\s+", " ");
        if (DateTime.TryParseExact(s, "MMM d yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        if (!DateTime.TryParseExact($"{DateTime.Today.Year} {s}", "yyyy MMM d H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
        return d > DateTime.Now.AddDays(1) ? d.AddYears(-1) : d; // without a year it's from the last months
    }

    /// <summary>tar prints a backslash as \\ and characters it can't show as \n or \303.</summary>
    private static string Unescape(string s)
    {
        if (OperatingSystem.IsWindows() || !s.Contains('\\')) return s;
        var bytes = new List<byte>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { bytes.AddRange(Encoding.UTF8.GetBytes(s, i, char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1)); if (char.IsHighSurrogate(s[i])) i++; continue; }
            if (i + 3 < s.Length && s.AsSpan(i + 1, 3).IndexOfAnyExceptInRange('0', '7') < 0) { bytes.Add(Convert.ToByte(s.Substring(i + 1, 3), 8)); i += 3; continue; }
            i++;
            bytes.Add(s[i] switch { 'n' => (byte)'\n', 't' => (byte)'\t', 'r' => (byte)'\r', var c => (byte)c });
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    // ---------- extracting ----------

    /// <summary>
    /// Extracts <paramref name="entries"/> (all when null) into <paramref name="destDir"/>, relative to <paramref name="fromInner"/>:
    /// extracting "docs/a.txt" from inside "docs" gives destDir/a.txt. Nothing there is overwritten: a name that's taken gets a
    /// number. Values saved in the archive by Orbit are put back. Returns the top-level paths created.
    /// </summary>
    public static List<string> Extract(string archive, IReadOnlyCollection<string>? entries, string destDir, string fromInner = "")
    {
        // First next to where it goes, then moved into place: a failure halfway leaves nothing behind.
        var staging = Path.Combine(destDir, ".orbit-extract-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(staging);
        try
        {
            ExtractInto(archive, entries, staging, fromInner);
            var created = new List<string>();
            var renamed = new Dictionary<string, string>();
            foreach (var item in new DirectoryInfo(staging).EnumerateFileSystemInfos().ToList())
            {
                var target = UniquePath(destDir, item.Name, item is DirectoryInfo);
                if (item is DirectoryInfo && item.LinkTarget == null) Directory.Move(item.FullName, target);
                else File.Move(item.FullName, target);
                renamed[item.Name] = target;
                created.Add(target);
            }
            if (ReadTagManifest(archive) is { } manifest) TagCarry.ApplyManifest(manifest, renamed, fromInner, entries);
            return created;
        }
        finally { try { Directory.Delete(staging, true); } catch { } }
    }

    /// <summary>Extracts to an empty folder of our own, as is.</summary>
    private static void ExtractInto(string archive, IReadOnlyCollection<string>? entries, string dir, string fromInner)
    {
        if (IsZip(archive)) ExtractZip(archive, entries, dir, fromInner.Length == 0 ? "" : fromInner + "/");
        else
        {
            // Extracted with its full paths, then moved up: tar's --strip-components counts the "./" many tar files put in front.
            var raw = Path.Combine(dir, ".orbit-raw-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(raw);
            try
            {
                var args = new List<string> { "-xf", archive, "-C", raw, "--exclude", TagCarry.ManifestName };
                if (entries != null) { args.Add("--"); args.AddRange(entries.Select(EscapePattern)); }
                RunTar(args);
                foreach (var item in new DirectoryInfo(Path.Combine(raw, fromInner.Replace('/', Path.DirectorySeparatorChar))).EnumerateFileSystemInfos().ToList())
                {
                    var target = Path.Combine(dir, item.Name);
                    if (Path.Exists(target)) continue; // a temporary copy made earlier
                    if (item is DirectoryInfo && item.LinkTarget == null) Directory.Move(item.FullName, target);
                    else File.Move(item.FullName, target);
                }
            }
            finally { try { Directory.Delete(raw, true); } catch { } }
        }
        if (OperatingSystem.IsMacOS()) Quarantine.Carry(archive, dir);
    }

    /// <summary>tar reads names as patterns: "[1]" would mean "1".</summary>
    private static string EscapePattern(string name) => Regex.Replace(name, @"[\\\[\]*?]", @"\$0");

    private static void ExtractZip(string archive, IReadOnlyCollection<string>? entries, string destDir, string prefix)
    {
        using var zip = ZipFile.OpenRead(archive);
        var root = Path.GetFullPath(destDir) + Path.DirectorySeparatorChar;
        var links = new List<(string Path, string Target)>();
        foreach (var e in zip.Entries)
        {
            var p = Normalize(e.FullName);
            if (p == TagCarry.ManifestName || IsHiddenEntry(p)) continue;
            if (entries != null && !entries.Any(sel => p == sel || p.StartsWith(sel + "/", StringComparison.Ordinal))) continue;
            if (!p.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var target = Path.GetFullPath(Path.Combine(destDir, p[prefix.Length..]));
            if (!target.StartsWith(root, StringComparison.Ordinal)) continue; // "zip slip": never write outside the destination
            if (IsFolder(e)) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!OperatingSystem.IsWindows() && ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            {
                using var r = new StreamReader(e.Open(), Encoding.UTF8);
                links.Add((target, r.ReadToEnd()));
                continue;
            }
            if (e.IsEncrypted) throw new IOException($"\"{Path.GetFileName(archive)}\" is protected with a password, which Orbit can't open.");
            e.ExtractToFile(target, overwrite: false);
        }
        // Links last, so nothing is written through one, and only ones that stay inside (apps have them in their frameworks).
        foreach (var (path, to) in links)
            if (!Path.IsPathRooted(to) && Path.GetFullPath(to, Path.GetDirectoryName(path)!).StartsWith(root, StringComparison.Ordinal) && !Path.Exists(path))
                File.CreateSymbolicLink(path, to);
    }

    /// <summary>
    /// "Extract here", the smart way: one thing at the top of the archive goes straight into the archive's folder;
    /// several go into a new folder named after the archive. Returns what was created.
    /// </summary>
    public static List<string> ExtractSmart(string archive)
    {
        var folder = Path.GetDirectoryName(archive)!;
        var top = Children(archive, "").ToList();
        if (top.Count == 1 && !Path.Exists(Path.Combine(folder, top[0].Name))) return Extract(archive, null, folder);
        return ExtractToNewFolder(archive);
    }

    public static List<string> ExtractToNewFolder(string archive)
    {
        var dest = UniquePath(Path.GetDirectoryName(archive)!, StemOf(archive), isFolder: true);
        Directory.CreateDirectory(dest);
        try { Extract(archive, null, dest); }
        catch { try { Directory.Delete(dest); } catch { } throw; } // only if still empty
        return [dest];
    }

    /// <summary>Name without archive extensions: "photos.tar.gz" → "photos".</summary>
    public static string StemOf(string archive)
    {
        var name = Path.GetFileName(archive);
        foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && name.Length > ext.Length) return name[..^ext.Length];
        return Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stem ? stem : name;
    }

    /// <summary>"photo.jpg", or "photo 2.jpg", "photo 3.jpg", … when it's taken.</summary>
    private static string UniquePath(string folder, string name, bool isFolder)
    {
        var ext = isFolder ? "" : Path.GetExtension(name);
        var stem = name[..^ext.Length];
        if (stem.Length == 0) (stem, ext) = (name, "");
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(folder, i == 1 ? name : $"{stem} {i}{ext}");
            if (!Path.Exists(p)) return p;
        }
    }

    /// <summary>Extracts entries to a private temp folder (for opening, previewing or dragging out). Returns the extracted paths.</summary>
    /// <remarks>Throwaway copies: their values are left out, to keep them out of the tag database.</remarks>
    public static List<string> ExtractToTemp(string archive, IReadOnlyCollection<string> entries, string fromInner)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(archive + File.GetLastWriteTimeUtc(archive).Ticks)))[..12];
        var dest = Path.Combine(Path.GetTempPath(), "Orbit", "Archives", hash, fromInner.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dest);
        string Target(string entry) => Path.Combine(dest, entry[(entry.LastIndexOf('/') + 1)..]);
        var missing = entries.Where(e => !Path.Exists(Target(e))).ToList();
        if (missing.Count > 0) ExtractInto(archive, missing, dest, fromInner);
        return entries.Select(Target).Where(Path.Exists).ToList();
    }

    // ---------- compressing ----------

    /// <summary>Creates a .zip or .7z next to the first item (named after it, or after the folder for several). Returns the archive's path.</summary>
    public static string Compress(IReadOnlyList<string> paths, string format)
    {
        var first = paths[0];
        var folder = Path.GetDirectoryName(first)!;
        var baseName = paths.Count > 1 ? Path.GetFileName(folder) : Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        if (string.IsNullOrEmpty(baseName)) baseName = paths.Count == 1 ? Path.GetFileName(first) : "Archive";
        var dest = UniquePath(folder, baseName + "." + format, isFolder: false);
        // Written next to its final name and renamed when complete.
        var partial = Path.Combine(folder, ".orbit-" + Guid.NewGuid().ToString("N")[..8] + "." + format);
        var manifest = TagCarry.BuildManifest(paths); // values travel inside the archive, so extracting brings them back
        try
        {
            if (format == "zip") CompressZip(paths, partial, manifest);
            else Compress7z(paths, partial, manifest);
            File.Move(partial, dest);
        }
        finally { try { File.Delete(partial); } catch { } }
        return dest;
    }

    private static void Compress7z(IReadOnlyList<string> paths, string dest, string? manifest)
    {
        var args = new List<string> { "--format", "7zip", "-cf", dest };
        if (OperatingSystem.IsMacOS()) args.InsertRange(0, ["--no-mac-metadata", "--exclude", ".DS_Store"]);
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p);
            args.AddRange(["-C", Path.GetDirectoryName(p)!, name[0] is '-' or '@' ? "./" + name : name]); // not an option, not "@archive"
        }
        string? tmp = null;
        if (manifest != null)
        {
            // 7z has no comment: store the list as a small entry, which Orbit hides when browsing the archive.
            tmp = Directory.CreateTempSubdirectory("orbit-tags-").FullName;
            File.WriteAllText(Path.Combine(tmp, TagCarry.ManifestName), manifest, new UTF8Encoding(false));
            args.AddRange(["-C", tmp, TagCarry.ManifestName]);
        }
        try { RunTar(args); }
        finally { if (tmp != null) try { Directory.Delete(tmp, true); } catch { } }
    }

    private static void CompressZip(IReadOnlyList<string> paths, string dest, string? manifest)
    {
        using var fs = new FileStream(dest, FileMode.CreateNew);
        // UTF-8 names and comment, so names outside ASCII survive.
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8);
        if (manifest != null)
        {
            // In the zip's comment, invisible to other tools; a list too long for a comment (64 KB) becomes an entry.
            var comment = TagCarry.CommentPrefix + manifest;
            if (Encoding.UTF8.GetByteCount(comment) < 60_000) zip.Comment = comment;
            else
            {
                using var w = new StreamWriter(zip.CreateEntry(TagCarry.ManifestName).Open(), new UTF8Encoding(false));
                w.Write(manifest);
            }
        }
        void Add(FileSystemInfo item, string name)
        {
            if (item.LinkTarget is { } link)
            {
                if (OperatingSystem.IsWindows()) return;
                var e = zip.CreateEntry(name);
                e.ExternalAttributes = unchecked((int)0xA1ED0000); // a symbolic link: its content is where it points
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(link);
            }
            else if (item is DirectoryInfo dir)
            {
                var children = dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }).ToList();
                if (children.Count == 0) zip.CreateEntry(name + "/");
                foreach (var c in children) Add(c, name + "/" + c.Name);
            }
            else if (item.Name != ".DS_Store") zip.CreateEntryFromFile(item.FullName, name, CompressionLevel.Optimal);
        }
        foreach (var p in paths) Add(Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p), Path.GetFileName(p));
    }

    /// <summary>The list of values Orbit saved in the archive when it made it: a zip's comment, or a hidden entry in a 7z.</summary>
    private static string? ReadTagManifest(string archive)
    {
        try
        {
            if (IsZip(archive))
            {
                using var zip = ZipFile.OpenRead(archive);
                if (zip.Comment.StartsWith(TagCarry.CommentPrefix, StringComparison.Ordinal)) return zip.Comment[TagCarry.CommentPrefix.Length..];
                if (zip.GetEntry(TagCarry.ManifestName) is not { } entry) return null;
                using var r = new StreamReader(entry.Open(), Encoding.UTF8);
                return r.ReadToEnd();
            }
            return Read(archive).HasManifest ? RunTar(["-xOf", archive, TagCarry.ManifestName], Encoding.UTF8) : null;
        }
        catch { return null; } // no values is better than a failed extract
    }

    // ---------- tar ----------

    private static string RunTar(IEnumerable<string> args, Encoding? output = null)
    {
        // Windows' tar prints names in the ANSI code page; macOS' in the locale's, which an app started from the Finder has none of.
        var names = OperatingSystem.IsWindows() ? Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage) : Encoding.UTF8;
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "/usr/bin/tar")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = output ?? names, StandardErrorEncoding = names,
        };
        if (!OperatingSystem.IsWindows())
        {
            psi.Environment["LC_ALL"] = "en_US.UTF-8";
            // .zst needs the zstd tool on macOS, if Homebrew installed it.
            psi.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin:/opt/homebrew/bin:/usr/local/bin";
        }
        var list = args.ToList();
        // Without a password given, tar would ask for one in the terminal and wait.
        if (!list.Contains("-cf")) list.InsertRange(0, ["--passphrase", "-"]);
        foreach (var a in list) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start tar.");
        p.StandardInput.Close();
        var errTask = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        var err = errTask.Result.Trim();
        if (p.ExitCode != 0)
        {
            if (err.Contains("assphrase", StringComparison.Ordinal)) err = "This archive is protected with a password, which Orbit can't open.";
            else if (err.Contains("zstd", StringComparison.Ordinal)) err = "Opening .zst archives needs the zstd tool (brew install zstd).";
            throw new IOException(err.Length > 0 ? err.Replace("tar.exe: ", "").Replace("tar: ", "") : $"tar failed ({p.ExitCode}).");
        }
        return text;
    }

    /// <summary>
    /// macOS marks downloaded files, and checks marked apps before they first run. What comes out of a downloaded archive must
    /// carry the mark too, as with the Finder; tar and .NET don't pass it on.
    /// </summary>
    private static partial class Quarantine
    {
        private const string Name = "com.apple.quarantine", Lib = "/usr/lib/libSystem.dylib";
        private const int NoFollow = 1;

        public static void Carry(string archive, string dir)
        {
            var mark = new byte[1024];
            var n = getxattr(archive, Name, mark, mark.Length, 0, 0);
            if (n <= 0) return;
            foreach (var p in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                setxattr(p, Name, mark, n, 0, NoFollow);
        }

        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint getxattr(string path, string name, [Out] byte[] value, nint size, uint position, int options);
        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int setxattr(string path, string name, byte[] value, nint size, uint position, int options);
    }
}
