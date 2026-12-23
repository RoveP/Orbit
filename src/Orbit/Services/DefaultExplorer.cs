using Microsoft.Win32;

namespace Orbit.Services;

/// <summary>
/// Makes Orbit open folders instead of Windows Explorer (double-clicking folders, drives, Win+E),
/// for the current user only. Fully reversible with <see cref="Restore"/>.
/// The desktop and taskbar stay Windows Explorer's.
/// </summary>
public static class DefaultExplorer
{
    private const string VerbName = "Orbit";
    private const string OldVerbName = "TagExplorer"; // the app's legacy name
    private const string WinEKey = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";

    private static string ExePath => Environment.ProcessPath!;

    public static bool IsDefault
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell");
            return (k?.GetValue("") as string) is VerbName or OldVerbName;
        }
    }

    public static void MakeDefault()
    {
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            using var shell = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{cls}\shell");
            shell.SetValue("", VerbName);
            using var verb = shell.CreateSubKey(VerbName);
            verb.SetValue("", "Open in Orbit");
            using var cmd = verb.CreateSubKey("command");
            cmd.SetValue("", $"\"{ExePath}\" \"%1\"");
        }
        // Win+E and "This PC" from the Start menu.
        using (var cmd = Registry.CurrentUser.CreateSubKey(WinEKey + @"\shell\opennewwindow\command"))
        {
            cmd.SetValue("", $"\"{ExePath}\"");
            cmd.SetValue("DelegateExecute", "");
        }
    }

    /// <summary>
    /// After an update moved or renamed the app: if folders were set to open in it, point that at this exe.
    /// Only acts when the user had already chosen it as their explorer. Run by install.ps1 with --relink-default-explorer.
    /// </summary>
    public static bool Relink()
    {
        if (!IsDefault) return false;
        Restore();
        MakeDefault();
        return true;
    }

    /// <summary>
    /// Run by the uninstaller with --restore-default-explorer: restores Windows Explorer only if folders open in this exe,
    /// so removing one copy of Orbit never unhooks another.
    /// </summary>
    public static bool RestoreIfHere()
    {
        if (!IsDefault) return false;
        using var cmd = Registry.CurrentUser.OpenSubKey($@"Software\Classes\Directory\shell\{VerbName}\command");
        if ((cmd?.GetValue("") as string)?.Contains(ExePath, StringComparison.OrdinalIgnoreCase) != true) return false;
        Restore();
        return true;
    }

    public static void Restore()
    {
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
}
