using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Core;

namespace Orbit.Services;

/// <summary>Windows shell helpers: icons, opening, clipboard, file operations with the native progress dialog.</summary>
public static class Shell
{
    // ---------- icons ----------

    private static readonly ConcurrentDictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PerFileIconExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".url", ".msc", ".cpl", ".appref-ms" };

    public static ImageSource? GetIcon(string path, bool isDirectory)
    {
        string key;
        var useAttributes = true;
        if (isDirectory)
        {
            var isRoot = Path.GetPathRoot(path)?.Equals(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) == true;
            if (isRoot) { key = path; useAttributes = false; }
            else key = "<dir>";
        }
        else
        {
            var ext = Path.GetExtension(path);
            if (PerFileIconExt.Contains(ext)) { key = path; useAttributes = false; }
            else key = ext.Length == 0 ? "<noext>" : ext;
        }
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        // Failures aren't cached: a failed lookup (e.g. on a thread without COM) must not leave every folder iconless.
        var icon = LoadIcon(path, isDirectory, useAttributes);
        if (icon != null) IconCache[key] = icon;
        return icon;
    }

    private static ImageSource? LoadIcon(string path, bool isDir, bool useAttributes)
    {
        var info = new SHFILEINFO();
        const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_USEFILEATTRIBUTES = 0x10;
        var flags = SHGFI_ICON | SHGFI_LARGEICON | (useAttributes ? SHGFI_USEFILEATTRIBUTES : 0);
        var attrs = isDir ? 0x10u : 0x80u;
        var target = useAttributes && isDir ? "folder" : path;
        if (SHGetFileInfoW(target, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags) == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally { DestroyIcon(info.hIcon); }
    }

    public static string GetTypeName(FileEntry e)
    {
        if (e.IsDirectory) return Path.GetPathRoot(e.FullPath) == e.FullPath ? "Drive" : "File folder";
        var ext = Path.GetExtension(e.Name);
        if (ext.Length == 0) return "File";
        return TypeNames.GetOrAdd(ext, x =>
        {
            var info = new SHFILEINFO();
            const uint SHGFI_TYPENAME = 0x400, SHGFI_USEFILEATTRIBUTES = 0x10;
            SHGetFileInfoW("x" + x, 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES);
            return string.IsNullOrEmpty(info.szTypeName) ? x.TrimStart('.').ToUpperInvariant() + " File" : info.szTypeName;
        });
    }

    private static readonly ConcurrentDictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);

    // ---------- open / properties ----------

    public static void Open(string path, string? verb = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb ?? "", WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* user cancelled (e.g. UAC) */ }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1155)
        {
            Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}"));
        }
    }

    public static void OpenWith(string path) => Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}"));

    public static void ShowProperties(string path)
    {
        var sei = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
        };
        ShellExecuteExW(ref sei);
    }

    /// <summary>One item: its Properties. Several (even from different folders): Windows' combined Properties dialog.</summary>
    public static void ShowProperties(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (paths.Count == 1) { ShowProperties(paths[0]); return; }
        var pidls = paths.Select(p => ILCreateFromPathW(p)).Where(p => p != IntPtr.Zero).ToArray();
        try
        {
            if (pidls.Length == 0) return;
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var array) != 0 || array == null) return;
            try
            {
                var bhid = new Guid("B8C0BD9F-ED24-455c-83E6-D5390C4FE8C4"); // BHID_DataObject
                var iid = new Guid("0000010e-0000-0000-C000-000000000046");  // IID_IDataObject
                if (array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var dataObject) != 0) return;
                try { SHMultiFileProperties(dataObject, 0); }
                finally { Marshal.Release(dataObject); }
            }
            finally { Marshal.ReleaseComObject(array); }
        }
        finally { foreach (var p in pidls) ILFree(p); }
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ILCreateFromPathW(string path);
    [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint count, IntPtr[] pidls, out IShellItemArray? array);
    [DllImport("shell32.dll")] private static extern int SHMultiFileProperties(IntPtr dataObject, uint flags);

    public static void OpenInWindowsExplorer(string path)
    {
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else Process.Start("explorer.exe", $"\"{path}\"");
    }

    public static void OpenTerminal(string folder)
    {
        try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{folder}\"") { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = folder, UseShellExecute = true }); }
    }

    // ---------- clipboard ----------

    public static void SetClipboardFiles(IEnumerable<string> paths, bool cut)
    {
        var list = new StringCollection();
        foreach (var p in paths) list.Add(p);
        if (list.Count == 0) return;
        var data = new DataObject();
        data.SetFileDropList(list);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        Clipboard.SetDataObject(data, true);
    }

    public static (List<string> Files, bool Cut)? GetClipboardFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return null;
            var files = Clipboard.GetFileDropList().Cast<string>().ToList();
            var cut = false;
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms)
            {
                var b = new byte[4];
                ms.ReadExactly(b, 0, 4);
                cut = (BitConverter.ToInt32(b, 0) & 2) != 0;
            }
            return (files, cut);
        }
        catch { return null; }
    }

    public static void CopyText(string text)
    {
        try { Clipboard.SetText(text); } catch { /* clipboard busy */ }
    }

    // ---------- file operations (native dialog, conflicts, progress, undo via Explorer) ----------

    private const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3;
    private const ushort FOF_RENAMEONCOLLISION = 0x8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40,
        FOF_NOCONFIRMMKDIR = 0x200, FOF_WANTNUKEWARNING = 0x4000;

    public static Task<bool> CopyAsync(IReadOnlyList<string> sources, string destDir, Window owner)
    {
        var sameFolder = sources.All(s => string.Equals(Path.GetDirectoryName(s.TrimEnd('\\')), destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        return RunFileOp(FO_COPY, sources, destDir, (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | (sameFolder ? FOF_RENAMEONCOLLISION : 0)), owner);
    }

    public static Task<bool> MoveAsync(IReadOnlyList<string> sources, string destDir, Window owner)
    {
        var moving = sources.Where(s => !string.Equals(Path.GetDirectoryName(s.TrimEnd('\\')), destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (moving.Count == 0) return Task.FromResult(false);
        return RunFileOp(FO_MOVE, moving, destDir, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR, owner);
    }

    /// <summary>Recycle by default; permanent delete asks for confirmation (Windows' own dialog).</summary>
    public static Task<bool> DeleteAsync(IReadOnlyList<string> paths, bool permanent, Window owner) =>
        RunFileOp(FO_DELETE, paths, null, permanent ? (ushort)0 : (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING), owner);

    private static Task<bool> RunFileOp(uint func, IReadOnlyList<string> sources, string? dest, ushort flags, Window owner)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var tcs = new TaskCompletionSource<bool>();
        var t = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = hwnd,
                    wFunc = func,
                    pFrom = string.Join("\0", sources) + "\0",
                    pTo = dest == null ? null : dest + "\0",
                    fFlags = flags,
                };
                var r = SHFileOperationW(ref op);
                tcs.SetResult(r == 0 && !op.fAnyOperationsAborted);
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return tcs.Task;
    }

    public static string UniqueName(string dir, string baseName)
    {
        var candidate = Path.Combine(dir, baseName);
        if (!Path.Exists(candidate)) return candidate;
        var ext = Path.GetExtension(baseName);
        var stem = Path.GetFileNameWithoutExtension(baseName);
        for (var i = 2; ; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Path.Exists(candidate)) return candidate;
        }
    }

    // ---------- interop ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize; public uint fMask; public IntPtr hwnd;
        public string? lpVerb; public string? lpFile; public string? lpParameters; public string? lpDirectory;
        public int nShow; public IntPtr hInstApp; public IntPtr lpIDList; public string? lpClass;
        public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon; public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}
