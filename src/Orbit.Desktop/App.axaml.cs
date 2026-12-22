using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Platform;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Services.SystemAccent.Apply(this);
        // The system's own font, as the first Orbit used: Segoe UI Variable on Windows 11, San Francisco on macOS.
        if (SystemFont() is { } font) Resources["ContentControlThemeFontFamily"] = font;
    }

    private static Avalonia.Media.FontFamily? SystemFont() =>
        OperatingSystem.IsWindows() ? new Avalonia.Media.FontFamily("Segoe UI Variable Text, Segoe UI")
        : OperatingSystem.IsMacOS() ? new Avalonia.Media.FontFamily(".AppleSystemUIFont, Helvetica Neue")
        : null;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Orbit keeps running after its last window closes (in the tray on Windows, in the Dock and menu bar on macOS), so
    /// a new window opens at once. Starting Orbit again, or opening a folder in it, opens a window in this one.
    /// </summary>
    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var services = AppServices.Current = new AppServices(new TagStore(), AppSettings.Load());
        services.StartWatching();
        services.Rules = new Services.Rules.RulesEngine(services);
        services.Rules.Start();
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        void OpenWindow(string? folder)
        {
            // The first window open gets the last session's tabs back; others open where they're asked to.
            var first = !desktop.Windows.OfType<MainWindow>().Any(w => w.DataContext is MainViewModel { KeepsSession: true });
            var vm = new MainViewModel(services) { KeepsSession = first };
            var w = new MainWindow { DataContext = vm };
            NavLocation? asked = folder != null && Directory.Exists(folder) ? new FolderNav(Path.GetFullPath(folder)) : null;
            if (first)
            {
                vm.RestoreSession();
                if (asked != null) vm.NewTab(asked);
            }
            else vm.NewTab(asked ?? vm.StartLocation());
            w.Show();
            w.Activate();
        }

        void Quit()
        {
            foreach (var w in desktop.Windows.ToList()) w.Close();
            desktop.Shutdown();
        }

        var tray = new BackgroundIcon(() => OpenWindow(null), Quit);
        tray.Show(this);
        var listener = SingleInstance.Listen(args => Dispatcher.UIThread.Post(() =>
        {
            if (args.Contains(Program.QuitArgument)) { Quit(); return; }
            if (args.Contains(StartAtLogin.BackgroundArgument)) return;
            var folders = args.Where(a => !a.StartsWith('-')).ToList();
            if (folders.Count == 0) OpenWindow(null);
            else foreach (var f in folders) OpenWindow(f);
        }));
        desktop.Exit += (_, _) =>
        {
            listener.Dispose();
            tray.Dispose();
            services.Dispose();
        };

        // macOS: folders from Finder ("Open With > Orbit", dropped on the Dock icon) and clicking the Dock icon.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) =>
            {
                if (e is FileActivatedEventArgs files)
                    foreach (var p in files.Files.Select(f => f.TryGetLocalPath()).OfType<string>()) OpenWindow(p);
                else if (e.Kind == ActivationKind.Reopen && desktop.Windows.Count == 0) OpenWindow(null);
            };

        var args = Program.StartArgs;
        if (!args.Contains(StartAtLogin.BackgroundArgument))
        {
            var folders = args.Where(a => !a.StartsWith('-')).ToList();
            if (folders.Count == 0) OpenWindow(null);
            else foreach (var f in folders) OpenWindow(f);
        }
    }
}
