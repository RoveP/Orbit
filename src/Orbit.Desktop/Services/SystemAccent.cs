using Avalonia;
using Avalonia.Media;

namespace Orbit.Desktop.Services;

/// <summary>
/// The system's accent color and its shades, as resources the theme uses (SystemAccentColor, …Light1-3, …Dark1-3).
/// On Windows the shades are the ones Windows itself made (Explorer's AccentPalette), the same the first Orbit drew with.
/// </summary>
public static class SystemAccent
{
    private static readonly string[] Keys =
        ["SystemAccentColorLight3", "SystemAccentColorLight2", "SystemAccentColorLight1", "SystemAccentColor",
         "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];

    public static void Apply(Application app)
    {
        if (!OperatingSystem.IsWindows() || Palette() is not { } colors) return;
        for (var i = 0; i < Keys.Length; i++) app.Resources[Keys[i]] = colors[i];
    }

    /// <summary>Light3, Light2, Light1, accent, Dark1, Dark2, Dark3; or null.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Color[]? Palette()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (key?.GetValue("AccentPalette") is not byte[] { Length: >= 28 } b) return null;
            return Enumerable.Range(0, 7).Select(i => Color.FromRgb(b[i * 4], b[i * 4 + 1], b[i * 4 + 2])).ToArray();
        }
        catch (Exception) { return null; }
    }
}
