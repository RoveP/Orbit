using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Orbit's icon while it runs in the background: in the notification area on Windows, in the menu bar on macOS. Clicking it
/// opens a window; its menu opens a window, turns starting at sign-in on or off, and quits.
/// </summary>
public sealed class BackgroundIcon : IDisposable
{
    private readonly NativeMenuItem _startAtLogin;

    public BackgroundIcon(Action openWindow, Action quit)
    {
        var open = new NativeMenuItem("Open window");
        open.Click += (_, _) => openWindow();
        _startAtLogin = new NativeMenuItem(OperatingSystem.IsMacOS() ? "Open Orbit at login" : "Start Orbit when I sign in")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = StartAtLogin.Get(),
        };
        _startAtLogin.Click += (_, _) =>
        {
            try { StartAtLogin.Set(!StartAtLogin.Get()); }
            catch { /* the system refused: the check mark shows how it stands */ }
            _startAtLogin.IsChecked = StartAtLogin.Get();
        };
        var exit = new NativeMenuItem("Quit Orbit");
        exit.Click += (_, _) => quit();

        Menu = new NativeMenu { Items = { open, new NativeMenuItemSeparator(), _startAtLogin, exit } };
        // Set elsewhere (another window, the LaunchAgent removed by hand): show how it stands each time the menu opens.
        Menu.Opening += (_, _) => _startAtLogin.IsChecked = StartAtLogin.Get();

        Tray = new TrayIcon { ToolTipText = "Orbit", Menu = Menu, Icon = Icon() };
        // The menu bar wants a black shape that macOS tints for light and dark menu bars.
        if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(Tray, true);
        Tray.Clicked += (_, _) => openWindow();
    }

    public TrayIcon Tray { get; }
    public NativeMenu Menu { get; }

    /// <summary>Shows the icon. It goes away with the app (or <see cref="Dispose"/>).</summary>
    public void Show(Application app) => TrayIcon.SetIcons(app, [Tray]);

    public void Dispose()
    {
        if (Application.Current is { } app && TrayIcon.GetIcons(app) is { } icons) icons.Remove(Tray);
        Tray.Dispose();
    }

    private static WindowIcon Icon() =>
        OperatingSystem.IsMacOS()
            ? new WindowIcon(MenuBarImage())
            : new WindowIcon(AssetLoader.Open(new Uri("avares://Orbit.Desktop/Assets/app.ico")));

    /// <summary>
    /// The menu bar image: a planet and its orbit in black on transparent, 18 points tall at 2x, drawn here so it needs no
    /// asset file. macOS uses only its shape (a template image).
    /// </summary>
    public static Bitmap MenuBarImage()
    {
        var bmp = new RenderTargetBitmap(new PixelSize(36, 36), new Vector(192, 192));
        using (var ctx = bmp.CreateDrawingContext())
        {
            var black = Brushes.Black;
            ctx.DrawEllipse(black, null, new Point(9, 9), 4.2, 4.2);
            // The orbit, tilted, with a gap where it passes behind the planet.
            using (ctx.PushTransform(Matrix.CreateTranslation(-9, -9) * Matrix.CreateRotation(-Math.PI / 7) * Matrix.CreateTranslation(9, 9)))
            {
                var ring = new StreamGeometry();
                using (var g = ring.Open())
                {
                    g.BeginFigure(new Point(9 - 5.6, 6.6), false);
                    g.ArcTo(new Point(9 + 5.6, 6.6), new Size(8.2, 3.4), 0, true, SweepDirection.CounterClockwise);
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, new Pen(black, 1.5, lineCap: PenLineCap.Round), ring);
            }
        }
        return bmp;
    }
}
