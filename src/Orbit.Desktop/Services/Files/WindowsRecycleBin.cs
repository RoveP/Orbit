using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Orbit.Core;

namespace Orbit.Desktop.Services.Files;

/// <summary>
/// The Windows Recycle Bin. Recycling goes through the shell (SHFileOperation with "allow undo"), so it's the same as
/// deleting in Explorer. Listing reads each drive's X:\$Recycle.Bin\&lt;your SID&gt; folder: every deleted item is a $R file
/// or folder plus a small $I file holding its original path, size and deletion time. Restoring moves the $R item back.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRecycleBin
{
    public static IReadOnlyList<TrashResult> MoveToTrash(IReadOnlyList<string> paths)
    {
        // The file id survives recycling, so it finds where each item went without searching the bin.
        var keys = paths.Select(FileIdentity.GetKey).ToList();
        var aborted = ShellDelete(paths);
        var results = new List<TrashResult>();
        for (var i = 0; i < paths.Count; i++)
        {
            var p = paths[i];
            if (Path.Exists(p))
            {
                results.Add(new TrashResult(p, false, null, aborted ? null : $"Couldn't move \"{Path.GetFileName(p)}\" to the Recycle Bin."));
                continue;
            }
            var where = FileIdentity.ResolvePath(keys[i]);
            if (where == null || !TagStore.IsInRecycleBin(where))
                where = List(Path.GetPathRoot(p)).Where(t => FileNames.Same(t.OriginalPath!, p)).MaxBy(t => t.Deleted)?.Path;
            results.Add(new TrashResult(p, true, where, null));
        }
        return results;
    }

    /// <summary>Items in the Recycle Bin of one drive (a root like "C:\"), or of every drive.</summary>
    public static List<TrashItem> List(string? onlyRoot)
    {
        var list = new List<TrashItem>();
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return list;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (onlyRoot != null && !FileNames.Same(d.RootDirectory.FullName, onlyRoot)) continue;
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var dir = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (!Directory.Exists(dir)) continue;
                foreach (var info in Directory.EnumerateFiles(dir, "$I*"))
                {
                    var r = Path.Combine(dir, "$R" + Path.GetFileName(info)[2..]);
                    if (!Path.Exists(r) || ReadInfo(info) is not { } meta) continue;
                    list.Add(new TrashItem(Path.GetFileName(meta.Original), r, meta.Original, meta.Deleted, meta.Size, Directory.Exists(r)) { InfoPath = info });
                }
            }
            catch { /* a drive we can't read: skip it */ }
        }
        return list;
    }

    /// <summary>Reads a $I file: version 1 (Vista–8.1, fixed 260-character path) or 2 (Windows 10+, length-prefixed path).</summary>
    internal static (string Original, DateTime Deleted, long Size)? ReadInfo(string infoPath)
    {
        try
        {
            var b = File.ReadAllBytes(infoPath);
            if (b.Length < 28) return null;
            var version = BitConverter.ToInt64(b, 0);
            var size = BitConverter.ToInt64(b, 8);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            string path;
            if (version == 1) path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            else
            {
                var chars = BitConverter.ToInt32(b, 24);
                path = Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28));
            }
            var nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return path.Length == 0 ? null : (path, deleted, size);
        }
        catch { return null; }
    }

    public static void Empty()
    {
        const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;
        var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        // E_UNEXPECTED is what it says when the bin is already empty.
        if (hr != 0 && hr != unchecked((int)0x8000FFFF))
            throw new FileOperationException("Couldn't empty the Recycle Bin.");
    }

    /// <summary>Recycles the items with the shell. Returns whether the user cancelled (a "delete for good?" question).</summary>
    private static bool ShellDelete(IReadOnlyList<string> paths)
    {
        const uint FO_DELETE = 3;
        // No progress or confirmation (Orbit shows its own), but keep the warning for items that can't be recycled:
        // without it the shell would delete those for good without a word.
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;
        var aborted = false;
        Exception? error = null;
        // The shell wants a single-threaded apartment.
        var t = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = string.Join("\0", paths) + "\0",
                    fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_WANTNUKEWARNING,
                };
                SHFileOperationW(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error != null) throw new FileOperationException("Couldn't move the items to the Recycle Bin: " + error.Message, error);
        return aborted;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? root, uint flags);
}
