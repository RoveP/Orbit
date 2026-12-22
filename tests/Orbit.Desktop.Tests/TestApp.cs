using Avalonia;
using Avalonia.Headless;
using Orbit.Desktop;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Orbit.Desktop.Tests.TestApp))]
// One Avalonia app and UI thread for every test: tests that touch the UI can't run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Orbit.Desktop.Tests;

public static class TestApp
{
    static TestApp()
    {
        // Never touch the real settings or tag database.
        var dir = Path.Combine(Path.GetTempPath(), "orbit-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("ORBIT_SETTINGS", Path.Combine(dir, "settings.json"));
        Environment.SetEnvironmentVariable("ORBIT_DB", Path.Combine(dir, "default-tags.db"));
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}
