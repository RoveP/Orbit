namespace Orbit.Desktop.Views.Pages;

/// <summary>Keys as the user's system names them: Cmd and Option on macOS, Ctrl and Alt on Windows.</summary>
public static class KeyNames
{
    public static string Mod => OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
    public static string Alt => OperatingSystem.IsMacOS() ? "Option" : "Alt";

    /// <summary>"Mod+Shift+P" with the system's names: "Cmd+Shift+P" or "Ctrl+Shift+P".</summary>
    public static string Of(string keys) =>
        string.Join("+", keys.Split('+').Select(k => k switch { "Mod" => Mod, "Alt" => Alt, _ => k }));

    // For XAML ({x:Static p:KeyNames.SetAttributes}): keys named in the Welcome page's text.
    public static string SetAttributes => Of("Mod+G");
    public static string Palette => Of("Mod+Shift+P");
}
