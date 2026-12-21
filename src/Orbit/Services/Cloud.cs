using Microsoft.Win32;

namespace Orbit.Services;

public enum CloudState { None, OnlineOnly, Local, AlwaysLocal }

/// <summary>
/// OneDrive and other cloud-synced folders (anything registered with Windows' Cloud Files API):
/// where they are, and whether a file is online-only, on this PC, or always kept on this PC.
/// </summary>
public static class Cloud
{
    public sealed record SyncRoot(string Path, string Name);

    private const int Pinned = 0x80000, Unpinned = 0x100000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;

    private static List<SyncRoot>? _roots;

    public static IReadOnlyList<SyncRoot> Roots => _roots ??= LoadRoots();

    public static void Reload() => _roots = null;

    private static List<SyncRoot> LoadRoots()
    {
        var list = new List<SyncRoot>();
        try
        {
            using var mgr = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            foreach (var id in mgr?.GetSubKeyNames() ?? [])
            {
                using var k = mgr!.OpenSubKey(id);
                using var users = k?.OpenSubKey("UserSyncRoots");
                if (users == null) continue;
                var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                foreach (var v in users.GetValueNames())
                {
                    if (sid != null && !v.Equals(sid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (users.GetValue(v) is not string path || !Directory.Exists(path)) continue;
                    var name = k!.GetValue("DisplayNameResource") as string;
                    if (string.IsNullOrEmpty(name) || name.StartsWith('@')) name = System.IO.Path.GetFileName(path.TrimEnd('\\'));
                    list.Add(new SyncRoot(path.TrimEnd('\\'), name));
                }
            }
        }
        catch { }
        // OneDrive's own variables, in case the registry entry is missing.
        foreach (var env in new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" })
            if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } p && Directory.Exists(p) && list.All(r => !r.Path.Equals(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                list.Add(new SyncRoot(p.TrimEnd('\\'), System.IO.Path.GetFileName(p.TrimEnd('\\'))));
        return list.DistinctBy(r => r.Path.ToLowerInvariant()).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool IsInSyncRoot(string path) =>
        Roots.Any(r => path.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase) && (path.Length == r.Path.Length || path[r.Path.Length] == '\\'));

    public static CloudState StateOf(string path, FileAttributes attrs)
    {
        if (Roots.Count == 0 || !IsInSyncRoot(path)) return CloudState.None;
        var a = (int)attrs;
        if ((a & Pinned) != 0) return CloudState.AlwaysLocal;
        if ((a & (RecallOnDataAccess | RecallOnOpen | Unpinned)) != 0 || (attrs & FileAttributes.Offline) != 0) return CloudState.OnlineOnly;
        return CloudState.Local;
    }

    public static (string Glyph, string Tip) Badge(CloudState s) => s switch
    {
        CloudState.OnlineOnly => ("\uE753", "Available when online"),
        CloudState.Local => ("\uE930", "Available on this device"),
        CloudState.AlwaysLocal => ("\uEC61", "Always available on this device"),
        _ => ("", ""),
    };
}
