using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Preview;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Preview;
using SkiaSharp;

namespace Orbit.Desktop.Tests;

/// <summary>The preview pane on its own, in a window the size of the main window's pane, with each kind of file.</summary>
public sealed class PreviewTests : IDisposable
{
    private readonly World _w = new();
    private readonly PreviewPane _pane = new();
    private readonly Window _window;

    public PreviewTests()
    {
        _window = new Window { Width = 420, Height = 640, Content = _pane };
        _window.Show();
    }

    public void Dispose()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        _window.Close();
        _w.Dispose();
    }

    /// <summary>Shows a path and waits for it to load, and for lazy content (tiles, pages) to fill in.</summary>
    private void Load(string? path)
    {
        _pane.Path = path;
        Pump(() => !_pane.IsLoading);
        Pump(() => false, TimeSpan.FromMilliseconds(400));
    }

    private static void Pump(Func<bool> done, TimeSpan? max = null)
    {
        var until = DateTime.UtcNow + (max ?? TimeSpan.FromSeconds(15));
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (done()) break;
            Thread.Sleep(10);
        } while (DateTime.UtcNow < until);
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>Saves the pane in the light and the dark theme (screenshots/preview-name-light.png, -dark.png).</summary>
    private void Screenshots(string name)
    {
        foreach (var (variant, suffix) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
        {
            Application.Current!.RequestedThemeVariant = variant;
            Pump(() => false, TimeSpan.FromMilliseconds(200));
            _w.Screenshot($"preview-{name}-{suffix}", _window);
        }
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        Pump(() => false, TimeSpan.FromMilliseconds(50));
    }

    private T Named<T>(string name) where T : Control => _pane.FindControl<T>(name)!;
    private IEnumerable<T> All<T>() => _pane.GetVisualDescendants().OfType<T>();
    private string Facts => Named<TextBlock>("FactsText").Text ?? "";

    private static string TextOf(TextBlock tb) => tb.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.Select(TextOf)) : tb.Text ?? "";
    private static string TextOf(Inline i) => i switch { Run r => r.Text ?? "", Span s => string.Concat(s.Inlines.Select(TextOf)), _ => "" };

    // ---------- files to show ----------

    /// <summary>A PNG with a gradient and a few shapes.</summary>
    private string Png(string relative, int width, int height, SKColor? tint = null)
    {
        var path = _w.P(relative);
        using var bmp = new SKBitmap(width, height);
        using (var c = new SKCanvas(bmp))
        {
            var t = tint ?? new SKColor(0x3B, 0x82, 0xF6);
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height), [t, new SKColor(0xF5, 0x9E, 0x0B)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader };
            c.DrawRect(0, 0, width, height, paint);
            using var white = new SKPaint { Color = SKColors.White.WithAlpha(200), IsAntialias = true };
            c.DrawCircle(width * 0.3f, height * 0.45f, Math.Min(width, height) * 0.2f, white);
            c.DrawRect(width * 0.55f, height * 0.3f, width * 0.3f, height * 0.4f, white);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private string Pdf(string relative, int pages)
    {
        var path = _w.P(relative);
        using (var stream = File.Create(path))
        using (var doc = SKDocument.CreatePdf(stream))
        {
            using var font = new SKFont(SKTypeface.Default, 28);
            using var small = new SKFont(SKTypeface.Default, 14);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var blue = new SKPaint { Color = new SKColor(0x3B, 0x82, 0xF6), IsAntialias = true };
            for (var i = 1; i <= pages; i++)
            {
                var c = doc.BeginPage(595, 842);
                c.DrawText($"Page {i}", 60, 100, SKTextAlign.Left, font, ink);
                c.DrawRect(60, 130, 475, 8, blue);
                for (var line = 0; line < 20; line++)
                    c.DrawText("The quick brown fox jumps over the lazy dog.", 60, 180 + line * 24, SKTextAlign.Left, small, ink);
                doc.EndPage();
            }
            doc.Close();
        }
        return path;
    }

    private const string Code = """
        using System;

        namespace Demo;

        /// <summary>Greets people.</summary>
        public sealed class Greeter(string name)
        {
            public string Greet() => $"Hello, {name}!"; // a comment
            public int Count { get; } = 42;
        }
        """;

    private const string Markdown = """
        # Release notes

        Orbit shows **bold**, *italic*, `code` and [links](https://example.com) in the preview.

        ## Table

        | Kind | Shown as |
        |------|---------:|
        | Image | Fitted |
        | Code | Highlighted |

        - First item
        - Second item with `code`

        > A quote, in the subtle color.

        ```csharp
        public static int Answer() => 42; // a long line that should scroll sideways instead of wrapping in the preview pane
        ```
        """;

    // ---------- tests ----------

    [AvaloniaFact]
    public void Nothing_selected_shows_a_quiet_message()
    {
        Load(null);
        Assert.Null(_pane.Shown);
        Assert.Equal("Select a file to preview", Named<TextBlock>("MessageText").Text);
        Assert.False(Named<StackPanel>("Header").IsVisible);
        Screenshots("empty");
    }

    [AvaloniaFact]
    public void Image_is_fitted_with_its_size_in_the_header()
    {
        var path = Png("Photos/sunset.png", 1600, 900);
        Load(path);
        Assert.Equal(PreviewKind.Image, _pane.Shown);
        var image = Named<Image>("ImageView");
        Assert.True(image.IsVisible);
        Assert.NotNull(image.Source);
        Assert.Contains($"{1600:N0} × 900", Facts);
        Assert.Contains("PNG file", Facts);
        Assert.Equal("sunset.png", Named<SelectableTextBlock>("NameText").Text);
        Screenshots("image");
    }

    [AvaloniaFact]
    public void Big_image_is_decoded_smaller()
    {
        var path = Png("big.png", 5000, 3000);
        Load(path);
        Assert.Equal(PreviewKind.Image, _pane.Shown);
        var bmp = (Bitmap)Named<Image>("ImageView").Source!;
        Assert.True(bmp.PixelSize.Width <= 2400, $"decoded at {bmp.PixelSize}");
        Assert.Contains($"{5000:N0} × {3000:N0}", Facts);
    }

    [AvaloniaFact]
    public void Code_shows_in_the_editor()
    {
        var path = _w.File("src/Greeter.cs", Code);
        Load(path);
        Assert.Equal(PreviewKind.Text, _pane.Shown);
        var editor = Named<TextEditor>("Editor");
        Assert.True(editor.IsVisible);
        Assert.False(editor.WordWrap);
        Assert.False(editor.ShowLineNumbers);
        Assert.True(editor.IsReadOnly);
        Assert.Contains("public sealed class Greeter", editor.Text);
        Assert.Contains("10 lines", Facts);
        Screenshots("code");
    }

    [AvaloniaFact]
    public void A_text_file_of_unknown_type_is_sniffed()
    {
        var path = _w.File("notes.weird", "just some text\nover two lines");
        Load(path);
        Assert.Equal(PreviewKind.Text, _pane.Shown);
        Assert.Contains("just some text", Named<TextEditor>("Editor").Text);
    }

    [AvaloniaFact]
    public void Markdown_is_formatted_and_toggles_to_its_source()
    {
        var path = _w.File("docs/README.md", Markdown);
        Load(path);
        Assert.Equal(PreviewKind.Markdown, _pane.Shown);
        Assert.True(Named<ScrollViewer>("Scroller").IsVisible);
        Assert.False(Named<TextEditor>("Editor").IsVisible);

        var texts = All<SelectableTextBlock>().Select(TextOf).ToList();
        Assert.Contains("Release notes", texts);
        Assert.Contains(texts, t => t.Contains("Orbit shows bold, italic, code and links"));
        Assert.Contains("Highlighted", texts);
        Assert.Contains(texts, t => t.StartsWith("public static int Answer()"));
        // The code block is colored, and scrolls sideways.
        var code = All<SelectableTextBlock>().First(t => TextOf(t).StartsWith("public static"));
        Assert.Equal(TextWrapping.NoWrap, code.TextWrapping);
        Assert.Contains(code.Inlines!.OfType<Run>(), r => r.Foreground != null);
        Assert.NotNull(code.FindAncestorOfType<ScrollViewer>());
        Screenshots("markdown");

        var toggle = Named<ToggleButton>("SourceToggle");
        Assert.True(toggle.IsVisible);
        toggle.IsChecked = true;
        Pump(() => false, TimeSpan.FromMilliseconds(50));
        Assert.True(Named<TextEditor>("Editor").IsVisible);
        Assert.Contains("| Kind | Shown as |", Named<TextEditor>("Editor").Text);
        Screenshots("markdown-source");
        toggle.IsChecked = false;
        Pump(() => false, TimeSpan.FromMilliseconds(50));
        Assert.True(Named<ScrollViewer>("Scroller").IsVisible);
    }

    [AvaloniaFact]
    public void Pdf_shows_its_pages()
    {
        var path = Pdf("Docs/report.pdf", 3);
        Load(path);
        Assert.Equal(PreviewKind.Pdf, _pane.Shown);
        Assert.Contains("3 pages", Facts);
        Pump(() => All<Image>().Count(i => i.Source != null) >= 2);
        var pages = All<Image>().Where(i => i.Name == null).ToList();
        Assert.Equal(3, pages.Count);
        Assert.NotNull(pages[0].Source);
        Screenshots("pdf");
    }

    [AvaloniaFact]
    public void Folder_of_photos_shows_a_grid()
    {
        SKColor[] tints = [SKColors.SeaGreen, SKColors.IndianRed, SKColors.SteelBlue, SKColors.Goldenrod, SKColors.MediumPurple, SKColors.Teal, SKColors.Coral];
        for (var i = 0; i < tints.Length; i++) Png($"Holiday/IMG_{i + 1:000}.png", 800, 600, tints[i]);
        _w.File("Holiday/notes.txt", "x");
        Load(_w.P("Holiday"));
        Assert.Equal(PreviewKind.Folder, _pane.Shown);
        Assert.Contains("8 files, 0 folders", Facts);
        var grid = All<UniformGrid>().Single();
        Assert.Equal(7, grid.Children.Count);
        Pump(() => All<Image>().Count(i => i.Source != null) >= 7);
        Assert.Equal(7, All<Image>().Count(i => i.Source != null));
        Screenshots("photos");
    }

    [AvaloniaFact]
    public void Folder_of_other_files_shows_a_list()
    {
        _w.Folder("Project/src");
        _w.Folder("Project/docs");
        _w.File("Project/README.md", "# Hi");
        _w.File("Project/budget.xlsx");
        Png("Project/logo.png", 64, 64);
        Load(_w.P("Project"));
        Assert.Equal(PreviewKind.Folder, _pane.Shown);
        Assert.Contains("3 files, 2 folders", Facts);
        var names = All<TextBlock>().Select(t => t.Text).Where(t => t != null).ToList();
        Assert.Equal(["docs", "src", "budget.xlsx", "logo.png", "README.md"], names.SkipWhile(n => n != "docs").Take(5));
        Screenshots("folder");
    }

    [AvaloniaFact]
    public void Empty_folder_says_so()
    {
        Load(_w.Folder("Empty"));
        Assert.Equal(PreviewKind.Folder, _pane.Shown);
        Assert.Equal("This folder is empty.", Named<TextBlock>("MessageText").Text);
    }

    [AvaloniaFact]
    public void Missing_file_shows_a_message_not_an_exception()
    {
        Load(_w.P("gone.txt"));
        Assert.Null(_pane.Shown);
        Assert.Contains("can't be found", Named<TextBlock>("MessageText").Text);
        Assert.Equal("gone.txt", Named<SelectableTextBlock>("NameText").Text);
        Screenshots("missing");
    }

    [AvaloniaFact]
    public void Broken_image_falls_back_without_an_exception()
    {
        var path = _w.File("broken.jpg", "not really a jpeg");
        Load(path);
        Assert.Null(_pane.Shown);
        Assert.Equal("Can't show this image.", Named<TextBlock>("MessageText").Text);
    }

    [AvaloniaFact]
    public void Other_files_show_the_thumbnail_or_a_generic_icon()
    {
        var path = _w.File("archive.bin", "\0\0\0binary\0");
        Load(path);
        Assert.Equal(PreviewKind.Other, _pane.Shown);
        Assert.True(Named<StackPanel>("MessagePanel").IsVisible);
        Assert.Equal("file", Named<Orbit.Desktop.Views.TagGlyph>("MessageGlyph").Icon?.Key);
        Screenshots("other");

        var thumb = PreviewImages.Decode(Png("thumb.png", 256, 256), 256)!.Bitmap;
        _pane.ThumbnailProvider = (_, _, _) => Task.FromResult<Bitmap?>(thumb);
        _pane.Refresh();
        Pump(() => !_pane.IsLoading);
        Assert.Equal(PreviewKind.Other, _pane.Shown);
        Assert.Same(thumb, Named<Image>("ImageView").Source);
    }

    [AvaloniaFact]
    public void Audio_shows_an_icon_and_its_size()
    {
        var path = _w.File("song.mp3", "ID3 not really audio");
        Load(path);
        Assert.Equal(PreviewKind.Audio, _pane.Shown);
        Assert.Equal("music", Named<Orbit.Desktop.Views.TagGlyph>("MessageGlyph").Icon?.Key);
        Assert.Contains("MP3 file", Facts);
        Assert.Contains("B", Facts);
    }

    [AvaloniaFact]
    public void A_newer_path_wins_over_one_still_loading()
    {
        var md = _w.File("long.md", string.Concat(Enumerable.Repeat(Markdown + "\n\n", 200)));
        var png = Png("pic.png", 400, 300);
        _pane.Path = md;
        _pane.Path = png;
        Pump(() => !_pane.IsLoading);
        Pump(() => false, TimeSpan.FromMilliseconds(500));
        Assert.Equal(PreviewKind.Image, _pane.Shown);
        Assert.Equal("pic.png", Named<SelectableTextBlock>("NameText").Text);
        Assert.False(Named<ScrollViewer>("Scroller").IsVisible);
    }

    [AvaloniaFact]
    public void Values_show_as_chips_under_the_name()
    {
        var path = _w.File("plan.txt", "plan");
        var red = Color.Parse("#D93B3B");
        _pane.Chips = [new TagChip(1, "Red", "Team: Red", TagIcons.Find("team"), new ImmutableSolidColorBrush(red), new ImmutableSolidColorBrush(red, 0.16)),
                       new TagChip(2, "Urgent", "Urgent", TagIcons.Find("important"), new ImmutableSolidColorBrush(Colors.DarkOrange), new ImmutableSolidColorBrush(Colors.DarkOrange, 0.16))];
        Load(path);
        var chips = Named<ItemsControl>("ChipList");
        Assert.True(chips.IsVisible);
        Assert.Contains("Urgent", All<TextBlock>().Select(t => t.Text));
        Screenshots("chips");
    }
}
