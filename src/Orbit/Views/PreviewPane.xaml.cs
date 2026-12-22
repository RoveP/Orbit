using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>Shows the selected item: a folder's photos or contents, images, video and audio, PDFs, code and text with highlighting, or Windows' thumbnail.</summary>
public partial class PreviewPane : UserControl
{
    private CancellationTokenSource? _cts;
    private ItemViewModel? _item;
    private Windows.Data.Pdf.PdfDocument? _pdf;
    private uint _pdfRendered;
    private bool _pdfRendering;
    private readonly DispatcherTimer _mediaTimer;
    private bool _mediaPlaying;
    private bool _seekingFromTimer;

    public event Action? CloseRequested;

    /// <summary>Gives a real file for items that aren't on disk as-is (inside an archive: extracted to a temp folder).</summary>
    public Func<ItemViewModel, Task<string?>>? ResolvePath { get; set; }

    public PreviewPane()
    {
        InitializeComponent();
        _mediaTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateMediaTime(), Dispatcher);
        _mediaTimer.Stop();
        Code.TextArea.SelectionCornerRadius = 2;
        Code.Options.EnableHyperlinks = false;
        Code.Options.EnableEmailHyperlinks = false;
    }

    // ---------- file kinds ----------

    private static readonly HashSet<string> ImageExt = Set(".jpg .jpeg .jfif .png .gif .bmp .tif .tiff .ico .webp .heic .heif .avif .jxr .wdp .dds");
    private static readonly HashSet<string> VideoExt = Set(".mp4 .m4v .mov .wmv .avi .mkv .webm .mpg .mpeg .3gp .mts .m2ts .ts");
    private static readonly HashSet<string> AudioExt = Set(".mp3 .wav .wma .m4a .aac .flac .ogg .opus .mid .midi");
    private static readonly HashSet<string> TextExt = Set(
        ".txt .log .md .markdown .csv .tsv .json .jsonc .xml .xaml .config .csproj .props .targets .sln .slnx .resx .svg .yml .yaml .toml .ini .cfg .conf .env .editorconfig .gitignore .gitattributes " +
        ".cs .vb .fs .fsx .c .h .cpp .cc .hpp .cxx .java .kt .kts .go .rs .swift .py .rb .php .pl .lua .r .dart .scala .groovy .gradle " +
        ".js .mjs .cjs .ts .tsx .jsx .vue .svelte .html .htm .css .scss .sass .less " +
        ".ps1 .psm1 .psd1 .sh .bash .zsh .bat .cmd .sql .graphql .proto .tf .bicep .dockerfile .reg .patch .diff .tex .razor .cshtml");

    private static HashSet<string> Set(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    // ---------- showing a selection ----------

    // ---------- following changes ----------

    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reloadTimer;
    private (double Code, double Markdown)? _keepScroll;

    /// <summary>
    /// Watches what's shown: when the file is saved (or a folder's contents change), the preview reloads in place, at the
    /// same scroll position. Editors that save by writing a temp file and renaming it over the original count too.
    /// Video and audio aren't reloaded, which would stop them playing.
    /// </summary>
    private void Watch(string? path, bool isDir)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (path == null) return;
        try
        {
            var w = isDir
                ? new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName }
                : new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
            FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(QueueReload);
            w.Changed += changed; w.Created += changed; w.Deleted += changed;
            w.Renamed += (_, _) => Dispatcher.BeginInvoke(QueueReload);
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { /* can't watch it (a network drive, an archive): it just doesn't follow changes */ }
    }

    private void QueueReload()
    {
        _reloadTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => Reload(), Dispatcher);
        _reloadTimer.Stop();
        _reloadTimer.Start();
    }

    private void Reload()
    {
        _reloadTimer?.Stop();
        if (_item is not { } item || !IsVisible) return;
        if (CodePanel.Visibility == Visibility.Visible || MarkdownPanel.Visibility == Visibility.Visible)
            _keepScroll = (Code.VerticalOffset, ScrollerOf(MarkdownPanel)?.VerticalOffset ?? 0);
        Show([item]);
    }

    private static ScrollViewer? ScrollerOf(DependencyObject o)
    {
        if (o is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            if (ScrollerOf(VisualTreeHelper.GetChild(o, i)) is { } found) return found;
        return null;
    }

    public async void Show(IReadOnlyList<ItemViewModel> selection)
    {
        _cts?.Cancel();
        Watch(null, false);
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        Reset();

        if (selection.Count == 0) { Message("\uE8FF", "Select a file to preview it."); return; }
        if (selection.Count > 1) { ShowMany(selection); return; }

        var item = _item = selection[0];
        ShowDetails(item);
        if (item.IsMissing) { Message("\uE7BA", "This item can't be found. It may have been deleted, or it's on a drive that isn't connected."); return; }
        OpenButton.Visibility = Visibility.Visible;

        var path = item.FullPath;
        if (!item.IsDirectory && ResolvePath != null && !File.Exists(path))
        {
            Busy.Visibility = Visibility.Visible;
            try { path = await ResolvePath(item) ?? path; } catch { }
            if (ct.IsCancellationRequested) return;
        }
        var ext = Path.GetExtension(path);
        if (!VideoExt.Contains(ext) && !AudioExt.Contains(ext) && (item.IsDirectory ? Directory.Exists(path) : File.Exists(path))) Watch(path, item.IsDirectory);
        try
        {
            if (item.IsDirectory) await ShowFolder(path, ct);
            else if (ImageExt.Contains(ext)) await ShowImage(path, ct);
            else if (VideoExt.Contains(ext) || AudioExt.Contains(ext)) ShowMedia(path, AudioExt.Contains(ext));
            else if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) await ShowPdf(path, ct);
            else if (TextExt.Contains(ext) || (item.Size < 1_000_000 && await Task.Run(() => LooksLikeText(path), ct))) await ShowText(path, ext, ct);
            else await ShowThumbnail(path, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            Reset(keepDetails: true);
            Message("\uE7BA", "Can't preview this file.\n" + ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested) Busy.Visibility = Visibility.Collapsed;
            _keepScroll = null; // only for the text it was taken from
        }
    }

    private void Reset(bool keepDetails = false)
    {
        _item = keepDetails ? _item : null;
        MessagePanel.Visibility = Visibility.Collapsed;
        ImageView.Visibility = Visibility.Collapsed;
        ImageView.Source = null;
        PdfScroll.Visibility = Visibility.Collapsed;
        PdfPages.Children.Clear();
        FolderScroll.Visibility = Visibility.Collapsed;
        PhotoGrid.Children.Clear();
        FolderList.Children.Clear();
        _pdf = null;
        _pdfRendered = 0;
        StopMedia();
        MediaPanel.Visibility = Visibility.Collapsed;
        CodePanel.Visibility = Visibility.Collapsed;
        Code.Document.Text = "";
        MarkdownPanel.Visibility = Visibility.Collapsed;
        MarkdownPanel.Document = null;
        SourceToggle.Visibility = Visibility.Collapsed;
        Busy.Visibility = Visibility.Collapsed;
        OpenButton.Visibility = Visibility.Collapsed;
        if (!keepDetails) DetailsPanel.Visibility = Visibility.Collapsed;
    }

    private void Message(string glyph, string text)
    {
        MessageGlyph.Text = glyph;
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }

    /// <summary>Called when the item's tags or file change while it's shown.</summary>
    public void RefreshDetails()
    {
        if (_item != null && DetailsPanel.Visibility == Visibility.Visible) ShowDetails(_item, keepExtra: true);
    }

    // ---------- details ----------

    private readonly List<(string, string)> _extraFacts = [];

    private void ShowDetails(ItemViewModel item, bool keepExtra = false)
    {
        if (!keepExtra) _extraFacts.Clear();
        NameText.Text = item.Name;
        TagChips.ItemsSource = item.Tags;
        TagChips.Visibility = item.Tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var facts = new List<(string, string)> { ("Type", item.TypeName) };
        if (!item.IsDirectory && item.Size >= 0) facts.Add(("Size", $"{ItemViewModel.FormatSize(item.Size)}  ({item.Size:N0} bytes)"));
        facts.AddRange(_extraFacts);
        if (item.Modified != DateTime.MinValue) facts.Add(("Modified", item.Modified.ToString("f")));
        if (item.Entry.Created != DateTime.MinValue) facts.Add(("Created", item.Entry.Created.ToString("f")));
        facts.Add(("Location", item.Location));
        SetFacts(facts);
        DetailsPanel.Visibility = Visibility.Visible;
    }

    private void AddFact(string label, string value)
    {
        _extraFacts.Add((label, value));
        if (_item != null) ShowDetails(_item, keepExtra: true);
    }

    private void SetFacts(IEnumerable<(string Label, string Value)> facts)
    {
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        Facts.ColumnDefinitions.Clear();
        Facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Facts.ColumnDefinitions.Add(new ColumnDefinition());
        var row = 0;
        foreach (var (label, value) in facts)
        {
            Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 3, 14, 0), Foreground = (Brush)FindResource("TextFillColorSecondaryBrush") };
            var v = new TextBlock { Text = value, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            Facts.Children.Add(l); Facts.Children.Add(v);
            row++;
        }
    }

    private void ShowMany(IReadOnlyList<ItemViewModel> sel)
    {
        Message("\uE8B3", $"{sel.Count:N0} items selected");
        NameText.Text = $"{sel.Count:N0} items";
        var tags = Services.TagSort.Sorted(sel.SelectMany(i => i.Tags).GroupBy(t => t.Id).Select(g => g.First()), t => t.Id, t => t.Name).ToList();
        TagChips.ItemsSource = tags;
        TagChips.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var files = sel.Where(i => !i.IsDirectory).ToList();
        var facts = new List<(string, string)>();
        var dirs = sel.Count - files.Count;
        facts.Add(("Contains", $"{files.Count:N0} file{(files.Count == 1 ? "" : "s")}, {dirs:N0} folder{(dirs == 1 ? "" : "s")}"));
        if (files.Count > 0) facts.Add(("Size", ItemViewModel.FormatSize(files.Where(f => f.Size > 0).Sum(f => f.Size)) + " (files only)"));
        var locations = sel.Select(i => i.Location).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        facts.Add(("Location", locations == 1 ? sel[0].Location : $"{locations:N0} different folders"));
        SetFacts(facts);
        DetailsPanel.Visibility = Visibility.Visible;
    }

    // ---------- folders and thumbnails ----------

    private const int MaxPhotos = 30, MaxListed = 40;

    /// <summary>What a folder holds: counts, its first photos, and its first entries (folders first, then by name).</summary>
    private sealed record FolderPeek(int Dirs, int Files, bool More, List<string> Photos, int PhotoCount, List<(string Path, bool IsDir)> Entries);

    private async Task ShowFolder(string path, CancellationToken ct)
    {
        Busy.Visibility = Visibility.Visible;
        var peek = await Task.Run(() => PeekFolder(path, ct), ct);
        if (ct.IsCancellationRequested) return;
        AddFact("Contains", $"{peek.Files:N0}{(peek.More ? "+" : "")} file{(peek.Files == 1 ? "" : "s")}, {peek.Dirs:N0} folder{(peek.Dirs == 1 ? "" : "s")}");
        if (peek.Entries.Count == 0) { await ShowThumbnail(path, ct); if (!ct.IsCancellationRequested) Message("\uE8B7", "This folder is empty."); return; }

        PhotoGrid.Children.Clear();
        FolderList.Children.Clear();
        FolderScroll.ScrollToTop();
        FolderScroll.Visibility = Visibility.Visible;
        UpdatePhotoColumns();
        if (peek.Photos.Count > 0)
        {
            // Photos first: tiles are added straight away and fill in as their thumbnails load.
            var tiles = peek.Photos.Select(p => (Path: p, Image: AddPhotoTile(p))).ToList();
            var left = peek.PhotoCount - peek.Photos.Count;
            PhotoMore.Text = left > 0 ? $"+ {left:N0} more photo{(left == 1 ? "" : "s")}" : "";
            PhotoMore.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (p, img) in tiles)
            {
                var bmp = await Thumbnails.GetAsync(p, 256, ct: ct);
                if (ct.IsCancellationRequested) return;
                img.Source = bmp;
            }
        }
        else
        {
            PhotoMore.Visibility = Visibility.Collapsed;
            var rows = peek.Entries.Select(e => (e.Path, Icon: AddFolderRow(e.Path, e.IsDir))).ToList();
            var left = peek.Dirs + peek.Files - peek.Entries.Count;
            if (left > 0)
                FolderList.Children.Add(new TextBlock
                {
                    Text = $"+ {left:N0}{(peek.More ? "+" : "")} more", Margin = new Thickness(6, 6, 0, 2), FontSize = 12,
                    Foreground = (Brush)FindResource("TextFillColorSecondaryBrush"),
                });
            foreach (var (p, icon) in rows)
            {
                var bmp = await Thumbnails.GetAsync(p, 32, iconOnly: true, ct: ct);
                if (ct.IsCancellationRequested) return;
                icon.Source = bmp;
            }
        }
    }

    private static FolderPeek PeekFolder(string path, CancellationToken ct)
    {
        int d = 0, f = 0, photoCount = 0;
        var photos = new List<string>();
        var entries = new List<(string, bool)>();
        var more = false;
        try
        {
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if ((e.Attributes & FileAttributes.Hidden) != 0 && !App.Settings.ShowHidden) continue;
                var isDir = (e.Attributes & FileAttributes.Directory) != 0;
                if (isDir) d++; else f++;
                entries.Add((e.FullName, isDir));
                if (!isDir && ImageExt.Contains(e.Extension) && !Thumbnails.IsOnlineOnly(e.Attributes)) // never download cloud files for a peek
                {
                    photoCount++;
                    photos.Add(e.FullName);
                }
                if (d + f >= 100_000 || ct.IsCancellationRequested) { more = true; break; }
            }
        }
        catch { }
        var byName = NaturalComparer.Instance; // same order as the file list
        return new FolderPeek(d, f, more,
            photos.OrderBy(p => Path.GetFileName(p), byName).Take(MaxPhotos).ToList(), photoCount,
            entries.OrderByDescending(e => e.Item2).ThenBy(e => Path.GetFileName(e.Item1), byName).Take(MaxListed).ToList());
    }

    private Image AddPhotoTile(string path)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var tile = new Border
        {
            Margin = new Thickness(2), CornerRadius = new CornerRadius(4), ClipToBounds = true, Cursor = Cursors.Hand,
            Background = (Brush)FindResource("SubtleFillColorSecondaryBrush"),
            ToolTip = Path.GetFileName(path) + "\nDouble-click to open",
            Child = img,
        };
        tile.SizeChanged += (_, e) => tile.Height = e.NewSize.Width; // square tiles
        tile.Clip = null;
        tile.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) OpenPath(path); };
        PhotoGrid.Children.Add(tile);
        return img;
    }

    private Image AddFolderRow(string path, bool isDir)
    {
        var icon = new Image { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var row = new DockPanel { Margin = new Thickness(4, 2, 4, 2), Background = Brushes.Transparent, ToolTip = "Double-click to open" };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = isDir ? FontWeights.SemiBold : FontWeights.Normal,
        });
        row.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) OpenPath(path); };
        FolderList.Children.Add(row);
        return icon;
    }

    private void OpenPath(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "Open"); }
    }

    private void FolderScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePhotoColumns();

    /// <summary>About 110 px per photo, at least two across.</summary>
    private void UpdatePhotoColumns() => PhotoGrid.Columns = Math.Max(2, (int)(Math.Max(FolderScroll.ActualWidth - 4, 0) / 110));

    private async Task ShowThumbnail(string path, CancellationToken ct)
    {
        Busy.Visibility = Visibility.Visible;
        var bmp = await Thumbnails.GetAsync(path, 512, ct: ct);
        if (ct.IsCancellationRequested) return;
        if (bmp == null) { Message("\uE7C3", "No preview for this type of file."); return; }
        ImageView.StretchDirection = StretchDirection.Both;
        ImageView.MaxWidth = ImageView.MaxHeight = Math.Max(bmp.PixelWidth, 256);
        ImageView.Source = bmp;
        ImageView.Visibility = Visibility.Visible;
    }

    // ---------- images ----------

    private async Task ShowImage(string path, CancellationToken ct)
    {
        Busy.Visibility = Visibility.Visible;
        var target = (int)Math.Clamp(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.5, 600, 2400);
        var result = await Task.Run(() => LoadImage(path, target), ct);
        if (ct.IsCancellationRequested) return;
        if (result == null) { await ShowThumbnail(path, ct); return; }
        var (img, w, h) = result.Value;
        ImageView.StretchDirection = StretchDirection.DownOnly;
        ImageView.MaxWidth = ImageView.MaxHeight = double.PositiveInfinity;
        ImageView.Source = img;
        ImageView.Visibility = Visibility.Visible;
        AddFact("Dimensions", $"{w:N0} × {h:N0}");
    }

    /// <summary>Decodes at most ~<paramref name="max"/> pixels wide, honours the camera's rotation, never locks the file.</summary>
    private static (BitmapSource, int, int)? LoadImage(string path, int max)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            var rotate = 0;
            try
            {
                if (frame.Metadata is BitmapMetadata md && md.ContainsQuery("System.Photo.Orientation") && md.GetQuery("System.Photo.Orientation") is ushort o)
                    rotate = o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
            }
            catch { /* no metadata */ }

            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = new MemoryStream(bytes);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (Math.Max(w, h) > max) { if (w >= h) bi.DecodePixelWidth = max; else bi.DecodePixelHeight = max; }
            bi.EndInit();
            bi.Freeze();
            BitmapSource result = bi;
            if (rotate != 0)
            {
                var tb = new TransformedBitmap(bi, new RotateTransform(rotate));
                tb.Freeze();
                result = tb;
                if (rotate != 180) (w, h) = (h, w);
            }
            return (result, w, h);
        }
        catch { return null; }
    }

    // ---------- PDF ----------

    private async Task ShowPdf(string path, CancellationToken ct)
    {
        Busy.Visibility = Visibility.Visible;
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        if (ct.IsCancellationRequested) return;
        _pdf = doc;
        AddFact("Pages", doc.PageCount.ToString("N0"));
        PdfScroll.Visibility = Visibility.Visible;
        PdfScroll.ScrollToTop();
        await RenderMorePdfPages(3, ct);
    }

    private async Task RenderMorePdfPages(uint count, CancellationToken ct)
    {
        if (_pdf == null || _pdfRendering) return;
        _pdfRendering = true;
        var doc = _pdf;
        try
        {
            var width = (uint)Math.Clamp(PdfScroll.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.5, 500, 2000);
            var end = Math.Min(doc.PageCount, _pdfRendered + count);
            for (var i = _pdfRendered; i < end; i++)
            {
                using var page = doc.GetPage(i);
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = width,
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                });
                if (ct.IsCancellationRequested || _pdf != doc) return;
                stream.Seek(0);
                var ms = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(ms, ct);
                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.StreamSource = ms;
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();
                bi.Freeze();
                PdfPages.Children.Add(new Border
                {
                    Margin = new Thickness(0, 0, 0, 10),
                    CornerRadius = new CornerRadius(3),
                    ClipToBounds = true,
                    BorderThickness = new Thickness(1),
                    BorderBrush = (Brush)FindResource("CardStrokeColorDefaultBrush"),
                    Child = new Image { Source = bi, Stretch = Stretch.Uniform },
                });
                _pdfRendered = i + 1;
            }
            Busy.Visibility = Visibility.Collapsed;
        }
        finally { _pdfRendering = false; }
    }

    private async void PdfScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_pdf == null || _pdfRendered >= _pdf.PageCount || _cts == null) return;
        if (PdfScroll.VerticalOffset + PdfScroll.ViewportHeight * 2 >= PdfScroll.ExtentHeight)
        {
            try { await RenderMorePdfPages(3, _cts.Token); } catch { }
        }
    }

    // ---------- video and audio ----------

    private void ShowMedia(string path, bool audio)
    {
        MediaPanel.Visibility = Visibility.Visible;
        AudioGlyph.Visibility = audio ? Visibility.Visible : Visibility.Collapsed;
        Media.Volume = 0;
        Media.Source = new Uri(path);
        Media.Play(); // opens the file; paused again on MediaOpened so the first frame shows
        _mediaPlaying = false;
        PlayButton.Content = "\uE768";
    }

    private void Media_Opened(object sender, RoutedEventArgs e)
    {
        if (!_mediaPlaying) { Media.Pause(); Media.Position = TimeSpan.Zero; }
        if (Media.NaturalDuration.HasTimeSpan)
        {
            MediaSeek.Maximum = Media.NaturalDuration.TimeSpan.TotalSeconds;
            AddFact("Length", FormatTime(Media.NaturalDuration.TimeSpan));
        }
        if (Media.NaturalVideoWidth > 0) AddFact("Dimensions", $"{Media.NaturalVideoWidth} × {Media.NaturalVideoHeight}");
        UpdateMediaTime();
    }

    private void Media_Ended(object sender, RoutedEventArgs e)
    {
        Media.Pause();
        Media.Position = TimeSpan.Zero;
        _mediaPlaying = false;
        PlayButton.Content = "\uE768";
        _mediaTimer.Stop();
        UpdateMediaTime();
    }

    private void Media_Failed(object sender, ExceptionRoutedEventArgs e)
    {
        var path = _item?.FullPath;
        StopMedia();
        MediaPanel.Visibility = Visibility.Collapsed;
        if (path != null && _cts != null) _ = ShowThumbnail(path, _cts.Token);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    public void TogglePlay()
    {
        if (MediaPanel.Visibility != Visibility.Visible) return;
        if (_mediaPlaying)
        {
            Media.Pause();
            _mediaTimer.Stop();
        }
        else
        {
            Media.Volume = 0.8;
            Media.Play();
            _mediaTimer.Start();
        }
        _mediaPlaying = !_mediaPlaying;
        PlayButton.Content = _mediaPlaying ? "\uE769" : "\uE768";
    }

    private void StopMedia()
    {
        _mediaTimer.Stop();
        _mediaPlaying = false;
        Media.Stop();
        Media.Source = null;
        MediaTime.Text = "";
    }

    private void UpdateMediaTime()
    {
        _seekingFromTimer = true;
        MediaSeek.Value = Media.Position.TotalSeconds;
        _seekingFromTimer = false;
        var total = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        MediaTime.Text = $"{FormatTime(Media.Position)} / {FormatTime(total)}";
    }

    private void MediaSeek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seekingFromTimer || Media.Source == null) return;
        Media.Position = TimeSpan.FromSeconds(e.NewValue);
        UpdateMediaTime();
    }

    private static string FormatTime(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ---------- code and text ----------

    private static bool LooksLikeText(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[8192];
            var n = fs.Read(buf, 0, buf.Length);
            if (n == 0) return true;
            if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return true; // UTF-16 BOM
            var control = 0;
            for (var i = 0; i < n; i++)
            {
                if (buf[i] == 0) return false;
                if (buf[i] < 8 || (buf[i] > 13 && buf[i] < 32 && buf[i] != 27)) control++;
            }
            return control < n / 50;
        }
        catch { return false; }
    }

    private const int MaxTextChars = 400_000;
    private static bool _showMarkdownSource;

    private void ShowMarkdown(bool formatted)
    {
        MarkdownPanel.Visibility = formatted ? Visibility.Visible : Visibility.Collapsed;
        CodePanel.Visibility = formatted ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SourceToggle_Click(object sender, RoutedEventArgs e)
    {
        _showMarkdownSource = SourceToggle.IsChecked == true;
        ShowMarkdown(!_showMarkdownSource);
    }

    private async Task ShowText(string path, string ext, CancellationToken ct)
    {
        Busy.Visibility = Visibility.Visible;
        var (text, truncated, lines) = await Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
            var buf = new char[MaxTextChars];
            var n = r.ReadBlock(buf, 0, buf.Length);
            var t = new string(buf, 0, n);
            return (t, !r.EndOfStream, t.Count(c => c == '\n') + 1);
        }, ct);
        if (ct.IsCancellationRequested) return;
        if (truncated) text += "\n\n… (preview shows the start of this file)";
        Code.SyntaxHighlighting = null;
        var lts = Code.TextArea.TextView.LineTransformers;
        for (var i = lts.Count - 1; i >= 0; i--) if (lts[i] is ThemedColorizer) lts.RemoveAt(i);
        if (HighlightingFor(ext) is { } def) lts.Insert(0, new ThemedColorizer(def, IsDarkTheme()));
        Code.Document.Text = text;
        Code.ScrollToHome();
        if (_keepScroll is { } keep)
        {
            // Reloaded after a save: back to where the reader was, once the new text is laid out.
            _keepScroll = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                Code.ScrollToVerticalOffset(keep.Code);
                ScrollerOf(MarkdownPanel)?.ScrollToVerticalOffset(keep.Markdown);
            });
        }
        if (ext.ToLowerInvariant() is ".md" or ".markdown")
        {
            // Formatted; the toolbar button switches to the source (remembered for the next file).
            try { MarkdownPanel.Document = MarkdownView.Render(text, Path.GetDirectoryName(path)); }
            catch { MarkdownPanel.Document = null; }
            SourceToggle.Visibility = MarkdownPanel.Document != null ? Visibility.Visible : Visibility.Collapsed;
            SourceToggle.IsChecked = _showMarkdownSource;
            ShowMarkdown(MarkdownPanel.Document != null && !_showMarkdownSource);
        }
        else CodePanel.Visibility = Visibility.Visible;
        AddFact("Lines", (truncated ? "more than " : "") + lines.ToString("N0"));
    }

    internal static IHighlightingDefinition? HighlightingFor(string ext)
    {
        var m = HighlightingManager.Instance;
        var name = ext.ToLowerInvariant() switch
        {
            ".ts" or ".tsx" or ".jsx" or ".mjs" or ".cjs" or ".vue" or ".svelte" => "JavaScript",
            ".json" or ".jsonc" => m.GetDefinition("Json") != null ? "Json" : "JavaScript",
            ".csproj" or ".props" or ".targets" or ".xaml" or ".config" or ".resx" or ".svg" or ".slnx" => "XML",
            ".psm1" or ".psd1" => "PowerShell",
            ".h" or ".hpp" or ".c" or ".cc" or ".cxx" => "C++",
            ".go" or ".rs" or ".kt" or ".kts" or ".swift" or ".dart" or ".scala" or ".groovy" or ".gradle" or ".fs" or ".fsx" or ".proto" or ".bicep" => "C#",
            ".md" or ".markdown" => "MarkDown",
            ".scss" or ".sass" or ".less" => "CSS",
            ".razor" or ".cshtml" => "HTML",
            ".diff" => "Patch",
            _ => null,
        };
        return name != null ? m.GetDefinition(name) : m.GetDefinitionByExtension(ext);
    }

    private bool IsDarkTheme() => TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color: var c } && c.R + c.G + c.B > 384;

    /// <summary>AvalonEdit's built-in colors are made for white backgrounds; brighten them on a dark theme.</summary>
    internal sealed class ThemedColorizer(IHighlightingDefinition def, bool dark) : HighlightingColorizer(def)
    {
        private readonly Dictionary<HighlightingColor, HighlightingColor> _map = [];

        protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
        {
            if (dark && color.Foreground?.GetColor(null) is { } fg)
            {
                if (!_map.TryGetValue(color, out var adjusted))
                {
                    adjusted = color.Clone();
                    adjusted.Foreground = new SimpleHighlightingBrush(Brighten(fg));
                    _map[color] = adjusted;
                }
                color = adjusted;
            }
            base.ApplyColorToElement(element, color);
        }

        internal static Color Brighten(Color c)
        {
            // Mix toward white until the color is light enough to read on a dark background.
            double Lum(Color x) => (0.299 * x.R + 0.587 * x.G + 0.114 * x.B) / 255;
            var t = 0.0;
            var r = c;
            while (Lum(r) < 0.62 && t < 0.9)
            {
                t += 0.1;
                r = Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
            }
            return r;
        }
    }

    // ---------- header buttons ----------

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_item != null && !_item.IsMissing) Shell.Open(_item.FullPath);
    }

    /// <summary>Releases files (video, PDF) when the pane is hidden.</summary>
    public void Clear()
    {
        _cts?.Cancel();
        Watch(null, false);
        Reset();
    }
}
