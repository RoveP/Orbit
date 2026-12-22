using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Orbit.Desktop.Services;

/// <summary>What kind of file something is, in words: Windows' own names there ("File folder", "Markdown Source File").</summary>
public static partial class FileTypes
{
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    public static string NameOf(string path, string name, bool isDirectory)
    {
        if (isDirectory)
        {
            if (!OperatingSystem.IsWindows()) return "Folder";
            return Path.GetPathRoot(path) is { Length: > 0 } root && string.Equals(root, path, StringComparison.OrdinalIgnoreCase) ? "Drive" : "File folder";
        }
        var ext = Path.GetExtension(name);
        if (ext.Length <= 1) return "File";
        if (!OperatingSystem.IsWindows()) return ext[1..].ToUpperInvariant() + " file";
        return Names.GetOrAdd(ext, x =>
        {
            var info = new SHFILEINFO();
            const uint SHGFI_TYPENAME = 0x400, SHGFI_USEFILEATTRIBUTES = 0x10;
            try { SHGetFileInfoW("x" + x, 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES); }
            catch (Exception) { }
            return string.IsNullOrEmpty(info.szTypeName) ? x.TrimStart('.').ToUpperInvariant() + " File" : info.szTypeName;
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
}
