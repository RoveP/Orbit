using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Recently opened files for the Home page. macOS notes when a file was last opened (by any app that says so) and Spotlight can list
/// them. Elsewhere: the files opened from Orbit itself (on Windows the WPF app reads the system's own recent list).
/// </summary>
public static partial class RecentFiles
{
    public sealed record Recent(string Path, DateTime When);

    public static async Task<List<Recent>> GetAsync(int max)
    {
        var list = OperatingSystem.IsMacOS() ? await FromSpotlight() : App.Settings.RecentFiles.ToList();
        return list.OrderByDescending(r => r.When).Where(r => File.Exists(r.Path)).Take(max).ToList();
    }

    /// <summary>A file was opened from Orbit.</summary>
    public static void Note(string path)
    {
        if (OperatingSystem.IsMacOS()) return; // the system keeps track
        App.Settings.RecentFiles = App.Settings.RecentFiles.Where(r => !r.Path.Equals(path, FileIdentity.PathComparison)).Prepend(new Recent(path, DateTime.Now)).Take(40).ToList();
    }

    [GeneratedRegex(@"^(?<path>/.+?)\s+kMDItemLastUsedDate = (?<when>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d [+-]\d{4})$", RegexOptions.Multiline)]
    private static partial Regex Line();

    private static async Task<List<Recent>> FromSpotlight()
    {
        var psi = new ProcessStartInfo(Spotlight.Mdfind) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in new[] { "-attr", "kMDItemLastUsedDate", "kMDItemLastUsedDate >= $time.today(-90) && kMDItemContentTypeTree != \"public.directory\"" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return [];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
        string text;
        try { text = await p.StandardOutput.ReadToEndAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } return []; }
        var library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library") + "/";
        return Line().Matches(text)
            .Select(m => new Recent(m.Groups["path"].Value.TrimEnd(), DateTime.TryParseExact(m.Groups["when"].Value, "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : default))
            // Files people open, not what apps and the system use behind the scenes.
            .Where(r => r.When != default && !r.Path.StartsWith("/System/") && !r.Path.StartsWith("/Library/") && !r.Path.StartsWith("/Applications/") && !r.Path.StartsWith("/private/")
                && (!r.Path.StartsWith(library) || r.Path.StartsWith(library + "CloudStorage/") || r.Path.StartsWith(library + "Mobile Documents/")))
            .ToList();
    }
}
