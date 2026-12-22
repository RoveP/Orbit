using System.Runtime.InteropServices;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// The few libc calls Orbit needs on macOS and Linux: the device and inode of a path (the Unix counterpart of
/// the NTFS volume serial and file id), and, on macOS, the current path of a file from its device and inode.
/// </summary>
internal static class NativeUnix
{
    // Large enough for struct stat on every platform we run on (macOS: 144 bytes, Linux x64/arm64: 144/128).
    private const int StatBufferSize = 256;

    /// <summary>Device and inode of a path, following symlinks. False if the path is missing or unreadable.</summary>
    public static unsafe bool TryStat(string path, out ulong device, out ulong inode)
    {
        device = 0; inode = 0;
        var buf = stackalloc byte[StatBufferSize];
        int rc;
        if (OperatingSystem.IsMacOS())
            rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? Mac.stat_x64(path, buf) : Mac.stat(path, buf);
        else if (OperatingSystem.IsLinux())
            rc = Linux.stat(path, buf);
        else
            return false;
        if (rc != 0) return false;

        // macOS (64-bit inode struct stat): int32 st_dev @0, uint64 st_ino @8.
        // Linux x64 and arm64:             uint64 st_dev @0, uint64 st_ino @8.
        device = OperatingSystem.IsMacOS() ? (uint)*(int*)buf : *(ulong*)buf;
        inode = *(ulong*)(buf + 8);
        return true;
    }

    /// <summary>macOS: a cloud file whose content isn't on this Mac (reading it would download it).</summary>
    public static unsafe bool IsDataless(string path)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        const int flagsOffset = 116; // st_flags, after st_blksize
        const uint SF_DATALESS = 0x40000000;
        var buf = stackalloc byte[StatBufferSize];
        var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? Mac.stat_x64(path, buf) : Mac.stat(path, buf);
        return rc == 0 && (*(uint*)(buf + flagsOffset) & SF_DATALESS) != 0;
    }

    /// <summary>
    /// macOS only: the current path of the file with this inode on the mounted volume with this device number,
    /// or null if the volume is not mounted or the file no longer exists.
    /// </summary>
    public static unsafe string? MacPathFromId(uint device, ulong inode)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        if (!TryGetFsid(device, out var fsid)) return null;
        var buf = stackalloc byte[4096];
        var len = Mac.fsgetpath(buf, 4096, &fsid, inode);
        if (len <= 0) return null;
        var n = (int)len;
        while (n > 0 && buf[n - 1] == 0) n--; // the returned length counts the trailing NUL
        return WithoutPrivatePrefix(Encoding.UTF8.GetString(buf, n));
    }

    /// <summary>
    /// macOS: /var, /tmp and /etc are links to /private/var, /private/tmp and /private/etc. fsgetpath returns the real
    /// /private/... form, while people type the short one. Orbit always stores and compares the short form, so both
    /// spellings name the same item. Used by <see cref="MacPathFromId"/> and by TagStore.Normalize.
    /// </summary>
    internal static string WithoutPrivatePrefix(string path)
    {
        foreach (var dir in new[] { "/var", "/tmp", "/etc" })
            if (path.StartsWith("/private" + dir + "/", StringComparison.Ordinal) || path == "/private" + dir)
                return path["/private".Length..];
        return path;
    }

    // fsgetpath wants the volume's full fsid. For local volumes its first half is the device number that stat
    // reports, so we find the mount with that device number by listing all mounts.
    private static readonly object FsidGate = new();
    private static Dictionary<uint, Mac.Fsid> _fsids = new();

    private static bool TryGetFsid(uint device, out Mac.Fsid fsid)
    {
        lock (FsidGate)
        {
            if (_fsids.TryGetValue(device, out fsid)) return true;
            _fsids = ListMountFsids();
            return _fsids.TryGetValue(device, out fsid);
        }
    }

    private static unsafe Dictionary<uint, Mac.Fsid> ListMountFsids()
    {
        var map = new Dictionary<uint, Mac.Fsid>();
        var x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        var count = x64 ? Mac.getfsstat_x64(null, 0, Mac.MNT_NOWAIT) : Mac.getfsstat(null, 0, Mac.MNT_NOWAIT);
        if (count <= 0) return map;
        count += 4; // a volume may mount between the two calls
        var size = count * Mac.StatfsSize;
        var buf = (byte*)NativeMemory.Alloc((nuint)size);
        try
        {
            var got = x64 ? Mac.getfsstat_x64(buf, size, Mac.MNT_NOWAIT) : Mac.getfsstat(buf, size, Mac.MNT_NOWAIT);
            for (var i = 0; i < got; i++)
            {
                var fsid = *(Mac.Fsid*)(buf + i * Mac.StatfsSize + Mac.StatfsFsidOffset);
                map[(uint)fsid.Val0] = fsid;
            }
        }
        finally
        {
            NativeMemory.Free(buf);
        }
        return map;
    }

    private static class Mac
    {
        private const string LibSystem = "/usr/lib/libSystem.dylib";
        public const int MNT_NOWAIT = 2;
        // struct statfs (64-bit inode variant): f_fsid sits after two 32-bit and five 64-bit fields.
        public const int StatfsFsidOffset = 48;
        public const int StatfsSize = 2168;

        [StructLayout(LayoutKind.Sequential)]
        public struct Fsid { public int Val0; public int Val1; }

        // On Apple silicon the plain names are the 64-bit inode versions; on Intel those carry a $INODE64 suffix.
        [DllImport(LibSystem, EntryPoint = "stat", SetLastError = true)]
        public static extern unsafe int stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);

        [DllImport(LibSystem, EntryPoint = "stat$INODE64", SetLastError = true)]
        public static extern unsafe int stat_x64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);

        [DllImport(LibSystem, EntryPoint = "getfsstat", SetLastError = true)]
        public static extern unsafe int getfsstat(byte* buf, int bufsize, int flags);

        [DllImport(LibSystem, EntryPoint = "getfsstat$INODE64", SetLastError = true)]
        public static extern unsafe int getfsstat_x64(byte* buf, int bufsize, int flags);

        [DllImport(LibSystem, SetLastError = true)]
        public static extern unsafe nint fsgetpath(byte* buf, nuint bufsize, Fsid* fsid, ulong objid);
    }

    private static class Linux
    {
        [DllImport("libc.so.6", EntryPoint = "stat", SetLastError = true)]
        public static extern unsafe int stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);
    }
}
