using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>Something in the Trash (Recycle Bin): the item itself, where it came from if known, and when it was deleted.</summary>
public sealed record TrashedItem(FileEntry Entry, string? OriginalPath, DateTime Deleted, string? InfoPath = null);

/// <summary>
/// The Trash, read straight from disk, as the WPF app's Recycle Bin view does.
/// macOS: ~/.Trash. Where an item came from is known when Orbit moved it there (Orbit remembers it) or when Finder did
/// (Finder's "Put Back" record in ~/.Trash/.DS_Store); items other apps trashed can't be put back. Reading ~/.Trash needs
/// Full Disk Access for Orbit (or the Terminal it was started from).
/// Windows: each drive's $Recycle.Bin\&lt;your SID&gt; ($R item + $I info file), as in the WPF app.
/// Linux: ~/.local/share/Trash (files/ + info/*.trashinfo).
/// Putting an item back moves it (same volume), so it keeps its file id and its values.
/// ORBIT_TRASH points the macOS and Linux views at another folder, for testing.
/// </summary>
public static class TrashItems
{
    private static string? Override => Environment.GetEnvironmentVariable("ORBIT_TRASH") is { Length: > 0 } p ? p : null;
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The folder listed on macOS and Linux (the "files" folder on Linux).</summary>
    public static string Folder => Override ?? (OperatingSystem.IsLinux() ? Path.Combine(Home, ".local/share/Trash/files") : Path.Combine(Home, ".Trash"));

    /// <summary>Everything in the Trash. Throws UnauthorizedAccessException when the system doesn't let Orbit read it.</summary>
    public static List<TrashedItem> List()
    {
        if (OperatingSystem.IsWindows() && Override == null) return ListRecycleBin();
        var folder = Folder;
        if (!Directory.Exists(folder)) return [];
        // ListDirectory skips what it can't read, so ask once directly: macOS refuses the Trash to apps without
        // Full Disk Access, and an empty list would look like an empty Trash.
        using (var probe = Directory.EnumerateFileSystemEntries(folder).GetEnumerator()) probe.MoveNext();
        var entries = FileIdentity.ListDirectory(folder);
        var known = Origins.Load();
        // Forget items that left the Trash some other way (emptied, put back by Finder). Only here, where the Trash could be read.
        var present = entries.Select(e => e.FullPath).ToHashSet(FileIdentity.PathComparer);
        if (known.Keys.Any(k => k.StartsWith(folder, FileIdentity.PathComparison) && !present.Contains(k)))
            Origins.Prune(folder, present);
        var finder = OperatingSystem.IsMacOS() ? DsStore.PutBackLocations(Path.Combine(folder, ".DS_Store")) : [];
        var list = new List<TrashedItem>();
        foreach (var e in entries)
        {
            if (e.Name.StartsWith('.')) continue; // .DS_Store, .localized
            string? original = known.GetValueOrDefault(e.FullPath) ?? finder.GetValueOrDefault(e.Name);
            var deleted = ChangeTime(e.FullPath) ?? e.Modified;
            string? info = null;
            if (OperatingSystem.IsLinux() && ReadTrashInfo(Path.Combine(Path.GetDirectoryName(folder)!, "info", e.Name + ".trashinfo")) is var (p, d, i))
            {
                original = p; deleted = d; info = i;
            }
            list.Add(new TrashedItem(e, original, deleted, info));
        }
        return list;
    }

    /// <summary>Notes where an item Orbit just moved to the Trash came from, so it can be put back.</summary>
    public static void Remember(string original, string trashedTo) => Origins.Add(trashedTo, original);

    /// <summary>Puts an item back where it came from (as "name 2" if something new is there now). Returns where it went.</summary>
    public static string Restore(TrashedItem item)
    {
        if (item.OriginalPath is not { } original) throw new InvalidOperationException($"Orbit doesn't know where \"{item.Entry.Name}\" came from.");
        var folder = Path.GetDirectoryName(original)!;
        Directory.CreateDirectory(folder);
        var dest = Path.Exists(original) ? UniqueName(folder, Path.GetFileName(original)) : original;
        if (item.Entry.IsDirectory) Directory.Move(item.Entry.FullPath, dest);
        else File.Move(item.Entry.FullPath, dest);
        Forget(item);
        return dest;
    }

    /// <summary>Deletes an item for good (no undo).</summary>
    public static void DeleteForever(TrashedItem item)
    {
        var path = item.Entry.FullPath;
        if (Directory.Exists(path) && !item.Entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var f in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
                try { if (OperatingSystem.IsWindows()) File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(path, recursive: true);
        }
        else
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        Forget(item);
    }

    private static void Forget(TrashedItem item)
    {
        Origins.Remove(item.Entry.FullPath);
        if (item.InfoPath != null) try { File.Delete(item.InfoPath); } catch { }
    }

    /// <summary>"name 2.ext", "name 3.ext", … : the first that doesn't exist in <paramref name="folder"/>.</summary>
    public static string UniqueName(string folder, string name)
    {
        var isDir = false;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        if (stem.Length == 0) { stem = name; ext = ""; isDir = true; }
        for (var i = 2; ; i++)
        {
            var p = Path.Combine(folder, isDir ? $"{stem} {i}" : $"{stem} {i}{ext}");
            if (!Path.Exists(p)) return p;
        }
    }

    // ---------- when it was deleted ----------

    /// <summary>
    /// The inode change time: on macOS and Linux it changes when an item is moved, so for something in the Trash it is
    /// when it was deleted (Finder's Trash has no other record of that). Null if unknown.
    /// </summary>
    private static unsafe DateTime? ChangeTime(string path)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var buf = stackalloc byte[256];
        var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? stat_x64(path, buf) : stat(path, buf);
        if (rc != 0) return null;
        // struct stat (64-bit inodes): dev(4) mode(2) nlink(2) ino(8) uid(4) gid(4) rdev(4) pad(4) atime(16) mtime(16) ctime(16)…
        var sec = *(long*)(buf + 64);
        return sec <= 0 ? null : DateTimeOffset.FromUnixTimeSeconds(sec).LocalDateTime;
    }

    [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "lstat")]
    private static extern unsafe int stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);
    [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "lstat$INODE64")]
    private static extern unsafe int stat_x64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);

    // ---------- Linux: freedesktop.org trash ----------

    private static (string Path, DateTime Deleted, string Info)? ReadTrashInfo(string info)
    {
        try
        {
            if (!File.Exists(info)) return null;
            string? path = null;
            var deleted = DateTime.MinValue;
            foreach (var line in File.ReadAllLines(info))
            {
                if (line.StartsWith("Path=")) path = Uri.UnescapeDataString(line[5..]);
                else if (line.StartsWith("DeletionDate=") && DateTime.TryParse(line[13..], out var d)) deleted = d;
            }
            return path == null ? null : (path, deleted, info);
        }
        catch { return null; }
    }

    // ---------- Windows: $Recycle.Bin ----------

    private static List<TrashedItem> ListRecycleBin()
    {
        var list = new List<TrashedItem>();
        if (!OperatingSystem.IsWindows()) return list;
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return list;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var dir = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (!Directory.Exists(dir)) continue;
                var entries = FileIdentity.ListDirectory(dir).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var info in Directory.EnumerateFiles(dir, "$I*"))
                {
                    var name = "$R" + Path.GetFileName(info)[2..];
                    if (!entries.TryGetValue(name, out var e) || ReadRecycleInfo(info) is not { } meta) continue;
                    // Show it under its original name, as Explorer does.
                    list.Add(new TrashedItem(e with { Name = Path.GetFileName(meta.Original) }, meta.Original, meta.Deleted, info));
                }
            }
            catch { /* a drive we can't read: skip it */ }
        }
        return list;
    }

    /// <summary>Reads a $I file: version 1 (Vista–8.1, fixed 260-character path) or 2 (Windows 10+, length-prefixed path).</summary>
    private static (string Original, DateTime Deleted)? ReadRecycleInfo(string infoPath)
    {
        try
        {
            var b = File.ReadAllBytes(infoPath);
            if (b.Length < 28) return null;
            var version = BitConverter.ToInt64(b, 0);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            var path = version == 1
                ? Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24))
                : Encoding.Unicode.GetString(b, 28, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28));
            var nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return path.Length == 0 ? null : (path, deleted);
        }
        catch { return null; }
    }

    /// <summary>Empties the Recycle Bin on every drive with Windows' own confirmation (Windows only). False if cancelled or failed.</summary>
    public static bool EmptyRecycleBin(nint owner) => OperatingSystem.IsWindows() && SHEmptyRecycleBinW(owner, null, 0) == 0;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(nint hwnd, string? root, uint flags);

    // ---------- where Orbit's own trashed items came from ----------

    /// <summary>trash-origins.json next to the desktop settings: trashed path → original path, for items Orbit moved to the Trash.</summary>
    private static class Origins
    {
        private static readonly object Gate = new();
        private static string FilePath => Path.Combine(Path.GetDirectoryName(DesktopSettings.FilePath)!, "trash-origins.json");

        public static Dictionary<string, string> Load()
        {
            lock (Gate)
            {
                try
                {
                    if (File.Exists(FilePath) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) is { } d)
                        return new Dictionary<string, string>(d, FileIdentity.PathComparer);
                }
                catch { }
                return new(FileIdentity.PathComparer);
            }
        }

        public static void Add(string trashed, string original) => Update(d => d[trashed] = original);
        public static void Remove(string trashed) => Update(d => d.Remove(trashed));
        public static void Prune(string folder, HashSet<string> present) =>
            Update(d => { foreach (var k in d.Keys.Where(k => k.StartsWith(folder, FileIdentity.PathComparison) && !present.Contains(k)).ToList()) d.Remove(k); });

        private static void Update(Action<Dictionary<string, string>> change)
        {
            lock (Gate)
            {
                var d = Load();
                change(d);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(d));
                }
                catch { /* best effort: only "put back" needs it */ }
            }
        }
    }
}
