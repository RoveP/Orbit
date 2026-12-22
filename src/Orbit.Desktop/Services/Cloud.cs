using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>Folders kept in sync by a cloud service: iCloud Drive and what's in ~/Library/CloudStorage on macOS, OneDrive on Windows.</summary>
public static class Cloud
{
    public static IReadOnlyList<Place> Folders()
    {
        var list = new List<Place>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            var icloud = Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs");
            if (Directory.Exists(icloud)) list.Add(new Place("iCloud Drive", icloud, "cloud"));
            try
            {
                foreach (var d in new DirectoryInfo(Path.Combine(home, "Library", "CloudStorage")).EnumerateDirectories().Where(d => !d.Name.StartsWith('.')))
                    list.Add(new Place(DisplayName(d.Name), d.FullName, "cloud"));
            }
            catch { /* none, or not allowed to look */ }
        }
        else
            foreach (var env in new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" })
                if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } p && Directory.Exists(p) && list.All(x => !x.Path.Equals(p, FileIdentity.PathComparison)))
                    list.Add(new Place(Path.GetFileName(Path.TrimEndingDirectorySeparator(p)), p, "cloud"));
        return list;
    }

    /// <summary>macOS names the folders "OneDrive-Contoso" and "GoogleDrive-name@example.com".</summary>
    private static string DisplayName(string folder)
    {
        var dash = folder.IndexOf('-');
        var service = dash < 0 ? folder : folder[..dash];
        if (service == "GoogleDrive") service = "Google Drive";
        return dash < 0 ? service : $"{service} ({folder[(dash + 1)..]})";
    }
}
