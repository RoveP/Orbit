namespace Orbit.Desktop.Services;

/// <summary>Windows versions of the shell actions. Simple Process.Start versions for now; the WPF app has the full ones.</summary>
public sealed class WindowsShell : IPlatformShell
{
    public string FileManagerName => OperatingSystem.IsWindows() ? "Explorer" : "file manager";
    public string TrashName => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";
    public bool SupportsQuickLook => false;

    public void Open(string path) => Proc.ShellOpen(path);

    // TODO (Windows): list apps from the registry (OpenWithProgids / SHAssocEnumHandlers), as Explorer's "Open with" does.
    public IReadOnlyList<AppChoice> GetOpenWithApps(string path) => [];

    public void OpenWith(string path, AppChoice app) => Proc.Start(app.Path, path);

    public void Reveal(string path)
    {
        if (OperatingSystem.IsWindows()) Proc.Start("explorer.exe", "/select," + path);
        else Proc.ShellOpen(Path.GetDirectoryName(path) ?? path);
    }

    public void QuickLook(IReadOnlyList<string> paths, bool toggle) { }

    public void OpenTerminal(string folder)
    {
        if (!OperatingSystem.IsWindows()) return; // TODO: Linux terminals
        try { Proc.Start("wt.exe", "-d", folder); }
        catch { Proc.Start("cmd.exe", "/K", "cd", "/d", folder); }
    }

    public string? MoveToTrash(string path, out string? trashedTo)
    {
        trashedTo = null; // the Recycle Bin's own $I file records where it came from
        if (!OperatingSystem.IsWindows()) return "Moving to the trash is not supported on this system yet.";
        try
        {
            const Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
            const Microsoft.VisualBasic.FileIO.RecycleOption bin = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
            if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, ui, bin);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, ui, bin);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public IReadOnlyList<Place> GetVolumes()
    {
        var list = new List<Place>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                var label = d.VolumeLabel.Length > 0 ? d.VolumeLabel : d.DriveType == DriveType.Network ? "Network" : "Local Disk";
                list.Add(new Place($"{label} ({d.Name.TrimEnd('\\')})", d.RootDirectory.FullName, "drive"));
            }
            catch { }
        }
        return list;
    }
}
