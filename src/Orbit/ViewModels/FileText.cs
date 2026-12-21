using System.Collections.Concurrent;
using System.Text;

namespace Orbit.ViewModels;

/// <summary>
/// "Does this file's text contain X?" for content: in tag views, where the items aren't searched by Everything. Reads text
/// files as UTF-8 or UTF-16 (by their BOM), ignoring case, like Everything's content: does. Files over 10 MB and online-only
/// cloud files are skipped (never downloaded). Answers are cached until the file changes.
/// </summary>
public static class FileText
{
    private const long MaxSize = 10 * 1024 * 1024;
    private static readonly ConcurrentDictionary<(string Path, DateTime Modified, long Size, string Text), bool> Cache = new();

    public static bool Contains(string path, string text)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxSize || Services.Thumbnails.IsOnlineOnly(info.Attributes)) return false;
            var key = (path.ToLowerInvariant(), info.LastWriteTimeUtc, info.Length, text.ToLowerInvariant());
            if (Cache.TryGetValue(key, out var hit)) return hit;
            if (Cache.Count > 20_000) Cache.Clear();
            var bytes = File.ReadAllBytes(path);
            var encoding = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode
                : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? Encoding.BigEndianUnicode
                : Encoding.UTF8;
            var found = encoding.GetString(bytes).Contains(text, StringComparison.CurrentCultureIgnoreCase);
            Cache[key] = found;
            return found;
        }
        catch { return false; } // locked or unreadable: not a match
    }
}
