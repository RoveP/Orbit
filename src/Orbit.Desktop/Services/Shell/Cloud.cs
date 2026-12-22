using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Orbit.Core;

namespace Orbit.Desktop.Services.Shell;

/// <summary>Where a file in a synced folder is: only in the cloud, on this device, or always kept on this device.</summary>
public enum CloudState { None, OnlineOnly, OnDevice, AlwaysOnDevice }

/// <summary>
/// Cloud-synced folders (OneDrive, iCloud Drive, Dropbox, Google Drive…): where they are, for the sidebar, and whether a
/// file in them is online-only. Windows: everything registered with the Cloud Files API, read from file attributes.
/// macOS: iCloud Drive and the File Provider folders in ~/Library/CloudStorage; online-only files are iCloud's
/// ".name.icloud" placeholders or files the system marks dataless.
/// </summary>
public static class Cloud
{
    private const int Pinned = 0x80000, Unpinned = 0x100000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;

    private static IReadOnlyList<(string Name, string Path)>? _roots;

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The synced folders, sorted by name. Found once; <see cref="Reload"/> looks again (e.g. after signing in to OneDrive).</summary>
    public static IReadOnlyList<(string Name, string Path)> Roots() => _roots ??= LoadRoots();

    public static void Reload() => _roots = null;

    /// <summary>True when the path is a synced folder or inside one.</summary>
    public static bool IsInRoot(string path) => Roots().Any(r => IsUnder(path, r.Path));

    public static CloudState GetState(FileEntry entry) => GetState(entry.FullPath, entry.Attributes);

    /// <summary>Reads the attributes itself; prefer the overloads that take them when listing a folder.</summary>
    public static CloudState GetState(string path)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch { return CloudState.None; }
        return GetState(path, attrs);
    }

    public static CloudState GetState(string path, FileAttributes attrs)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (IsICloudPlaceholder(path)) return CloudState.OnlineOnly;
            if (!IsInRoot(path)) return CloudState.None;
            return IsDataless(path) ? CloudState.OnlineOnly : CloudState.OnDevice;
        }
        if (!OperatingSystem.IsWindows() || !IsInRoot(path)) return CloudState.None;
        var a = (int)attrs;
        if ((a & Pinned) != 0) return CloudState.AlwaysOnDevice;
        if ((a & (RecallOnDataAccess | RecallOnOpen | Unpinned)) != 0 || (attrs & FileAttributes.Offline) != 0) return CloudState.OnlineOnly;
        return CloudState.OnDevice;
    }

    /// <summary>
    /// True for a file whose contents are only in the cloud: reading it would download it. Works outside synced folders
    /// too (any Cloud Files provider on Windows), so thumbnails never trigger a download.
    /// </summary>
    public static bool IsOnlineOnly(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return IsICloudPlaceholder(path) || IsDataless(path);
            if (OperatingSystem.IsWindows()) return IsOnlineOnly(File.GetAttributes(path));
        }
        catch { /* missing or no access: nothing to download either */ }
        return false;
    }

    /// <summary>Windows: the attributes of a file that is only in the cloud.</summary>
    public static bool IsOnlineOnly(FileAttributes a) =>
        ((int)a & (RecallOnDataAccess | RecallOnOpen)) != 0 || (a & FileAttributes.Offline) != 0;

    private static bool IsUnder(string path, string root)
    {
        if (!path.StartsWith(root, PathComparison)) return false;
        if (path.Length == root.Length) return true;
        var c = path[root.Length];
        return c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar || root.EndsWith(Path.DirectorySeparatorChar);
    }

    private static IReadOnlyList<(string Name, string Path)> LoadRoots()
    {
        List<(string Name, string Path)> list = [];
        try
        {
            if (OperatingSystem.IsWindows()) list = WindowsRoots();
            else if (OperatingSystem.IsMacOS()) list = MacRoots();
        }
        catch { /* no cloud section rather than no app */ }
        return list.DistinctBy(r => OperatingSystem.IsWindows() ? r.Path.ToLowerInvariant() : r.Path)
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---------- Windows ----------

    [SupportedOSPlatform("windows")]
    private static List<(string Name, string Path)> WindowsRoots()
    {
        var list = new List<(string Name, string Path)>();
        try
        {
            // Every sync engine (OneDrive, Dropbox, Google Drive, iCloud for Windows…) registers its folders here, per user.
            using var mgr = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            foreach (var id in mgr?.GetSubKeyNames() ?? [])
            {
                using var k = mgr!.OpenSubKey(id);
                using var users = k?.OpenSubKey("UserSyncRoots");
                if (users == null) continue;
                foreach (var v in users.GetValueNames())
                {
                    if (sid != null && !v.Equals(sid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (users.GetValue(v) is not string path || !Directory.Exists(path)) continue;
                    path = path.TrimEnd('\\');
                    var name = k!.GetValue("DisplayNameResource") as string;
                    // "@C:\...dll,-123" is a resource reference: the folder's own name ("OneDrive - Contoso") reads as well.
                    if (string.IsNullOrEmpty(name) || name.StartsWith('@')) name = Path.GetFileName(path);
                    list.Add((name, path));
                }
            }
        }
        catch { /* registry not readable: OneDrive's variables below still work */ }
        // OneDrive's own variables, in case the registry entry is missing.
        foreach (var env in new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" })
            if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } p && Directory.Exists(p))
            {
                p = p.TrimEnd('\\');
                if (list.All(r => !r.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) list.Add((Path.GetFileName(p), p));
            }
        return list;
    }

    // ---------- macOS ----------

    [SupportedOSPlatform("macos")]
    private static List<(string Name, string Path)> MacRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<(string Name, string Path)>();
        var icloud = Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs");
        if (Directory.Exists(icloud)) list.Add(("iCloud Drive", icloud));

        // File Provider apps keep their folders here, named "<Provider>-<account>": OneDrive-Personal, OneDrive-Contoso,
        // GoogleDrive-me@gmail.com, Dropbox, Box-Box.
        var storage = Path.Combine(home, "Library", "CloudStorage");
        if (Directory.Exists(storage))
        {
            var found = Directory.EnumerateDirectories(storage)
                .Select(d => (Path: d, Parts: Path.GetFileName(d).Split('-', 2)))
                .Select(x => (x.Path, Provider: x.Parts[0], Account: x.Parts.Length > 1 ? x.Parts[1] : ""))
                .ToList();
            foreach (var (path, provider, account) in found)
            {
                var pretty = provider switch
                {
                    "GoogleDrive" => "Google Drive",
                    "OneDrive" => "OneDrive",
                    _ => provider,
                };
                // Show the account only when it tells two folders apart or names a work account ("OneDrive - Contoso").
                var onlyOne = found.Count(f => f.Provider == provider) == 1;
                var hideAccount = account.Length == 0 || account == "Personal" || account == provider || (onlyOne && account.Contains('@'));
                list.Add((hideAccount ? pretty : $"{pretty} - {account}", path));
            }
        }

        // Dropbox before it moved to File Provider.
        var dropbox = Path.Combine(home, "Dropbox");
        if (Directory.Exists(dropbox) && !list.Any(r => r.Name.StartsWith("Dropbox", StringComparison.Ordinal))) list.Add(("Dropbox", dropbox));
        return list;
    }

    /// <summary>iCloud Drive (before macOS 14) keeps files that are only in the cloud as hidden ".name.icloud" stand-ins.</summary>
    private static bool IsICloudPlaceholder(string path)
    {
        var name = Path.GetFileName(path.AsSpan());
        return name.Length > 7 && name[0] == '.' && name.EndsWith(".icloud", StringComparison.Ordinal);
    }

    // struct stat (64-bit inode): st_flags is a uint32 at offset 116 of 144 bytes. SF_DATALESS marks a file whose contents
    // a File Provider (iCloud Drive since macOS 14, OneDrive, Dropbox…) hasn't downloaded. stat itself doesn't download.
    private const int StatSize = 144, FlagsOffset = 116;
    private const uint SF_DATALESS = 0x40000000;

    [SupportedOSPlatform("macos")]
    private static bool IsDataless(string path)
    {
        try
        {
            var buf = new byte[StatSize + 16]; // a little spare, in case a future SDK grows the struct
            var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? stat_x64(path, buf) : stat_arm64(path, buf);
            return rc == 0 && (BitConverter.ToUInt32(buf, FlagsOffset) & SF_DATALESS) != 0;
        }
        catch { return false; }
    }

    // On Intel Macs the 64-bit-inode stat is exported as stat$INODE64; on Apple silicon there is only stat.
    [DllImport("libc", EntryPoint = "stat$INODE64")]
    private static extern int stat_x64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] buf);

    [DllImport("libc", EntryPoint = "stat")]
    private static extern int stat_arm64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] buf);
}
