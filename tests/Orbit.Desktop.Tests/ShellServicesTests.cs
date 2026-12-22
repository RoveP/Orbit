using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services.Shell;

namespace Orbit.Desktop.Tests;

/// <summary>Thumbnails, system icons, cloud state and folders, and folder sizes.</summary>
public sealed class ShellServicesTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    /// <summary>Waits for a task on the UI thread, running UI jobs meanwhile (await would need the dispatcher to be pumped).</summary>
    private static T Wait<T>(Task<T> task, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.True(task.IsCompleted, "timed out");
        return task.GetAwaiter().GetResult();
    }

    /// <summary>A 200×120 PNG: a colour gradient whose right half is see-through.</summary>
    private string Png(string relative, int width = 200, int height = 120)
    {
        var path = _w.P(relative);
        using var bmp = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var row = new byte[fb.RowBytes];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    byte a = x < width / 2 ? (byte)255 : (byte)80;
                    row[x * 4] = (byte)(y * 255 / height * a / 255);     // B
                    row[x * 4 + 1] = (byte)(120 * a / 255);              // G
                    row[x * 4 + 2] = (byte)(x * 255 / width * a / 255);  // R
                    row[x * 4 + 3] = a;
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
            }
        }
        bmp.Save(path, new PngBitmapEncoderOptions());
        return path;
    }

    [AvaloniaFact]
    public void Thumbnail_of_a_png_is_the_picture_scaled_down_keeping_its_shape()
    {
        var png = Png("pics/gradient.png");
        var bmp = Wait(Thumbnails.GetThumbnailAsync(png, 100, CancellationToken.None));
        Assert.NotNull(bmp);
        // Rounded up to the 128 bucket, the long side fits and the shape stays 5:3.
        Assert.Equal(128, bmp.PixelSize.Width);
        Assert.InRange(bmp.PixelSize.Height, 76, 78);
    }

    [AvaloniaFact]
    public void Small_pictures_are_not_blown_up()
    {
        var png = Png("pics/tiny.png", 20, 10);
        var bmp = Wait(Thumbnails.GetThumbnailAsync(png, 256, CancellationToken.None));
        Assert.Equal(new PixelSize(20, 10), bmp!.PixelSize);
    }

    [AvaloniaFact]
    public void Thumbnail_of_a_folder_or_a_file_without_one_completes_and_icons_fill_in()
    {
        var folder = _w.Folder("Projects");
        var text = _w.File("notes.txt", "hello");
        // A folder has no thumbnail of its own on either system (null) or one of its contents: either way it completes.
        Wait(Thumbnails.GetThumbnailAsync(folder, 96, CancellationToken.None));
        Wait(Thumbnails.GetThumbnailAsync(text, 96, CancellationToken.None));
        if (OperatingSystem.IsWindows())
        {
            // Without a thumbnail the grid shows the type's big icon instead.
            var icon = Thumbnails.GetIcon(folder, true, 96);
            Assert.NotNull(icon);
            Assert.True(icon.PixelSize.Width is > 32 and <= 96);
        }
    }

    [AvaloniaFact]
    public void System_icons_for_files_and_folders()
    {
        var txt = _w.File("a.txt");
        var pdf = _w.File("b.pdf");
        var folder = _w.Folder("Sub");
        var icons = new[] { Thumbnails.GetIcon(txt, false, 32), Thumbnails.GetIcon(pdf, false, 32), Thumbnails.GetIcon(folder, true, 32) };
        if (!OperatingSystem.IsWindows()) return; // macOS: NSWorkspace, not run here (see the report)
        Assert.All(icons, i => Assert.NotNull(i));
        Assert.All(icons, i => Assert.True(i!.PixelSize.Width <= 32));
        // Remembered per type: another .txt gets the same bitmap without asking the system.
        Assert.Same(icons[0], Thumbnails.GetIcon(_w.File("other.txt"), false, 32));
        Assert.True(Thumbnails.TryGetCachedIcon(_w.P("never-made.txt"), false, 30, out var cached));
        Assert.Same(icons[0], cached);
        // The async variant finds it too.
        var async = Thumbnails.GetIconAsync(txt, false, 32);
        Assert.True(async.IsCompletedSuccessfully);
        Assert.Same(icons[0], async.Result);
    }

    [AvaloniaFact]
    public void A_cached_thumbnail_comes_back_at_once_until_the_file_changes()
    {
        var png = Png("pics/cache.png");
        var first = Wait(Thumbnails.GetThumbnailAsync(png, 64, CancellationToken.None));
        var sw = Stopwatch.StartNew();
        var again = Thumbnails.GetThumbnailAsync(png, 60, CancellationToken.None); // same 64 bucket
        sw.Stop();
        Assert.True(again.IsCompletedSuccessfully);
        Assert.Same(first, again.Result);
        Assert.True(sw.ElapsedMilliseconds < 50, $"{sw.ElapsedMilliseconds} ms");
        Assert.True(Thumbnails.TryGetCachedThumbnail(png, 64, out var cached));
        Assert.Same(first, cached);

        // Changing the file makes a new thumbnail.
        File.SetLastWriteTimeUtc(png, DateTime.UtcNow.AddMinutes(1));
        Assert.False(Thumbnails.TryGetCachedThumbnail(png, 64, out _));
    }

    [AvaloniaFact]
    public void Cancelled_requests_finish_as_cancelled_and_dont_block_the_rest()
    {
        var png = Png("pics/cancel.png");
        Assert.True(Thumbnails.GetThumbnailAsync(png, 48, new CancellationToken(true)).IsCanceled);

        // Many requests, then cancel: every one finishes (cancelled, or done if it had started), none hangs.
        using var cts = new CancellationTokenSource();
        var files = Enumerable.Range(0, 40).Select(i => Png($"pics/many{i}.png", 50 + i, 40)).ToList();
        var tasks = files.Select(f => Thumbnails.GetThumbnailAsync(f, 384, cts.Token)).ToList();
        cts.Cancel();
        Wait(Task.WhenAll(tasks).ContinueWith(_ => true));
        Assert.Contains(tasks, t => t.IsCanceled);
        Assert.All(tasks, t => Assert.True(t.IsCanceled || t.IsCompletedSuccessfully));

        // The queue still works afterwards.
        Assert.NotNull(Wait(Thumbnails.GetThumbnailAsync(files[0], 32, CancellationToken.None)));
    }

    [AvaloniaFact]
    public void Screenshot_of_thumbnails_and_icons()
    {
        var png = Png("pics/gradient.png");
        var items = new List<(string Label, Bitmap? Image)>
        {
            ("gradient.png", Wait(Thumbnails.GetThumbnailAsync(png, 96, CancellationToken.None))),
            ("notes.txt", Thumbnails.GetIcon(_w.File("notes.txt"), false, 48)),
            ("report.pdf", Thumbnails.GetIcon(_w.File("report.pdf"), false, 48)),
            ("budget.xlsx", Thumbnails.GetIcon(_w.File("budget.xlsx"), false, 48)),
            ("Projects", Thumbnails.GetIcon(_w.Folder("Projects"), true, 48)),
            ("C:\\ or /", Thumbnails.GetIcon(Path.GetPathRoot(_w.Root)!, true, 48)),
        };
        var panel = new WrapPanel { Margin = new Thickness(12) };
        foreach (var (label, image) in items)
            panel.Children.Add(new StackPanel
            {
                Width = 110, Margin = new Thickness(4), Spacing = 6,
                Children =
                {
                    new Border
                    {
                        Width = 100, Height = 100, Background = Brushes.LightGray,
                        Child = new Image { Source = image, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    },
                    new TextBlock { Text = label + (image == null ? " (none)" : ""), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 },
                },
            });
        var window = new Window { Width = 400, Height = 300, Content = panel, Background = Brushes.White };
        window.Show();
        var file = _w.Screenshot("shell-thumbnails-icons", window);
        window.Close();
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Cloud_state_of_ordinary_files_is_none()
    {
        var file = _w.File("plain.txt");
        Assert.Equal(CloudState.None, Cloud.GetState(file));
        Assert.Equal(CloudState.None, Cloud.GetState(_w.Root));
        var info = new FileInfo(file);
        var entry = new FileEntry(file, info.Name, false, info.Length, info.LastWriteTime, info.CreationTime, info.Attributes, default);
        Assert.Equal(CloudState.None, Cloud.GetState(entry));
        Assert.False(Cloud.IsOnlineOnly(file));
        Assert.Equal(CloudState.None, Cloud.GetState(_w.P("missing.txt")));
    }

    [Fact]
    public void Cloud_roots_are_found_without_throwing_and_exist()
    {
        Cloud.Reload();
        var roots = Cloud.Roots();
        Assert.All(roots, r => Assert.True(Directory.Exists(r.Path), r.Path));
        Assert.All(roots, r => Assert.False(string.IsNullOrWhiteSpace(r.Name)));
        foreach (var r in roots) Assert.True(Cloud.IsInRoot(Path.Combine(r.Path, "x")));
        // A file directly in a sync root is in the cloud section's states.
        Assert.All(roots, r => Assert.NotEqual(CloudState.None, Cloud.GetState(r.Path, FileAttributes.Directory)));
    }

    /// <summary>A tree with known sizes: A = 100 + 250 (in A/deep/er) + hidden 7, B = 0 (empty), C = 1000.</summary>
    private string SizeTree(string name)
    {
        _w.File($"{name}/top-level-file.bin", new string('x', 999)); // not a folder: not in the result
        _w.File($"{name}/A/one.bin", new string('a', 100));
        _w.File($"{name}/A/deep/er/two.bin", new string('b', 250));
        var hidden = _w.File($"{name}/A/.hidden", new string('h', 7));
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        _w.Folder($"{name}/B");
        _w.File($"{name}/C/three.bin", new string('c', 1000));
        return _w.P(name);
    }

    private static Dictionary<string, long> ByName(IReadOnlyDictionary<string, long> sizes) => sizes.ToDictionary(kv => Path.GetFileName(kv.Key), kv => kv.Value);

    [Fact]
    public async Task Folder_sizes_added_up_are_exact_and_reported_as_they_come()
    {
        var root = SizeTree("sizes");
        var reported = new List<(string Folder, long Size)>();
        var progress = new SyncProgress(reported);
        var sizes = await FolderSizes.GetSizesAsync(root, progress, TestContext.Current.CancellationToken, useEverything: false);
        Assert.Equal(new Dictionary<string, long> { ["A"] = 357, ["B"] = 0, ["C"] = 1000 }, ByName(sizes));
        Assert.Equal(3, reported.Count);
        Assert.Equal(357, FolderSizes.Cached(Path.Combine(root, "A")));
        FolderSizes.Forget(Path.Combine(root, "A", "one.bin"));
        Assert.Null(FolderSizes.Cached(Path.Combine(root, "A")));
        Assert.Equal(1000, FolderSizes.Cached(Path.Combine(root, "C")));
    }

    [Fact]
    public async Task Folder_sizes_with_everything_when_it_runs_are_exact_too()
    {
        // Everything indexes changes within moments: give it a little time for the files just written.
        var root = SizeTree("sizes-ev");
        Dictionary<string, long> byName = [];
        for (var i = 0; i < 20; i++)
        {
            byName = ByName(await FolderSizes.GetSizesAsync(root, null, TestContext.Current.CancellationToken));
            if (byName.GetValueOrDefault("A") == 357 && byName.GetValueOrDefault("C") == 1000) break;
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        Assert.Equal(new Dictionary<string, long> { ["A"] = 357, ["B"] = 0, ["C"] = 1000 }, byName);
    }

    [Fact]
    public async Task Folder_sizes_dont_follow_links()
    {
        var root = SizeTree("links");
        var target = _w.File("elsewhere/big.bin", new string('z', 5000));
        var elsewhere = Path.GetDirectoryName(target)!;
        foreach (var link in new[] { Path.Combine(root, "A", "link-to-elsewhere"), Path.Combine(root, "D-link") })
        {
            try { Directory.CreateSymbolicLink(link, elsewhere); }
            catch (Exception e) when (OperatingSystem.IsWindows() && e is UnauthorizedAccessException or IOException)
            {
                // Symlinks need Developer Mode or admin on Windows; junctions don't, and must not be followed either.
                using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, elsewhere])
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                p.WaitForExit();
                Assert.True(Directory.Exists(link), "couldn't make a junction");
            }
        }
        var sizes = await FolderSizes.GetSizesAsync(root, null, TestContext.Current.CancellationToken, useEverything: false);
        Assert.Equal(new Dictionary<string, long> { ["A"] = 357, ["B"] = 0, ["C"] = 1000 }, ByName(sizes));
    }

    [Fact]
    public async Task Folder_sizes_can_be_cancelled()
    {
        var root = SizeTree("cancel");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FolderSizes.GetSizesAsync(root, null, new CancellationToken(true), useEverything: false));
        Assert.Empty(await FolderSizes.GetSizesAsync(_w.P("does-not-exist"), null, TestContext.Current.CancellationToken, useEverything: false));
    }

    /// <summary>Reports on the spot (Progress&lt;T&gt; would post to a context the test doesn't pump).</summary>
    private sealed class SyncProgress(List<(string, long)> list) : IProgress<(string Folder, long Size)>
    {
        public void Report((string Folder, long Size) value) { lock (list) list.Add(value); }
    }
}
