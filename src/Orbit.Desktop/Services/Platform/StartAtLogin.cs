using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Starts Orbit, without a window (<c>--background</c>), when the user signs in: a value in the user's Run key on Windows,
/// a LaunchAgent in ~/Library/LaunchAgents on macOS. Both are the user's own and undone by <see cref="Set"/>(false).
/// </summary>
public static class StartAtLogin
{
    public const string BackgroundArgument = "--background";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Orbit";
    public const string LaunchAgentLabel = "com.orbit.desktop";

    public static string LaunchAgentPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", LaunchAgentLabel + ".plist");

    public static bool Get()
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return File.Exists(LaunchAgentPath);
            if (!OperatingSystem.IsWindows()) return false;
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunValue) is string;
        }
        catch { return false; }
    }

    /// <summary>Turns starting at sign-in on or off. Throws when the system refuses (the caller shows why).</summary>
    public static void Set(bool on)
    {
        var command = LaunchCommand();
        if (OperatingSystem.IsMacOS())
        {
            // launchd reads the folder at the next sign-in; loading it now would only start a second Orbit that hands off and quits.
            if (on)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LaunchAgentPath)!);
                File.WriteAllText(LaunchAgentPath, LaunchAgentPlist(command));
            }
            else File.Delete(LaunchAgentPath);
        }
        else if (OperatingSystem.IsWindows())
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue(RunValue, RunCommand(command));
            else k.DeleteValue(RunValue, false);
        }
    }

    /// <summary>
    /// How to start this Orbit: its executable, or the dotnet host and Orbit's dll when it was started as <c>dotnet Orbit.Desktop.dll</c>.
    /// </summary>
    public static IReadOnlyList<string> LaunchCommand()
    {
        var exe = Environment.ProcessPath ?? "";
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && Assembly.GetEntryAssembly()?.Location is { Length: > 0 } dll)
            return [exe, dll];
        return [exe];
    }

    /// <summary>The Run key's value: the command, quoted, with <c>--background</c>.</summary>
    public static string RunCommand(IReadOnlyList<string> command) =>
        string.Join(" ", command.Select(a => "\"" + a + "\"")) + " " + BackgroundArgument;

    /// <summary>The LaunchAgent that starts <paramref name="command"/> with <c>--background</c> at sign-in.</summary>
    public static string LaunchAgentPlist(IReadOnlyList<string> command)
    {
        var args = string.Concat(command.Append(BackgroundArgument).Select(a => $"\n        <string>{SecurityElement.Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{LaunchAgentLabel}</string>
                <key>ProgramArguments</key>
                <array>{args}
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>ProcessType</key>
                <string>Interactive</string>
            </dict>
            </plist>

            """;
    }
}
