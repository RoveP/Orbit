using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Pages;

/// <summary>Something on Home that shows a location when clicked.</summary>
public interface IHomeLink
{
    NavLocation Target { get; }
}

/// <summary>A folder card in Quick access: a pinned folder, or a cloud folder (drawn with the cloud icon).</summary>
public sealed record HomeFolder(string Name, string Path, bool IsCloud) : IHomeLink
{
    public TagIcon? Icon => TagIcons.Find(IsCloud ? "cloud" : "folder");
    public NavLocation Target => new FolderNav(Path);
}

/// <summary>An Orbit card: its name, what it shows, in its color.</summary>
public sealed record HomeOrbit(string Name, string Description, IBrush Brush, NavLocation Target) : IHomeLink
{
    public TagIcon? Icon => TagIcons.Find("orbit");
}

/// <summary>A value row in an attribute's column.</summary>
public sealed record HomeValue(long Id, string Name, string FullName, TagIcon? Icon, IBrush Brush, string? Count, NavLocation Target) : IHomeLink;

/// <summary>An attribute's column: its name on top (shows any of its values), its values as rows below.</summary>
public sealed record HomeAttribute(long Id, string Name, TagIcon? Icon, string? Count, NavLocation Target, IReadOnlyList<HomeValue> Values) : IHomeLink
{
    public bool IsEmpty => Values.Count == 0;
}

public sealed record HomeRecent(string Path, string Name, string Folder, string When)
{
    public TagIcon? Icon => TagIcons.Find("file");
}

/// <summary>A drive card; <see cref="Space"/> is null until its free space is known (or when it can't be read).</summary>
public sealed record HomeDrive(string Name, string Path, double UsedFraction = 0, string? Space = null) : IHomeLink
{
    public TagIcon Icon => UiIcons.Drive;
    public bool HasSpace => Space != null;
    public NavLocation Target => new FolderNav(Path);
}

internal static class HomeFormat
{
    public static IBrush Brush(string? hex) => new ImmutableSolidColorBrush(Color.TryParse(hex, out var c) ? c : Colors.Gray);

    public static string? Count(int n) => n > 0 ? n.ToString("N0", CultureInfo.CurrentCulture) : null;

    /// <summary>"Just now", "12 min ago", "Today 14:05", "Yesterday 09:12", "Tuesday", then the date.</summary>
    public static string Ago(DateTime t, DateTime now)
    {
        var d = now - t;
        if (d.TotalMinutes < 1) return "Just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (t.Date == now.Date) return "Today " + t.ToString("t", CultureInfo.CurrentCulture);
        if (t.Date == now.Date.AddDays(-1)) return "Yesterday " + t.ToString("t", CultureInfo.CurrentCulture);
        if (d.TotalDays < 7) return t.ToString("dddd", CultureInfo.CurrentCulture);
        return t.ToString("d", CultureInfo.CurrentCulture);
    }
}
