using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Orbit.Services;

/// <summary>Windows' own "recent items" (the shortcuts in %APPDATA%\Microsoft\Windows\Recent), newest first.</summary>
public static class RecentFiles
{
    public sealed record Recent(string Path, DateTime When, bool IsDirectory);

    public static List<Recent> Get(int max, bool folders)
    {
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        var list = new List<Recent>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<FileInfo> links;
        try { links = new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(max * 4).ToList(); }
        catch { return list; }
        foreach (var lnk in links)
        {
            if (list.Count >= max) break;
            var target = Resolve(lnk.FullName);
            if (target == null || !seen.Add(target)) continue;
            var isDir = Directory.Exists(target);
            if (isDir != folders) continue;
            if (!isDir && !File.Exists(target)) continue;
            list.Add(new Recent(target, lnk.LastWriteTime, isDir));
        }
        return list;
    }

    /// <summary>Target path of a .lnk file, or null (shell links to non-file things, like Control Panel, have none).</summary>
    public static string? Resolve(string lnk)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!);
            ((IPersistFile)obj!).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)obj).GetPath(sb, sb.Capacity, IntPtr.Zero, 0x4 /* SLGP_RAWPATH */);
            var p = Environment.ExpandEnvironmentVariables(sb.ToString());
            return p.Length > 0 ? p : null;
        }
        catch { return null; }
        finally { if (obj != null) Marshal.ReleaseComObject(obj); }
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
    }
}
