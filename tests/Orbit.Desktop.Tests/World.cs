using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop.Tests;

/// <summary>
/// A throwaway world for a test: a temp folder with files, its own tag database and settings, the app's services and,
/// when asked, the main window. Deleted when disposed.
/// </summary>
public sealed class World : IDisposable
{
    public string Root { get; }
    public TagStore Store { get; }
    public AppSettings Settings { get; }
    public AppServices Services { get; }

    public World()
    {
        Root = Path.Combine(Path.GetTempPath(), "orbit-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);
        Store = new TagStore(Path.Combine(Root, ".tags.db"));
        Settings = new AppSettings();
        Services = AppServices.Current = new AppServices(Store, Settings);
    }

    /// <summary>A path inside the world; folders on the way are created.</summary>
    public string P(string relative)
    {
        var full = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    public string File(string relative, string content = "x")
    {
        var p = P(relative);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    public string Folder(string relative)
    {
        var p = P(relative);
        Directory.CreateDirectory(p);
        return p;
    }

    public void Tag(string tag, params string[] paths) => Store.AddTag(paths, Store.CreateTag(tag).Id);

    public string[] TagsOf(string path) => Store.GetTagIds(path).Select(id => Store.GetTag(id)!.FullName).Order().ToArray();

    private MainWindow? _window;
    public MainViewModel Vm => (MainViewModel)Window.DataContext!;

    public MainWindow Window
    {
        get
        {
            if (_window != null) return _window;
            var vm = new MainViewModel(Services);
            _window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            _window.Show();
            return _window;
        }
    }

    /// <summary>Opens a location in the window and waits for it to load.</summary>
    public void Show(NavLocation location)
    {
        Window.Show();
        Vm.Navigate(location);
        Pump(waitForLoad: true);
    }

    /// <summary>Runs queued UI work (and background loads, with <paramref name="waitForLoad"/>) and renders a frame.</summary>
    public void Pump(bool waitForLoad = false)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        do
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        } while (waitForLoad && _window != null && Vm.Tab is { IsLoading: true } && DateTime.UtcNow < until);
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>Saves what the window shows now, for looking at (in the test output folder's screenshots).</summary>
    public string Screenshot(string name, TopLevel? of = null)
    {
        Pump();
        var dir = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name + ".png");
        (of ?? Window).CaptureRenderedFrame()!.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        return file;
    }

    public void Dispose()
    {
        _window?.Close();
        Services.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch { /* a file still open: leave it in temp */ }
    }
}
