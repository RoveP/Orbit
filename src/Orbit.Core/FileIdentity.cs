using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// Stable identity of a file or folder. Windows: NTFS volume serial + file id. macOS and Linux: device number + inode.
/// Survives rename and move within a volume.
/// </summary>
public readonly record struct FileKey(uint Volume, long FileId)
{
    public bool IsValid => FileId != 0;
}

/// <summary>One entry of a folder listing, search result or tag query.</summary>
public sealed record FileEntry(
    string FullPath,
    string Name,
    bool IsDirectory,
    long Size,
    DateTime Modified,
    DateTime Created,
    FileAttributes Attributes,
    FileKey Key);

public static class FileIdentity
{
    private static readonly ConcurrentDictionary<uint, string> VolumeRoots = new();

    /// <summary>How paths compare: case-insensitive on Windows and macOS (their default file systems), exact on Linux.</summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public static StringComparison PathComparison { get; } = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// The root of the drive or volume a path is on: "C:\" on Windows, "/Volumes/Name" for external volumes on macOS, "/" otherwise.
    /// Used to tell "file deleted" from "drive not connected".
    /// </summary>
    public static string? VolumeRootOf(string path)
    {
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(path);
        if (OperatingSystem.IsMacOS() && path.StartsWith("/Volumes/", StringComparison.Ordinal))
        {
            var end = path.IndexOf('/', "/Volumes/".Length);
            return end < 0 ? path : path[..end];
        }
        return "/";
    }

    /// <summary>Reads the volume serial and file id of a path. Returns default when it cannot (missing, network drive without ids, no access).</summary>
    public static FileKey GetKey(string path)
    {
        if (!OperatingSystem.IsWindows())
            return NativeUnix.TryStat(path, out var dev, out var ino) ? new FileKey((uint)dev, (long)ino) : default;
        using var h = Native.CreateFileW(LongPath(path), Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
            Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return default;
        if (!Native.GetFileInformationByHandle(h, out var info)) return default;
        var id = ((long)info.FileIndexHigh << 32) | info.FileIndexLow;
        return new FileKey(info.VolumeSerialNumber, id);
    }

    /// <summary>Finds the current path of a file from its id, wherever it has moved to on its volume. Null if it no longer exists or the volume is not mounted.</summary>
    public static string? ResolvePath(FileKey key)
    {
        if (!key.IsValid) return null;
        // Linux has no lookup by inode: moved files are found again by path only.
        if (!OperatingSystem.IsWindows()) return NativeUnix.MacPathFromId(key.Volume, (ulong)key.FileId);
        var root = GetVolumeRoot(key.Volume);
        if (root == null) return null;
        using var volHandle = Native.CreateFileW(root, Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
            Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (volHandle.IsInvalid) return null;
        var desc = new Native.FILE_ID_DESCRIPTOR { dwSize = 24, Type = 0, FileId = key.FileId };
        using var h = Native.OpenFileById(volHandle, ref desc, Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
            Native.FILE_FLAG_BACKUP_SEMANTICS);
        if (h.IsInvalid) return null;
        var sb = new StringBuilder(1024);
        var len = Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (len == 0) return null;
        if (len > sb.Capacity)
        {
            sb = new StringBuilder((int)len + 1);
            len = Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (len == 0) return null;
        }
        return StripPrefix(sb.ToString());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string? GetVolumeRoot(uint serial)
    {
        if (VolumeRoots.TryGetValue(serial, out var r) && Directory.Exists(r)) return r;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                if (Native.GetVolumeInformationW(d.RootDirectory.FullName, null, 0, out var s, out _, out _, null, 0))
                {
                    VolumeRoots[s] = d.RootDirectory.FullName;
                    if (s == serial) return d.RootDirectory.FullName;
                }
            }
            catch { /* drive not ready */ }
        }
        return null;
    }

    public static string StripPrefix(string p)
    {
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + p[8..];
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p[4..];
        return p;
    }

    private static string LongPath(string p) =>
        p.Length < 240 || p.StartsWith(@"\\?\") ? p :
        p.StartsWith(@"\\") ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;

    /// <summary>
    /// Lists a folder together with the file id of every entry, in a few system calls.
    /// Falls back to a normal listing (no ids) on file systems that do not support it.
    /// </summary>
    public static List<FileEntry> ListDirectory(string dir)
    {
        var list = new List<FileEntry>();
        if (OperatingSystem.IsWindows() && TryListWithIds(dir, list)) return list;
        list.Clear();
        var di = new DirectoryInfo(dir);
        foreach (var fsi in di.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            var isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
            // On macOS and Linux one stat per entry gets the inode. On Windows this is the no-ids fallback.
            var key = OperatingSystem.IsWindows() ? default : GetKey(fsi.FullName);
            list.Add(new FileEntry(fsi.FullName, fsi.Name, isDir, isDir ? -1 : ((FileInfo)fsi).Length,
                fsi.LastWriteTime, fsi.CreationTime, fsi.Attributes, key));
        }
        return list;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static unsafe bool TryListWithIds(string dir, List<FileEntry> list)
    {
        using var h = Native.CreateFileW(LongPath(dir), Native.FILE_LIST_DIRECTORY, Native.FILE_SHARE_ALL, IntPtr.Zero,
            Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == 5) throw new UnauthorizedAccessException($"Access denied: {dir}");
            if (err is 2 or 3) throw new DirectoryNotFoundException(dir);
            return false;
        }
        if (!Native.GetFileInformationByHandle(h, out var dirInfo)) return false;
        var volume = dirInfo.VolumeSerialNumber;

        const int bufSize = 64 * 1024;
        var buf = Marshal.AllocHGlobal(bufSize);
        try
        {
            var infoClass = 11; // FileIdBothDirectoryRestartInfo
            while (true)
            {
                if (!Native.GetFileInformationByHandleEx(h, infoClass, buf, bufSize))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == Native.ERROR_NO_MORE_FILES) return true;
                    return false;
                }
                infoClass = 10; // FileIdBothDirectoryInfo
                var p = (byte*)buf;
                while (true)
                {
                    var next = *(uint*)p;
                    var creation = *(long*)(p + 8);
                    var lastWrite = *(long*)(p + 24);
                    var endOfFile = *(long*)(p + 40);
                    var attrs = (FileAttributes)(*(uint*)(p + 56));
                    var nameLen = *(uint*)(p + 60);
                    var fileId = *(long*)(p + 96);
                    var name = new string((char*)(p + 104), 0, (int)nameLen / 2);
                    if (name != "." && name != "..")
                    {
                        var isDir = (attrs & FileAttributes.Directory) != 0;
                        list.Add(new FileEntry(Path.Combine(dir, name), name, isDir, isDir ? -1 : endOfFile,
                            DateTime.FromFileTime(lastWrite), DateTime.FromFileTime(creation), attrs,
                            new FileKey(volume, fileId)));
                    }
                    if (next == 0) break;
                    p += next;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public static FileEntry? GetEntry(string path, FileKey? knownKey = null)
    {
        try
        {
            FileSystemInfo fsi = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!fsi.Exists) return null;
            var isDir = fsi is DirectoryInfo;
            var name = fsi.Name.Length == 0 ? path : fsi.Name;
            if (isDir && Path.GetPathRoot(path) == path) name = path;
            return new FileEntry(fsi.FullName, name, isDir, isDir ? -1 : ((FileInfo)fsi).Length,
                fsi.LastWriteTime, fsi.CreationTime, fsi.Attributes, knownKey ?? GetKey(path));
        }
        catch
        {
            return null;
        }
    }
}
