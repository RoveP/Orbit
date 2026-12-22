using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop;

/// <summary>
/// Renders the main window off screen and saves it as a PNG: <c>--screenshot &lt;file.png&gt; [location] [--dark] [--size WxH]</c>.
/// For checking the UI without a display (and on CI for macOS). Uses the real tag database unless ORBIT_DB says otherwise.
/// </summary>
internal static class Screenshot
{
    public static int Run(string file, string[] args)
    {
        var dark = args.Contains("--dark");
        var size = args.SkipWhile(a => a != "--size").Skip(1).FirstOrDefault()?.Split('x') is [var w, var h] ? (int.Parse(w), int.Parse(h)) : (1280, 800);
        var where = args.Where((a, i) => !a.StartsWith("--") && (i == 0 || args[i - 1] != "--size")).FirstOrDefault();

        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();
        Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        using var services = AppServices.Current = new AppServices(new TagStore(), AppSettings.Load());
        var store = services.Store;
        var vm = new MainViewModel(services);
        var location = where == null ? vm.StartLocation() : (NavLocation.FromStored(where, store) ?? NavLocation.Parse(where, store));
        if (location == null)
        {
            Console.Error.WriteLine($"Can't show '{where}'.");
            return 2;
        }
        var window = new MainWindow { DataContext = vm, Width = size.Item1, Height = size.Item2 };
        window.Show();
        vm.Navigate(location);

        // Let the list load (off the UI thread) and lay out, then render.
        var until = DateTime.UtcNow.AddSeconds(15);
        do
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        } while (vm.Tab.IsLoading && DateTime.UtcNow < until);
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        var frame = window.CaptureRenderedFrame();
        if (frame == null)
        {
            Console.Error.WriteLine("Nothing was rendered.");
            return 1;
        }
        frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Console.WriteLine($"{file}: {vm.Title}, {vm.Tab.Status}");
        window.Close();
        return 0;
    }
}
