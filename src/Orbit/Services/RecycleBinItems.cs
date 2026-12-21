using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Orbit.Services;

/// <summary>Something in the Recycle Bin: the file Windows keeps ($R…), where it came from, and when it was deleted.</summary>
public sealed record RecycledItem(string Path, string InfoPath, string OriginalPath, DateTime Deleted);

/// <summary>
/// The Recycle Bin, read straight from each drive's X:\$Recycle.Bin\&lt;your SID&gt; folder: every deleted item is a $R file
/// or folder plus a small $I file holding its original path and deletion time. Restoring moves the $R item back (same
/// drive, so it keeps its file id and its tags).
/// </summary>
public static class RecycleBinItems
{
    public static List<RecycledItem> List()
    {
        var list = new List<RecycledItem>();
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return list;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var dir = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (!Directory.Exists(dir)) continue;
                foreach (var info in Directory.EnumerateFiles(dir, "$I*"))
                {
                    var r = Path.Combine(dir, "$R" + Path.GetFileName(info)[2..]);
                    if (!Path.Exists(r) || ReadInfo(info) is not { } meta) continue;
                    list.Add(new RecycledItem(r, info, meta.Original, meta.Deleted));
                }
            }
            catch { /* a drive we can't read: skip it */ }
        }
        return list;
    }

    /// <summary>Reads a $I file: version 1 (Vista–8.1, fixed 260-character path) or 2 (Windows 10+, length-prefixed path).</summary>
    internal static (string Original, DateTime Deleted)? ReadInfo(string infoPath)
    {
        try
        {
            var b = File.ReadAllBytes(infoPath);
            if (b.Length < 28) return null;
            var version = BitConverter.ToInt64(b, 0);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            string path;
            if (version == 1) path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            else
            {
                var chars = BitConverter.ToInt32(b, 24);
                path = Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28));
            }
            path = path.TrimEnd('\0');
            var nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return path.Length == 0 ? null : (path, deleted);
        }
        catch { return null; }
    }

    /// <summary>Puts an item back where it was deleted from (as "name (2)" if something new is there now). Returns where it went.</summary>
    public static string Restore(RecycledItem item)
    {
        var folder = Path.GetDirectoryName(item.OriginalPath)!;
        Directory.CreateDirectory(folder);
        var dest = Path.Exists(item.OriginalPath) ? Shell.UniqueName(folder, Path.GetFileName(item.OriginalPath)) : item.OriginalPath;
        if (Directory.Exists(item.Path)) Directory.Move(item.Path, dest);
        else File.Move(item.Path, dest);
        TryDelete(item.InfoPath);
        return dest;
    }

    /// <summary>Deletes an item for good (no undo).</summary>
    public static void DeleteForever(RecycledItem item)
    {
        if (Directory.Exists(item.Path))
        {
            foreach (var f in Directory.EnumerateFileSystemEntries(item.Path, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(item.Path, recursive: true);
        }
        else
        {
            File.SetAttributes(item.Path, FileAttributes.Normal);
            File.Delete(item.Path);
        }
        TryDelete(item.InfoPath);
    }

    /// <summary>Empties the Recycle Bin on every drive, with Windows' own confirmation. False if cancelled or it failed.</summary>
    public static bool Empty(IntPtr owner) => SHEmptyRecycleBinW(owner, null, 0) == 0;

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? root, uint flags);
}
