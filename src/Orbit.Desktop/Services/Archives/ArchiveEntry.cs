namespace Orbit.Desktop.Services.Archives;

/// <summary>
/// Something inside an archive. <see cref="Path"/> is its path inside the archive with '/' between folders and no leading
/// or trailing '/' ("docs/brief.txt"); <see cref="Size"/> is -1 for folders.
/// </summary>
public sealed record ArchiveEntry(string Path, string Name, bool IsFolder, long Size, DateTime Modified)
{
    /// <summary>The folder inside the archive this entry is in; "" for the archive's root.</summary>
    public string Parent => Path.LastIndexOf('/') is var slash and >= 0 ? Path[..slash] : "";
}

/// <summary>What <see cref="ArchiveService.CompressAsync"/> makes.</summary>
public enum ArchiveFormat { Zip, SevenZip }

/// <summary>An archive couldn't be read, extracted or made. The message is written to be shown to the user as it is.</summary>
public sealed class ArchiveException(string message, Exception? inner = null) : Exception(message, inner);
