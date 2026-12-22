using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// File identity on macOS: the device number and inode of a path, and the way back from them to the current path with
/// fsgetpath (what volfs, <c>/.vol/&lt;device&gt;/&lt;inode&gt;</c>, does), which APFS and HFS+ support.
/// The device number of the startup disk stays the same between restarts; an external drive can get a different one each
/// time it is mounted, so ids on it only find moved files while it stays mounted (tags still follow it by path).
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacFileIdentity
{
    private const int MAXPATHLEN = 1024;

    // struct stat (64-bit inode): st_dev is an int32 at offset 0, st_ino a uint64 at offset 8. The struct is 144 bytes.
    private const int StatSize = 144;
    private const int DevOffset = 0;
    private const int InoOffset = 8;

    public static FileKey GetKey(string path)
    {
        try
        {
            if (!Stat(path, out var dev, out var ino)) return default;
            return new FileKey(unchecked((uint)dev), unchecked((long)ino));
        }
        catch
        {
            return default; // e.g. libc not found when this runs somewhere it shouldn't
        }
    }

    public static unsafe string? ResolvePath(FileKey key)
    {
        if (!key.IsValid) return null;
        try
        {
            // fsgetpath only reads the volume id (val[0], the same number as st_dev) to find the mount.
            var fsid = stackalloc int[2] { unchecked((int)key.Volume), 0 };
            var buf = stackalloc byte[MAXPATHLEN];
            var len = fsgetpath(buf, MAXPATHLEN, fsid, unchecked((ulong)key.FileId));
            if (len <= 0) return null;
            var n = 0;
            while (n < len && buf[n] != 0) n++;
            return Encoding.UTF8.GetString(buf, n);
        }
        catch
        {
            return null;
        }
    }

    private static unsafe bool Stat(string path, out int dev, out ulong ino)
    {
        var buf = stackalloc byte[StatSize + 16]; // a little spare, in case a future SDK grows the struct
        var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? stat_x64(path, buf) : stat_arm64(path, buf);
        if (rc != 0)
        {
            dev = 0;
            ino = 0;
            return false;
        }
        dev = *(int*)(buf + DevOffset);
        ino = *(ulong*)(buf + InoOffset);
        return true;
    }

    // On Intel Macs the 64-bit-inode stat is exported as stat$INODE64; on Apple silicon there is only stat.
    [DllImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)]
    private static extern unsafe int stat_x64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern unsafe int stat_arm64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte* buf);

    // ssize_t fsgetpath(char *buf, size_t bufsize, fsid_t *fsid, uint64_t objid): macOS 10.13 and later.
    [DllImport("libc", SetLastError = true)]
    private static extern unsafe nint fsgetpath(byte* buf, nuint bufSize, int* fsid, ulong objId);
}
