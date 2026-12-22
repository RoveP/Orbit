using System.Globalization;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Services.Preview;

/// <summary>What the preview shows for an item.</summary>
public enum PreviewKind { Folder, Image, Text, Markdown, Pdf, Audio, Video, Other }

/// <summary>An item as the preview's header describes it: read off the UI thread, once per item.</summary>
public sealed record PreviewItem(string Path, string Name, bool IsDirectory, long Size, DateTime Modified, PreviewKind Kind)
{
    public string KindName => IsDirectory ? "Folder" : System.IO.Path.GetExtension(Name) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() + " file" : "File";

    /// <summary>"PNG file · 12 KB · Modified 22/12/2026 10:15": the facts every item has.</summary>
    public List<string> Facts()
    {
        var facts = new List<string> { KindName };
        if (!IsDirectory && Size >= 0) facts.Add(ItemRow.FormatSize(Size));
        if (Modified != default) facts.Add("Modified " + Modified.ToString("g", CultureInfo.CurrentCulture));
        return facts;
    }
}

/// <summary>
/// Which kind of preview a file gets, and reading what the preview needs from disk. Everything here runs off the UI
/// thread and never throws for a file that can't be read: the caller gets null or false and shows a message.
/// </summary>
public static class PreviewFiles
{
    private static readonly HashSet<string> ImageExt = Set(".png .jpg .jpeg .jfif .gif .bmp .webp .ico .wbmp .tif .tiff .heic .heif .avif");
    private static readonly HashSet<string> VideoExt = Set(".mp4 .m4v .mov .wmv .avi .mkv .webm .mpg .mpeg .3gp .mts .m2ts .ts");
    private static readonly HashSet<string> AudioExt = Set(".mp3 .wav .wma .m4a .aac .flac .ogg .opus .mid .midi .aiff .aif");
    private static readonly HashSet<string> MarkdownExt = Set(".md .markdown");
    private static readonly HashSet<string> TextExt = Set(
        ".txt .log .csv .tsv .json .jsonc .xml .xaml .axaml .config .csproj .fsproj .vbproj .props .targets .sln .slnx .resx .svg .yml .yaml .toml .ini .cfg .conf .env .editorconfig .gitignore .gitattributes .plist " +
        ".cs .vb .fs .fsx .c .h .cpp .cc .hpp .cxx .m .mm .java .kt .kts .go .rs .swift .py .rb .php .pl .lua .r .dart .scala .groovy .gradle " +
        ".js .mjs .cjs .ts .tsx .jsx .vue .svelte .html .htm .css .scss .sass .less " +
        ".ps1 .psm1 .psd1 .sh .bash .zsh .fish .bat .cmd .sql .graphql .proto .tf .bicep .dockerfile .reg .patch .diff .tex .razor .cshtml");

    private static HashSet<string> Set(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    /// <summary>Files of an unknown type are only sniffed for text up to this size, as FileText does in the WPF app.</summary>
    public const long MaxSniffSize = 10 * 1024 * 1024;

    /// <summary>Text shown is cut here: enough for any file someone reads in a preview, and the editor stays quick.</summary>
    public const int MaxTextChars = 400_000;

    public static bool IsImage(string path) => ImageExt.Contains(System.IO.Path.GetExtension(path));

    /// <summary>Reads what the header needs and picks the kind; null when the item is gone or can't be read.</summary>
    public static PreviewItem? Describe(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var d = new DirectoryInfo(path);
                return new PreviewItem(path, NameOf(path), true, -1, d.LastWriteTime, PreviewKind.Folder);
            }
            var f = new FileInfo(path);
            if (!f.Exists) return null;
            return new PreviewItem(path, f.Name, false, f.Length, f.LastWriteTime, KindOf(path, f.Length));
        }
        catch { return null; }
    }

    /// <summary>A drive's root has no file name: show the path itself ("C:\", "/").</summary>
    private static string NameOf(string path) => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;

    public static PreviewKind KindOf(string path, long size)
    {
        var ext = System.IO.Path.GetExtension(path);
        if (ImageExt.Contains(ext)) return PreviewKind.Image;
        if (MarkdownExt.Contains(ext)) return PreviewKind.Markdown;
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return PreviewKind.Pdf;
        if (VideoExt.Contains(ext)) return PreviewKind.Video;
        if (AudioExt.Contains(ext)) return PreviewKind.Audio;
        if (TextExt.Contains(ext)) return PreviewKind.Text;
        return size <= MaxSniffSize && LooksLikeText(path) ? PreviewKind.Text : PreviewKind.Other;
    }

    /// <summary>The first 8 KB has no zero bytes and hardly any control characters (or starts with a UTF-16 byte order mark).</summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[8192];
            var n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            if (n == 0) return true;
            if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return true;
            var control = 0;
            for (var i = 0; i < n; i++)
            {
                if (buf[i] == 0) return false;
                if (buf[i] < 8 || (buf[i] > 13 && buf[i] < 32 && buf[i] != 27)) control++;
            }
            return control <= n / 50; // a few stray control characters are fine; tiny files have room for none
        }
        catch { return false; }
    }

    public sealed record TextContent(string Text, bool Truncated, int Lines);

    /// <summary>The start of a text file: UTF-8 unless a byte order mark says otherwise.</summary>
    public static TextContent ReadText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
        var buf = new char[MaxTextChars];
        var n = r.ReadBlock(buf, 0, buf.Length);
        var text = new string(buf, 0, n);
        var lines = text.Length == 0 ? 0 : text.Count(c => c == '\n') + (text.EndsWith('\n') ? 0 : 1);
        return new TextContent(text, r.Peek() >= 0, lines);
    }

    /// <summary>What a folder holds: counts and its first entries, folders first, then by name.</summary>
    public sealed record FolderContent(int Folders, int Files, bool More, IReadOnlyList<(string Path, bool IsDir)> Entries, bool IsPhotos);

    public const int MaxFolderEntries = 200;

    /// <summary>
    /// Hidden and system entries are left out, as in the file list. It's a folder of photos when most of the first
    /// files are images; then <see cref="FolderContent.Entries"/> holds only the images.
    /// </summary>
    public static FolderContent ReadFolder(string path, CancellationToken ct)
    {
        int dirs = 0, files = 0;
        var more = false;
        var entries = new List<(string Path, bool IsDir)>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            var isDir = (e.Attributes & FileAttributes.Directory) != 0;
            if (isDir) dirs++; else files++;
            entries.Add((e.FullName, isDir));
            if (dirs + files >= 20_000) { more = true; break; } // a peek, not a count of a huge folder
        }
        var sorted = entries
            .OrderByDescending(e => e.IsDir)
            .ThenBy(e => System.IO.Path.GetFileName(e.Path), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var firstFiles = sorted.Where(e => !e.IsDir).Take(24).ToList();
        var photos = firstFiles.Count >= 2 && firstFiles.Count(e => IsImage(e.Path)) * 2 > firstFiles.Count;
        var shown = photos ? sorted.Where(e => !e.IsDir && IsImage(e.Path)) : sorted;
        return new FolderContent(dirs, files, more, shown.Take(MaxFolderEntries).ToList(), photos);
    }

    /// <summary>"12 files, 3 folders"</summary>
    public static string CountText(FolderContent c) =>
        $"{c.Files:N0}{(c.More ? "+" : "")} file{(c.Files == 1 ? "" : "s")}, {c.Folders:N0} folder{(c.Folders == 1 ? "" : "s")}";
}
