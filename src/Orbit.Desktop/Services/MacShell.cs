using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Orbit.Desktop.Services;

/// <summary>macOS versions of the shell actions: Launch Services for Open With, NSFileManager for the trash, `open` for the rest.</summary>
[SupportedOSPlatform("macos")]
public sealed partial class MacShell : IPlatformShell
{
    public string FileManagerName => "Finder";
    public string TrashName => "Trash";
    public bool SupportsQuickLook => true;

    public void Open(string path) => Proc.Start("/usr/bin/open", path);
    public void OpenWith(string path, AppChoice app) => Proc.Start("/usr/bin/open", "-a", app.Path, path);
    public void Reveal(string path) => Proc.Start("/usr/bin/open", "-R", path);
    public void QuickLook(IReadOnlyList<string> paths, bool toggle)
    {
        if (!MacQuickLook.Show(paths, toggle) && paths.Count > 0) Open(paths[0]);
    }
    public void OpenTerminal(string folder) => Proc.Start("/usr/bin/open", "-a", "Terminal", folder);

    public IReadOnlyList<AppChoice> GetOpenWithApps(string path)
    {
        var url = CreateUrl(path);
        if (url == 0) return [];
        try
        {
            var def = Native.LSCopyDefaultApplicationURLForURL(url, Native.kLSRolesAll, 0);
            var defPath = def != 0 ? UrlToPath(def) : null;
            if (def != 0) Native.CFRelease(def);

            var apps = new List<AppChoice>();
            var arr = Native.LSCopyApplicationURLsForURL(url, Native.kLSRolesAll);
            if (arr != 0)
            {
                for (nint i = 0, n = Native.CFArrayGetCount(arr); i < n; i++)
                    if (UrlToPath(Native.CFArrayGetValueAtIndex(arr, i)) is { } p)
                    {
                        p = p.TrimEnd('/');
                        apps.Add(new AppChoice(Path.GetFileNameWithoutExtension(p), p, p == defPath?.TrimEnd('/')));
                    }
                Native.CFRelease(arr);
            }
            // The same app can be installed twice (e.g. /Applications and ~/Applications): list it once, the default copy if any.
            apps = apps.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.FirstOrDefault(a => a.IsDefault) ?? g.First()).ToList();
            return apps.OrderByDescending(a => a.IsDefault).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        finally { Native.CFRelease(url); }
    }

    public string? MoveToTrash(string path, out string? trashedTo)
    {
        trashedTo = null;
        var url = CreateUrl(path);
        if (url == 0) return "Could not read the path.";
        try
        {
            Native.EnsureFoundation();
            var fm = Native.objc_msgSend(Native.objc_getClass("NSFileManager"), Native.sel_registerName("defaultManager"));
            nint error = 0, result = 0;
            // CFURLRef and NSURL are the same object ("toll-free bridged").
            var ok = Native.objc_msgSend_bool(fm, Native.sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, ref result, ref error);
            if (ok)
            {
                // Where it went (~/.Trash/name, renamed on a clash), so Orbit can put it back: this API leaves no Put Back record for Finder.
                if (result != 0) trashedTo = UrlToPath(result)?.TrimEnd('/');
                return null;
            }
            if (error == 0) return "The item could not be moved to the Trash.";
            var desc = Native.objc_msgSend(error, Native.sel_registerName("localizedDescription"));
            var utf8 = desc == 0 ? 0 : Native.objc_msgSend(desc, Native.sel_registerName("UTF8String"));
            return utf8 == 0 ? "The item could not be moved to the Trash." : Marshal.PtrToStringUTF8(utf8);
        }
        catch (Exception ex) { return ex.Message; }
        finally { Native.CFRelease(url); }
    }

    public IReadOnlyList<Place> GetVolumes()
    {
        var list = new List<Place>();
        try
        {
            foreach (var dir in new DirectoryInfo("/Volumes").EnumerateDirectories())
            {
                if (dir.Name.StartsWith('.') || !Browsable(dir.FullName)) continue;
                // The startup disk shows up in /Volumes as a link to "/".
                var target = dir.LinkTarget;
                var path = target == "/" ? "/" : dir.FullName;
                list.Add(new Place(dir.Name, path, path == "/" ? "disk" : "drive"));
            }
        }
        catch { }
        if (!list.Any(p => p.Path == "/")) list.Insert(0, new Place("Macintosh HD", "/", "disk"));
        return list.OrderBy(p => p.Path == "/" ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>False for system volumes Finder hides (Recovery, Preboot, VM …): they carry MNT_DONTBROWSE.</summary>
    private static unsafe bool Browsable(string path)
    {
        const int flagsOffset = 64;          // struct statfs (64-bit inode): f_flags after f_fsid (48), f_owner, f_type
        const uint MNT_DONTBROWSE = 0x00100000;
        var buf = stackalloc byte[2168];
        var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? Native.statfs_x64(path, buf) : Native.statfs(path, buf);
        return rc != 0 || (*(uint*)(buf + flagsOffset) & MNT_DONTBROWSE) == 0;
    }

    private static nint CreateUrl(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        return Native.CFURLCreateFromFileSystemRepresentation(0, bytes, bytes.Length, Directory.Exists(path));
    }

    private static string? UrlToPath(nint url)
    {
        var buf = new byte[4096];
        if (!Native.CFURLGetFileSystemRepresentation(url, true, buf, buf.Length)) return null;
        var len = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
    }

    private static partial class Native
    {
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string CS = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
        private const string ObjC = "/usr/lib/libobjc.dylib";
        public const uint kLSRolesAll = 0xFFFFFFFF;

        private static bool _foundation;
        public static void EnsureFoundation()
        {
            if (_foundation) return;
            NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
            _foundation = true;
        }

        [LibraryImport(CF)]
        public static partial nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte[] buffer, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);

        [LibraryImport(CF)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool CFURLGetFileSystemRepresentation(nint url, [MarshalAs(UnmanagedType.U1)] bool resolveAgainstBase, [Out] byte[] buffer, nint maxLength);

        [LibraryImport(CF)] public static partial nint CFArrayGetCount(nint array);
        [LibraryImport(CF)] public static partial nint CFArrayGetValueAtIndex(nint array, nint index);
        [LibraryImport(CF)] public static partial void CFRelease(nint cf);

        [LibraryImport(CS)] public static partial nint LSCopyApplicationURLsForURL(nint url, uint roles);
        [LibraryImport(CS)] public static partial nint LSCopyDefaultApplicationURLForURL(nint url, uint roles, nint outError);

        // On Apple silicon the plain name is the 64-bit inode version; on Intel that one carries a $INODE64 suffix.
        [LibraryImport("/usr/lib/libSystem.dylib", EntryPoint = "statfs", StringMarshalling = StringMarshalling.Utf8)]
        public static unsafe partial int statfs(string path, byte* buf);
        [LibraryImport("/usr/lib/libSystem.dylib", EntryPoint = "statfs$INODE64", StringMarshalling = StringMarshalling.Utf8)]
        public static unsafe partial int statfs_x64(string path, byte* buf);

        [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] public static partial nint objc_getClass(string name);
        [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] public static partial nint sel_registerName(string name);
        [LibraryImport(ObjC)] public static partial nint objc_msgSend(nint receiver, nint selector);

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool objc_msgSend_bool(nint receiver, nint selector, nint a, ref nint b, ref nint error);
    }
}
