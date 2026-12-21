using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop;

public partial class App : Application
{
    public static TagStore Tags { get; private set; } = null!;
    public static IPlatformShell Shell { get; } = PlatformShell.Create();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Tags = new TagStore();
        ApplyAccent();
        if (PlatformSettings is { } ps) ps.ColorValuesChanged += (_, _) => ApplyAccent();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel() };
            desktop.Exit += (_, _) => Tags.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Follows the OS accent color (System Settings → Appearance on macOS, Personalization → Colors on Windows).
    /// The Fluent theme already reads it; this also feeds our own "OrbitAccent" brushes.
    /// </summary>
    private void ApplyAccent()
    {
        var accent = PlatformSettings?.GetColorValues().AccentColor1 ?? Color.Parse("#3E63DD");
        if (accent.A == 0) accent = Color.Parse("#3E63DD");
        Resources["OrbitAccentColor"] = accent;
        Resources["OrbitAccentBrush"] = new SolidColorBrush(accent);
        Resources["OrbitAccentSoftBrush"] = new SolidColorBrush(accent, 0.22);
    }
}
