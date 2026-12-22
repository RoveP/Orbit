using System.Collections.Concurrent;
using System.Text;

namespace Orbit.Core;

/// <summary>
/// "Does this file's text contain X?", for content: where no search index answers it. Reads files as UTF-8 or UTF-16 (by their
/// BOM), ignoring case. Files over 10 MB and online-only cloud files are skipped (never downloaded). Answers are cached until
/// the file changes.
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
            if (!info.Exists || info.Length > MaxSize || IsOnlineOnly(path, info.Attributes)) return false;
            var key = (path, info.LastWriteTimeUtc, info.Length, text.ToLowerInvariant());
            if (Cache.TryGetValue(key, out var hit)) return hit;
            if (Cache.Count > 20_000) Cache.Clear();
            var bytes = File.ReadAllBytes(path);
            var encoding = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode
                : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? Encoding.BigEndianUnicode
                : Encoding.UTF8;
            var found = encoding.GetString(bytes).Contains(text, StringComparison.OrdinalIgnoreCase);
            Cache[key] = found;
            return found;
        }
        catch { return false; } // locked or unreadable: not a match
    }

    /// <summary>A quick look at the start of the file: text, or something binary?</summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[8192];
            var n = fs.Read(buf, 0, buf.Length);
            if (n >= 2 && (buf[0] == 0xFF && buf[1] == 0xFE || buf[0] == 0xFE && buf[1] == 0xFF)) return true; // UTF-16 BOM
            var control = 0;
            for (var i = 0; i < n; i++)
            {
                if (buf[i] == 0) return false;
                if (buf[i] < 32 && buf[i] is not (9 or 10 or 12 or 13 or 27)) control++;
            }
            return control <= n / 100;
        }
        catch { return false; }
    }

    /// <summary>A cloud file whose content isn't on this computer: opening it would download it.</summary>
    public static bool IsOnlineOnly(string path, FileAttributes a)
    {
        const int recallOnOpen = 0x40000, recallOnDataAccess = 0x400000;
        return (a & FileAttributes.Offline) != 0 || OperatingSystem.IsWindows() && ((int)a & (recallOnOpen | recallOnDataAccess)) != 0
            || NativeUnix.IsDataless(path);
    }
}
