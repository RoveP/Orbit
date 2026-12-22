using Microsoft.Win32;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Makes Orbit open folders instead of Windows Explorer (double-clicking folders and drives, Win+E), for the current user
/// only, and undoes it with <see cref="Restore"/>. The desktop and taskbar stay Explorer's. Only on Windows: on macOS nothing
/// can take Finder's place, so <see cref="IsSupported"/> is false there and the app shouldn't offer it.
/// </summary>
public static class DefaultExplorer
{
    private const string VerbName = "Orbit";
    private const string OldVerbName = "TagExplorer"; // the app's earlier name
    private const string WinEKey = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Whether folders open in Orbit (this app or the WPF one, which use the same verb).</summary>
    public static bool IsDefault
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell");
            return (k?.GetValue("") as string) is VerbName or OldVerbName;
        }
    }

    /// <summary>Makes folders open in this Orbit. Also points an earlier setting at this copy of the app.</summary>
    public static void Set()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var (key, name, value) in RegistryValues(StartAtLogin.LaunchCommand()))
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue(name, value);
        }
    }

    public static void Restore()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            using var shell = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{cls}\shell", writable: true);
            if (shell == null) continue;
            if ((shell.GetValue("") as string) is VerbName or OldVerbName) shell.DeleteValue("", false);
            shell.DeleteSubKeyTree(VerbName, false);
            shell.DeleteSubKeyTree(OldVerbName, false);
        }
        Registry.CurrentUser.DeleteSubKeyTree(WinEKey, false);
    }

    /// <summary>
    /// What <see cref="Set"/> writes under HKEY_CURRENT_USER for an app started by <paramref name="command"/> (the program,
    /// then any arguments it needs): key, value name ("" is the default value), value.
    /// </summary>
    public static IReadOnlyList<(string Key, string Name, string Value)> RegistryValues(IReadOnlyList<string> command)
    {
        var app = string.Join(" ", command.Select(Quote));
        var list = new List<(string, string, string)>();
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            var shell = $@"Software\Classes\{cls}\shell";
            list.Add((shell, "", VerbName));
            list.Add((shell + @"\" + VerbName, "", "Open in Orbit"));
            list.Add((shell + @"\" + VerbName + @"\command", "", app + " \"%1\""));
        }
        // Win+E and "This PC" from the Start menu. An empty DelegateExecute makes Windows run the command instead of Explorer.
        list.Add((WinEKey + @"\shell\opennewwindow\command", "", app));
        list.Add((WinEKey + @"\shell\opennewwindow\command", "DelegateExecute", ""));
        return list;
    }

    private static string Quote(string s) => "\"" + s + "\"";
}
