using Avalonia;
using Avalonia.Media.Imaging;

namespace Orbit.Desktop.Services.Shell;

/// <summary>
/// The system's thumbnails (photos, videos, PDFs, Office files…) and file-type icons, as Avalonia bitmaps.
/// Windows: IShellItemImageFactory on background STA threads. macOS: Quick Look (qlmanage) and NSWorkspace.
/// Pictures with transparency (PNG, GIF, WebP, BMP, ICO) are decoded here on both, so transparency survives.
/// Work runs on a few background threads, newest request first, so scrolling a big folder stays snappy and requests
/// for rows scrolled away can be cancelled before they start. Results are kept in memory (bounded, least recently used
/// go first). Online-only cloud files are never downloaded to make a thumbnail.
/// </summary>
public static class Thumbnails
{
    /// <summary>Sizes images are made at: a request is rounded up to one, so near sizes share cache entries.</summary>
    private static readonly int[] Buckets = [16, 24, 32, 48, 64, 96, 128, 192, 256, 384, 512, 768, 1024];

    private static readonly HashSet<string> DecodableImages = new(StringComparer.OrdinalIgnoreCase) { ".png", ".gif", ".webp", ".bmp", ".ico" };

    // Files whose icon is their own, not their type's.
    private static readonly HashSet<string> OwnIconWindows = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".ico", ".lnk", ".url", ".msc", ".cpl", ".scr", ".appref-ms" };
    private static readonly HashSet<string> OwnIconMac = new(StringComparer.OrdinalIgnoreCase)
        { ".app", ".icns", ".prefpane", ".webloc", ".alias" };

    private static readonly BitmapCache ThumbCache = new(maxBytes: 160L << 20, maxEntries: 4000);
    private static readonly BitmapCache IconCache = new(maxBytes: 48L << 20, maxEntries: 2000);

    // Thumbnails: 4 threads, newest first. Icons: their own thread, so a type's icon never waits behind thumbnails.
    private static readonly WorkQueue ThumbQueue = new("Thumbnails", threads: 4);
    private static readonly WorkQueue IconQueue = new("Icons", threads: 1);

    /// <summary>The size images are actually made at for a requested size.</summary>
    public static int Bucket(int size) => Buckets.FirstOrDefault(b => b >= size, Buckets[^1]);

    /// <summary>
    /// The system's thumbnail of a file, at most about <paramref name="size"/> px (the bucket above it), or null when it
    /// has none (then show <see cref="GetIcon"/>). Completes at once from the cache; cancelled when <paramref name="ct"/>
    /// is, if work hasn't started.
    /// </summary>
    public static Task<Bitmap?> GetThumbnailAsync(string path, int size, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        var bucket = Bucket(size);
        var key = ThumbKey(path, bucket);
        if (ThumbCache.TryGet(key, out var hit)) return Task.FromResult(hit);
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return Task.FromResult<Bitmap?>(null);
        return ThumbQueue.Run(token =>
        {
            if (ThumbCache.TryGet(key, out var again)) return again; // asked twice while queued
            var bmp = LoadThumbnail(path, bucket, token);
            ThumbCache.Add(key, bmp);
            return bmp;
        }, ct);
    }

    /// <summary>A thumbnail already in memory, without loading: for showing a recycled row at once.</summary>
    public static bool TryGetCachedThumbnail(string path, int size, out Bitmap? bitmap) => ThumbCache.TryGet(ThumbKey(path, Bucket(size)), out bitmap);

    /// <summary>
    /// The system's icon for a file or folder at about <paramref name="size"/> px, or null. Remembered per file type
    /// (per file for programs, shortcuts, drives and special folders). Loads on the spot when it isn't remembered yet,
    /// waiting for it: fine for a type's icon, but in long lists prefer <see cref="GetIconAsync"/>.
    /// </summary>
    public static Bitmap? GetIcon(string path, bool isDirectory, int size)
    {
        var bucket = Bucket(size);
        var key = IconKey(path, isDirectory, bucket);
        if (IconCache.TryGet(key, out var hit)) return hit;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return null;
        return IconQueue.Run(_ => LoadIconAndCache(path, bucket, key), default).GetAwaiter().GetResult();
    }

    /// <summary>The icon as <see cref="GetIcon"/> gives it, loaded in the background. Completes at once when remembered.</summary>
    public static Task<Bitmap?> GetIconAsync(string path, bool isDirectory, int size, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        var bucket = Bucket(size);
        var key = IconKey(path, isDirectory, bucket);
        if (IconCache.TryGet(key, out var hit)) return Task.FromResult(hit);
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return Task.FromResult<Bitmap?>(null);
        return IconQueue.Run(_ => IconCache.TryGet(key, out var again) ? again : LoadIconAndCache(path, bucket, key), ct);
    }

    /// <summary>An icon already in memory, without loading.</summary>
    public static bool TryGetCachedIcon(string path, bool isDirectory, int size, out Bitmap? bitmap) =>
        IconCache.TryGet(IconKey(path, isDirectory, Bucket(size)), out bitmap);

    /// <summary>Forgets every remembered thumbnail and icon (e.g. after the icon theme changed).</summary>
    public static void Clear()
    {
        ThumbCache.Clear();
        IconCache.Clear();
    }

    // ---------- loading ----------

    private static Bitmap? LoadThumbnail(string path, int size, CancellationToken ct)
    {
        if (Cloud.IsOnlineOnly(path))
            // Windows may still have one from when the file was on this PC; macOS: nothing without downloading.
            return OperatingSystem.IsWindows() ? WindowsShellImages.Get(path, size, WindowsShellImages.Kind.CachedThumbnail) : null;
        if (DecodableImages.Contains(Path.GetExtension(path)))
        {
            try
            {
                if (DecodeImage(path, size) is { } img) return img;
            }
            catch { /* not really that format, or damaged: let the system try */ }
        }
        if (OperatingSystem.IsWindows()) return WindowsShellImages.Get(path, size, WindowsShellImages.Kind.Thumbnail);
        if (OperatingSystem.IsMacOS()) return MacShellImages.QuickLookThumbnail(path, size, ct);
        return null;
    }

    private static Bitmap? LoadIconAndCache(string path, int size, string key)
    {
        Bitmap? icon = null;
        if (OperatingSystem.IsWindows()) icon = WindowsShellImages.Get(path, size, WindowsShellImages.Kind.Icon);
        else if (OperatingSystem.IsMacOS()) icon = MacShellImages.Icon(path, size);
        // Failures aren't remembered: a path that didn't exist (yet) must not leave its whole type iconless.
        if (icon != null) IconCache.Add(key, icon);
        return icon;
    }

    private static Bitmap? DecodeImage(string path, int size)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > 200_000_000) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Small files: decode whole, so small pictures aren't blown up. Big ones: let the decoder shrink while decoding.
        if (info.Length < 2_000_000) return FitWithin(new Bitmap(fs), size);
        var bmp = Bitmap.DecodeToWidth(fs, size, BitmapInterpolationMode.HighQuality);
        if (bmp.PixelSize.Height <= size) return bmp;
        bmp.Dispose();
        fs.Position = 0;
        return Bitmap.DecodeToHeight(fs, size, BitmapInterpolationMode.HighQuality);
    }

    /// <summary>The bitmap, scaled down (keeping its shape) when it is bigger than <paramref name="max"/> either way.</summary>
    internal static Bitmap FitWithin(Bitmap bmp, int max)
    {
        var (w, h) = (bmp.PixelSize.Width, bmp.PixelSize.Height);
        if (w <= max && h <= max) return bmp;
        var scale = (double)max / Math.Max(w, h);
        var scaled = bmp.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale))),
            BitmapInterpolationMode.HighQuality);
        bmp.Dispose();
        return scaled;
    }

    // ---------- cache keys ----------

    private static string ThumbKey(string path, int size)
    {
        long stamp = 0;
        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { /* missing: key still works */ }
        return $"{path}|{stamp}|{size}";
    }

    private static string IconKey(string path, bool isDirectory, int size)
    {
        var ext = Path.GetExtension(path.AsSpan().TrimEnd(['\\', '/'])).ToString();
        var own = OperatingSystem.IsMacOS() ? OwnIconMac : OwnIconWindows;
        string kind;
        if (own.Contains(ext) || (isDirectory && HasOwnFolderIcon(path))) kind = "path:" + path;
        else if (isDirectory) kind = "<folder>";
        else kind = ext.Length == 0 ? "<noext>" : ext.ToLowerInvariant();
        return $"{kind}|{size}";
    }

    private static HashSet<string>? _specialFolders;

    /// <summary>Drives and volumes, the user's special folders, and (Windows) folders customised with a desktop.ini.</summary>
    private static bool HasOwnFolderIcon(string path)
    {
        var trimmed = path.Length > 1 ? path.TrimEnd('\\', '/') : path;
        if (Path.GetPathRoot(path) is { } root && root.TrimEnd('\\', '/').Equals(trimmed, StringComparison.OrdinalIgnoreCase)) return true;
        if (OperatingSystem.IsMacOS() && trimmed.StartsWith("/Volumes/", StringComparison.Ordinal) && trimmed.Count(c => c == '/') == 2) return true;
        _specialFolders ??= SpecialFolders();
        if (_specialFolders.Contains(trimmed)) return true;
        if (!OperatingSystem.IsWindows()) return false;
        // Explorer only reads desktop.ini in folders marked read-only or system.
        try { return (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.System)) != 0; }
        catch { return false; }
    }

    private static HashSet<string> SpecialFolders()
    {
        var set = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
                 })
            if (Environment.GetFolderPath(f) is { Length: > 0 } p) set.Add(p.TrimEnd('\\', '/'));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var name in new[] { "Downloads", "Movies", "Public", "Library", "Applications", "Favorites", "Links", "Contacts", "Saved Games", "Searches" })
            set.Add(Path.Combine(home, name));
        if (OperatingSystem.IsMacOS())
            foreach (var p in new[] { "/Applications", "/System", "/Library", "/Users" }) set.Add(p);
        return set;
    }

    // ---------- plumbing ----------

    /// <summary>
    /// A few background threads (STA on Windows, as the shell's COM objects want) taking the newest job first.
    /// Jobs cancelled before they start are skipped.
    /// </summary>
    private sealed class WorkQueue
    {
        private sealed class Job(Func<CancellationToken, Bitmap?> work, CancellationToken ct)
        {
            public readonly Func<CancellationToken, Bitmap?> Work = work;
            public readonly CancellationToken Ct = ct;
            public readonly TaskCompletionSource<Bitmap?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public CancellationTokenRegistration Registration;
        }

        private readonly LinkedList<Job> _pending = new();
        private readonly SemaphoreSlim _signal = new(0);

        public WorkQueue(string name, int threads)
        {
            for (var i = 0; i < threads; i++)
            {
                var t = new Thread(Worker) { IsBackground = true, Name = $"{name} {i}", Priority = ThreadPriority.BelowNormal };
                if (OperatingSystem.IsWindows()) t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }

        public Task<Bitmap?> Run(Func<CancellationToken, Bitmap?> work, CancellationToken ct)
        {
            var job = new Job(work, ct);
            if (ct.CanBeCanceled) job.Registration = ct.Register(() => job.Tcs.TrySetCanceled(ct));
            lock (_pending) _pending.AddLast(job);
            _signal.Release();
            return job.Tcs.Task;
        }

        private void Worker()
        {
            while (true)
            {
                _signal.Wait();
                Job? job;
                lock (_pending)
                {
                    job = _pending.Last?.Value;
                    if (job != null) _pending.RemoveLast();
                }
                if (job == null || job.Tcs.Task.IsCompleted) { job?.Registration.Dispose(); continue; }
                try { job.Tcs.TrySetResult(job.Work(job.Ct)); }
                catch (OperationCanceledException) { job.Tcs.TrySetCanceled(job.Ct); }
                catch { job.Tcs.TrySetResult(null); }
                finally { job.Registration.Dispose(); }
            }
        }
    }

    /// <summary>Least-recently-used bitmaps, bounded by pixel memory and by count. Null results are remembered too.</summary>
    private sealed class BitmapCache(long maxBytes, int maxEntries)
    {
        private readonly Dictionary<string, LinkedListNode<(string Key, Bitmap? Bitmap, long Bytes)>> _map = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<(string Key, Bitmap? Bitmap, long Bytes)> _order = new();
        private long _bytes;

        public bool TryGet(string key, out Bitmap? bitmap)
        {
            lock (_map)
            {
                if (!_map.TryGetValue(key, out var node)) { bitmap = null; return false; }
                _order.Remove(node);
                _order.AddLast(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }

        public void Add(string key, Bitmap? bitmap)
        {
            var bytes = bitmap == null ? 64 : (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
            lock (_map)
            {
                if (_map.Remove(key, out var old)) { _order.Remove(old); _bytes -= old.Value.Bytes; }
                _map[key] = _order.AddLast((key, bitmap, bytes));
                _bytes += bytes;
                // Evicted bitmaps aren't disposed: a row may still show one. The GC frees them once nothing does.
                while (_order.Count > 1 && (_bytes > maxBytes || _order.Count > maxEntries))
                {
                    var first = _order.First!;
                    _order.RemoveFirst();
                    _map.Remove(first.Value.Key);
                    _bytes -= first.Value.Bytes;
                }
            }
        }

        public void Clear()
        {
            lock (_map) { _map.Clear(); _order.Clear(); _bytes = 0; }
        }
    }
}
