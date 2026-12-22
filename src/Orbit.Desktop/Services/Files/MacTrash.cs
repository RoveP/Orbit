using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Orbit.Core;

namespace Orbit.Desktop.Services.Files;

/// <summary>
/// The macOS Trash. Trashing uses NSFileManager (what Finder uses: it picks the right Trash for the volume and names
/// clashes), called through the Objective-C runtime. Finder keeps no original location for what it trashes, so Orbit
/// logs the items it trashed itself (trash path → original path) and can only put those back.
/// </summary>
/// <remarks>
/// Each objc_msgSend signature gets its own typed declaration: objc_msgSend must be called with the exact argument and
/// return types of the method, and none of these are variadic.
/// </remarks>
[SupportedOSPlatform("macos")]
internal static class MacTrash
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly object Gate = new();

    // ---------- trashing ----------

    public static IReadOnlyList<TrashResult> MoveToTrash(IReadOnlyList<string> paths)
    {
        EnsureFoundation();
        var results = new List<TrashResult>();
        var pool = objc_autoreleasePoolPush();
        try
        {
            var manager = Send(objc_getClass("NSFileManager"), Sel("defaultManager"));
            foreach (var p in paths)
            {
                var url = FileUrl(p);
                var ok = SendTrash(manager, Sel("trashItemAtURL:resultingItemURL:error:"), url, out var resulting, out var error) != 0;
                if (!ok)
                {
                    var why = error != IntPtr.Zero ? ToString(Send(error, Sel("localizedDescription"))) : null;
                    results.Add(new TrashResult(p, false, null, why ?? $"Couldn't move \"{Path.GetFileName(p)}\" to the Trash."));
                    continue;
                }
                var where = resulting != IntPtr.Zero ? ToString(Send(resulting, Sel("path"))) : null;
                if (where != null) Log(where, p);
                results.Add(new TrashResult(p, true, where, null));
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
        return results;
    }

    // ---------- listing ----------

    public static List<TrashItem> List()
    {
        var log = ReadLog();
        var list = new List<TrashItem>();
        EnsureFoundation();
        var pool = objc_autoreleasePoolPush();
        try
        {
            foreach (var folder in TrashFolders())
            {
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(folder).ToList(); }
                catch { continue; } // no access (the Trash needs Full Disk Access to be read) or the volume went away
                foreach (var path in entries)
                {
                    var name = Path.GetFileName(path);
                    if (name == ".DS_Store") continue;
                    var logged = log.GetValueOrDefault(path);
                    var isDir = Directory.Exists(path) && new FileInfo(path).LinkTarget == null;
                    list.Add(new TrashItem(logged != null ? Path.GetFileName(logged.Original) : name, path, logged?.Original,
                        DateAdded(path) ?? logged?.Deleted, Trash.SizeOf(path), isDir));
                }
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
        // Entries for items no longer in the Trash (emptied in Finder, put back) are dropped.
        var stale = log.Keys.Where(k => !Path.Exists(k)).ToList();
        if (stale.Count > 0) UpdateLog(l => { foreach (var k in stale) l.Remove(k); });
        return list;
    }

    /// <summary>~/.Trash, and /Volumes/X/.Trashes/&lt;uid&gt; on other volumes.</summary>
    private static IEnumerable<string> TrashFolders()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
        var uid = getuid().ToString();
        string[] volumes;
        try { volumes = Directory.GetDirectories("/Volumes"); } catch { yield break; }
        foreach (var v in volumes)
        {
            var t = Path.Combine(v, ".Trashes", uid);
            if (Directory.Exists(t)) yield return t;
        }
    }

    /// <summary>When the item was put in the Trash: the date it was added to that folder, as Finder shows it.</summary>
    private static DateTime? DateAdded(string path)
    {
        try
        {
            var url = FileUrl(path);
            if (SendGetResource(url, Sel("getResourceValue:forKey:error:"), out var value, AddedToDirectoryDateKey, out _) == 0 || value == IntPtr.Zero)
                return null;
            var seconds = SendDouble(value, Sel("timeIntervalSince1970"));
            return DateTime.UnixEpoch.AddSeconds(seconds).ToLocalTime();
        }
        catch { return null; }
    }

    private static IntPtr AddedToDirectoryDateKey
    {
        get
        {
            // The exported constant if it can be found; its value is its own name, which works as the key too.
            if (NativeLibrary.TryGetExport(EnsureFoundation(), "NSURLAddedToDirectoryDateKey", out var p) && Marshal.ReadIntPtr(p) is var s && s != IntPtr.Zero)
                return s;
            return NSString("NSURLAddedToDirectoryDateKey");
        }
    }

    // ---------- the log of what Orbit trashed ----------

    private sealed record Logged(string Original, DateTime Deleted);

    /// <summary>The log file; tests point it elsewhere.</summary>
    internal static string LogPath { get; set; } = Path.Combine(AppPaths.DataFolder, "trash-log.json");

    private static void Log(string trashPath, string original) => UpdateLog(l => l[trashPath] = new Logged(original, DateTime.Now));

    public static void Forget(string trashPath) => UpdateLog(l => l.Remove(trashPath));

    private static Dictionary<string, Logged> ReadLog()
    {
        lock (Gate)
        {
            try { return JsonSerializer.Deserialize<Dictionary<string, Logged>>(File.ReadAllText(LogPath)) ?? []; }
            catch { return []; } // none yet, or unreadable: start again
        }
    }

    private static void UpdateLog(Action<Dictionary<string, Logged>> change)
    {
        lock (Gate)
        {
            var log = ReadLog();
            change(log);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.WriteAllText(LogPath, JsonSerializer.Serialize(log));
            }
            catch { /* the log is a convenience: trashing must not fail because of it */ }
        }
    }

    // ---------- Objective-C ----------

    private static IntPtr _foundation;

    /// <summary>Loads Foundation (NSFileManager, NSURL, NSString) in case nothing has yet.</summary>
    private static IntPtr EnsureFoundation()
    {
        lock (Gate)
        {
            if (_foundation == IntPtr.Zero) _foundation = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
            return _foundation;
        }
    }

    private static IntPtr Sel(string name) => sel_registerName(name);

    /// <summary>An autoreleased NSString; only valid inside the current autorelease pool.</summary>
    private static IntPtr NSString(string s)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(s);
        try { return Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), utf8); } // copies the bytes
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private static IntPtr FileUrl(string path) => Send(objc_getClass("NSURL"), Sel("fileURLWithPath:"), NSString(path));

    private static string? ToString(IntPtr nsString) =>
        nsString == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    [DllImport(ObjC)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);

    // id (id self, SEL op)
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr op);
    // id (id self, SEL op, id/pointer arg)
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr op, IntPtr arg);
    // BOOL trashItemAtURL:(NSURL*) resultingItemURL:(NSURL**) error:(NSError**)
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendTrash(IntPtr self, IntPtr op, IntPtr url, out IntPtr resultingUrl, out IntPtr error);
    // BOOL getResourceValue:(id*) forKey:(NSString*) error:(NSError**)
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendGetResource(IntPtr self, IntPtr op, out IntPtr value, IntPtr key, out IntPtr error);
    // double (id self, SEL op): returned in a float register on both x86-64 and arm64, so plain objc_msgSend is right
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double SendDouble(IntPtr self, IntPtr op);

    [DllImport("libc")] private static extern uint getuid();
}
