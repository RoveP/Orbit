using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Hands files to the system: open in their app, Open with, show in Explorer or Finder, a terminal in a folder, and the
/// system's own properties (Explorer's Properties, Finder's Get Info). The commands are built by separate methods so tests
/// can check them without running anything. Paths always travel as separate arguments, never spliced into a command line.
/// </summary>
public static class SystemShell
{
    /// <summary>Opens a file in its default app (a folder in the system's file manager). False if that failed.</summary>
    public static bool Open(string path)
    {
        try
        {
            Process.Start(OpenCommand(path, OperatingSystem.IsMacOS()))?.Dispose();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return true; } // the user said no (e.g. to UAC)
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155 && OperatingSystem.IsWindows())
        {
            return OpenWith(path); // no app for this type: let the user pick one, as Explorer does
        }
        catch { return false; }
    }

    /// <summary>
    /// Windows' "Open with" dialog. macOS has no command-line way to show its app chooser, so this returns false there and
    /// the caller can offer <see cref="Reveal"/> instead.
    /// </summary>
    public static bool OpenWith(string path, TopLevel? owner = null)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var info = new OPENASINFO
        {
            pcszFile = path,
            oaifInFlags = OAIF_ALLOW_REGISTRATION | OAIF_REGISTER_EXT | OAIF_EXEC,
        };
        return SHOpenWithDialog(Handle(owner), ref info) == 0;
    }

    /// <summary>Shows the item selected in Windows Explorer or Finder.</summary>
    public static bool Reveal(string path) => TryStart(RevealCommand(path, OperatingSystem.IsMacOS()));

    /// <summary>Opens a terminal in a folder: Windows Terminal, else PowerShell, else cmd; Terminal on macOS.</summary>
    public static bool OpenTerminal(string folder)
    {
        foreach (var psi in TerminalCommands(folder, OperatingSystem.IsMacOS()))
            if (TryStart(psi)) return true;
        return false;
    }

    /// <summary>
    /// The system's own properties: Explorer's Properties sheet (one combined sheet for several items, even from different
    /// folders), or a Finder Get Info window per item.
    /// </summary>
    public static bool ShowSystemProperties(IReadOnlyList<string> paths, TopLevel? owner = null)
    {
        if (paths.Count == 0) return false;
        if (OperatingSystem.IsMacOS()) return TryStart(GetInfoCommand(paths));
        if (!OperatingSystem.IsWindows()) return false;
        return paths.Count == 1 ? WindowsProperties(paths[0], Handle(owner)) : WindowsMultiProperties(paths);
    }

    // ---------- the commands ----------

    /// <summary>The command that opens <paramref name="path"/> in its default app.</summary>
    public static ProcessStartInfo OpenCommand(string path, bool macOS)
    {
        if (macOS) return Command("open", path);
        // The shell finds the app; the folder is its working directory, as when double-clicking in Explorer.
        return new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" };
    }

    /// <summary>The command that shows <paramref name="path"/> selected in Explorer (<c>/select,</c>) or Finder (<c>open -R</c>).</summary>
    public static ProcessStartInfo RevealCommand(string path, bool macOS) =>
        macOS ? Command("open", "-R", path)
        // Explorer reads "/select,<path>" as one argument; quoted whole when the path has spaces, which it accepts.
        : Command(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select," + path);

    /// <summary>The terminals to try, in order, for a folder.</summary>
    public static IReadOnlyList<ProcessStartInfo> TerminalCommands(string folder, bool macOS)
    {
        if (macOS) return [Command("open", "-a", "Terminal", folder)];
        // Shell-executed so each gets its own window (Orbit has no console) and wt's app alias resolves.
        var wt = Command("wt.exe", "-d", folder);
        var ps = Command("powershell.exe", "-NoLogo");
        var cmd = Command("cmd.exe");
        foreach (var p in new[] { wt, ps, cmd }) { p.UseShellExecute = true; p.WorkingDirectory = folder; }
        return [wt, ps, cmd];
    }

    /// <summary>
    /// The command that opens Finder's Get Info for each path. The paths are the script's arguments (argv), so no path is
    /// ever read as AppleScript.
    /// </summary>
    public static ProcessStartInfo GetInfoCommand(IReadOnlyList<string> paths)
    {
        var psi = new ProcessStartInfo("osascript") { UseShellExecute = false };
        foreach (var line in GetInfoScript) { psi.ArgumentList.Add("-e"); psi.ArgumentList.Add(line); }
        foreach (var p in paths) psi.ArgumentList.Add(Path.GetFullPath(p));
        return psi;
    }

    // POSIX file is turned into an alias outside the Finder block: inside it, Finder reads "POSIX file" its own way.
    private static readonly string[] GetInfoScript =
    [
        "on run argv",
        "set targets to {}",
        "repeat with p in argv",
        "set end of targets to ((POSIX file (p as text)) as alias)",
        "end repeat",
        "tell application \"Finder\"",
        "activate",
        "repeat with i from 1 to count of targets",
        "open information window of (item i of targets)",
        "end repeat",
        "end tell",
        "end run",
    ];

    private static ProcessStartInfo Command(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static bool TryStart(ProcessStartInfo psi)
    {
        try
        {
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch { return false; }
    }

    private static nint Handle(TopLevel? owner) => owner?.TryGetPlatformHandle()?.Handle ?? 0;

    // ---------- Windows: Open with, Properties ----------

    private const int OAIF_ALLOW_REGISTRATION = 0x1, OAIF_REGISTER_EXT = 0x2, OAIF_EXEC = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENASINFO
    {
        public string pcszFile;
        public string? pcszClass;
        public int oaifInFlags;
    }

    [SupportedOSPlatform("windows")]
    private static bool WindowsProperties(string path, nint owner)
    {
        var sei = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST: the "properties" verb comes from the item's context menu
            hwnd = owner,
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
        };
        return ShellExecuteExW(ref sei);
    }

    /// <summary>Windows' combined Properties for several items: a shell item array, as a data object, to SHMultiFileProperties.</summary>
    [SupportedOSPlatform("windows")]
    private static bool WindowsMultiProperties(IReadOnlyList<string> paths)
    {
        var pidls = paths.Select(p => ILCreateFromPathW(p)).Where(p => p != 0).ToArray();
        try
        {
            if (pidls.Length == 0) return false;
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var array) != 0 || array == null) return false;
            try
            {
                var bhid = new Guid("B8C0BD9F-ED24-455c-83E6-D5390C4FE8C4"); // BHID_DataObject
                var iid = new Guid("0000010e-0000-0000-C000-000000000046");  // IID_IDataObject
                if (array.BindToHandler(0, ref bhid, ref iid, out var dataObject) != 0) return false;
                try { return SHMultiFileProperties(dataObject, 0) == 0; }
                finally { Marshal.Release(dataObject); }
            }
            finally { Marshal.ReleaseComObject(array); }
        }
        finally { foreach (var p in pidls) ILFree(p); }
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppvOut);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize; public uint fMask; public nint hwnd;
        public string? lpVerb; public string? lpFile; public string? lpParameters; public string? lpDirectory;
        public int nShow; public nint hInstApp; public nint lpIDList; public string? lpClass;
        public nint hkeyClass; public uint dwHotKey; public nint hIcon; public nint hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHOpenWithDialog(nint hwnd, ref OPENASINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint ILCreateFromPathW(string path);
    [DllImport("shell32.dll")] private static extern void ILFree(nint pidl);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint count, nint[] pidls, out IShellItemArray? array);
    [DllImport("shell32.dll")] private static extern int SHMultiFileProperties(nint dataObject, uint flags);
}
