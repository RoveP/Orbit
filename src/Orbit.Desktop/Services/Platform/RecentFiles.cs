using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Recently opened files, newest first, for the Home page. Windows: Windows' own recent items (the shortcuts in the Recent
/// folder), so files opened in any app count. macOS: Orbit's own list (in its settings), of files opened from Orbit.
/// </summary>
public static class RecentFiles
{
    private const int Keep = 50;

    /// <summary>Up to <paramref name="max"/> files that still exist, newest first.</summary>
    public static IReadOnlyList<string> Get(int max)
    {
        if (max <= 0) return [];
        if (OperatingSystem.IsWindows()) return FromWindows(max);
        return (AppServices.Current?.Settings.RecentFiles ?? []).Where(File.Exists).Take(max).ToList();
    }

    /// <summary>Records a file opened from Orbit: in Orbit's list, and on Windows in Windows' recent items too, as Explorer does.</summary>
    public static void Add(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            try { SHAddToRecentDocs(SHARD_PATHW, full); } catch { /* best effort */ }
        }
        if (AppServices.Current?.Settings is { } settings) Remember(settings, full);
    }

    /// <summary>Puts a file first in Orbit's own list (the part of <see cref="Add"/> that leaves Windows alone).</summary>
    public static void Remember(AppSettings settings, string full)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        settings.RecentFiles.RemoveAll(p => string.Equals(p, full, comparison));
        settings.RecentFiles.Insert(0, full);
        if (settings.RecentFiles.Count > Keep) settings.RecentFiles.RemoveRange(Keep, settings.RecentFiles.Count - Keep);
        settings.Save();
    }

    [SupportedOSPlatform("windows")]
    private static List<string> FromWindows(int max)
    {
        var list = new List<string>();
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        List<FileInfo> links;
        try { links = new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(max * 4).ToList(); }
        catch { return list; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lnk in links)
        {
            if (list.Count >= max) break;
            // Folders have shortcuts here too; the list is of files.
            if (Resolve(lnk.FullName) is { } target && File.Exists(target) && seen.Add(target)) list.Add(target);
        }
        return list;
    }

    /// <summary>The target of a .lnk file, or null (shortcuts to things that aren't files, like Control Panel, have none).</summary>
    [SupportedOSPlatform("windows")]
    public static string? Resolve(string lnk)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!); // ShellLink
            ((IPersistFile)obj!).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)obj).GetPath(sb, sb.Capacity, 0, 0x4 /* SLGP_RAWPATH */);
            var p = Environment.ExpandEnvironmentVariables(sb.ToString());
            return p.Length > 0 ? p : null;
        }
        catch { return null; }
        finally { if (obj != null) Marshal.ReleaseComObject(obj); }
    }

    private const uint SHARD_PATHW = 3;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHAddToRecentDocs(uint flags, string path);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, nint pfd, int fFlags);
    }
}
