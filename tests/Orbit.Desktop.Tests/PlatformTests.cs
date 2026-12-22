using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Orbit.Desktop.Services.Platform;
using Orbit.Desktop.Views.Properties;

namespace Orbit.Desktop.Tests;

/// <summary>
/// Platform integration, without changing the system: commands, registry values and the LaunchAgent are built and checked,
/// never run or written. Only the (headless) clipboard and a private pipe are really used.
/// </summary>
public sealed class PlatformTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    /// <summary>Runs UI work until <paramref name="task"/> is done.</summary>
    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    private static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.True(task.IsCompleted, "timed out");
        Dispatcher.UIThread.RunJobs();
        task.GetAwaiter().GetResult();
    }

    // ---------- single instance ----------

    private static string PipeName() => "orbit-test-" + Guid.NewGuid().ToString("N")[..8];

    private static async Task<string[]> Received(TaskCompletionSource<string[]> got) =>
        await got.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_second_start_hands_its_folders_to_the_running_one()
    {
        var name = PipeName();
        Assert.False(SingleInstance.TryHandOff(["C:\\nobody"], name)); // nobody listens yet: start normally

        var got = new TaskCompletionSource<string[]>();
        using (SingleInstance.Listen(a => got.TrySetResult(a), name))
        {
            var folder = _w.Folder("Projects");
            Assert.True(SingleInstance.TryHandOff([folder, "--new-window"], name));
            Assert.Equal([folder, "--new-window"], await Received(got));

            // No arguments: "open a window". And it keeps listening after the first.
            got = new TaskCompletionSource<string[]>();
            Assert.True(SingleInstance.TryHandOff([], name));
            Assert.Empty(await Received(got));

            // A second listener on the same name stays quiet rather than taking over.
            using var second = SingleInstance.Listen(_ => Assert.Fail("second listener got arguments"), name);
            got = new TaskCompletionSource<string[]>();
            Assert.True(SingleInstance.TryHandOff(["x"], name));
            await Received(got);
        }
        // Stopped listening: the next start starts normally instead of waiting.
        Assert.False(SingleInstance.TryHandOff([], name));
    }

    [Fact]
    public async Task Relative_paths_are_handed_over_as_full_paths()
    {
        var name = PipeName();
        var got = new TaskCompletionSource<string[]>();
        using var _ = SingleInstance.Listen(a => got.TrySetResult(a), name);
        Assert.True(SingleInstance.TryHandOff(["sub", "--background", "orbit://x"], name));
        Assert.Equal([Path.GetFullPath("sub"), "--background", "orbit://x"], await Received(got));
    }

    // ---------- clipboard ----------

    [AvaloniaFact]
    public void Copied_and_cut_files_come_back_from_the_clipboard()
    {
        var a = _w.File("Docs/a.txt");
        var folder = _w.Folder("Docs/Notes");
        var window = new Window();
        window.Show();
        try
        {
            Wait(ClipboardFiles.SetAsync(window, [a, folder], cut: false));
            var copied = Wait(ClipboardFiles.GetAsync(window));
            Assert.NotNull(copied);
            Assert.Equal([a, folder], copied.Value.Paths.Select(p => p.TrimEnd('\\', '/')));
            Assert.False(copied.Value.Cut);

            Wait(ClipboardFiles.SetAsync(window, [a], cut: true));
            var cut = Wait(ClipboardFiles.GetAsync(window));
            Assert.Equal([a], cut!.Value.Paths);
            Assert.True(cut.Value.Cut);

            // Text on the clipboard isn't files.
            Wait(window.Clipboard!.SetTextAsync("hello"));
            Assert.Null(Wait(ClipboardFiles.GetAsync(window)));
        }
        finally
        {
            Wait(window.Clipboard!.ClearAsync());
            window.Close();
        }
    }

    // ---------- recent files ----------

    [Fact]
    public void Recent_files_are_existing_files_newest_first()
    {
        var older = _w.File("old.txt");
        var newer = _w.File("new.txt");
        RecentFiles.Remember(_w.Settings, older);
        RecentFiles.Remember(_w.Settings, Path.Combine(_w.Root, "gone.txt"));
        RecentFiles.Remember(_w.Settings, newer);
        RecentFiles.Remember(_w.Settings, older); // opened again: first, once
        Assert.Equal([older, newer, Path.Combine(_w.Root, "gone.txt")], _w.Settings.RecentFiles);

        var recent = RecentFiles.Get(20);
        Assert.True(recent.Count <= 20);
        Assert.All(recent, p => Assert.True(File.Exists(p), p));
        if (!OperatingSystem.IsWindows()) Assert.Equal([older, newer], recent); // Windows lists its own recent items
        Assert.Empty(RecentFiles.Get(0));
    }

    // ---------- start at sign-in, default explorer ----------

    [Fact]
    public void The_LaunchAgent_starts_Orbit_in_the_background_at_login()
    {
        var plist = StartAtLogin.LaunchAgentPlist(["/Applications/Orbit & Co.app/Contents/MacOS/Orbit.Desktop"]);
        var dict = XDocument.Parse(plist).Root!.Element("dict")!.Elements().ToList();
        string After(string key) => dict.SkipWhile(e => e.Value != key).Skip(1).First().ToString();
        Assert.Equal("<string>com.orbit.desktop</string>", After("Label"));
        Assert.Equal("<true />", After("RunAtLoad"));
        var args = XElement.Parse(After("ProgramArguments")).Elements("string").Select(e => e.Value);
        Assert.Equal(["/Applications/Orbit & Co.app/Contents/MacOS/Orbit.Desktop", "--background"], args);
        Assert.EndsWith(Path.Combine("Library", "LaunchAgents", "com.orbit.desktop.plist"), StartAtLogin.LaunchAgentPath);
    }

    [Fact]
    public void The_Run_key_command_and_the_explorer_verbs_point_at_this_app()
    {
        Assert.Equal("\"C:\\Program Files\\Orbit\\Orbit.Desktop.exe\" --background", StartAtLogin.RunCommand([@"C:\Program Files\Orbit\Orbit.Desktop.exe"]));
        Assert.Equal("\"C:\\dotnet\\dotnet.exe\" \"C:\\o\\Orbit.Desktop.dll\" --background", StartAtLogin.RunCommand([@"C:\dotnet\dotnet.exe", @"C:\o\Orbit.Desktop.dll"]));
        Assert.Equal(Environment.ProcessPath, StartAtLogin.LaunchCommand()[0]);

        var values = DefaultExplorer.RegistryValues([@"C:\Orbit\Orbit.Desktop.exe"]);
        Assert.Contains((@"Software\Classes\Directory\shell", "", "Orbit"), values);
        Assert.Contains((@"Software\Classes\Drive\shell\Orbit\command", "", "\"C:\\Orbit\\Orbit.Desktop.exe\" \"%1\""), values);
        Assert.Contains((@"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command", "", "\"C:\\Orbit\\Orbit.Desktop.exe\""), values);
        Assert.Contains((@"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command", "DelegateExecute", ""), values);
        Assert.Equal(OperatingSystem.IsWindows(), DefaultExplorer.IsSupported);
        _ = DefaultExplorer.IsDefault; // reading is fine
        _ = StartAtLogin.Get();
    }

    // ---------- shell commands ----------

    [Fact]
    public void Open_reveal_and_terminal_commands_per_system()
    {
        const string file = "/Users/me/My Files/a \"b\".txt", folder = "/Users/me/My Files";

        var open = SystemShell.OpenCommand(file, macOS: true);
        Assert.Equal("open", open.FileName);
        Assert.Equal([file], open.ArgumentList);
        var winOpen = SystemShell.OpenCommand(@"C:\x\a b.txt", macOS: false);
        Assert.True(winOpen.UseShellExecute);
        Assert.Equal(@"C:\x\a b.txt", winOpen.FileName);

        var reveal = SystemShell.RevealCommand(file, macOS: true);
        Assert.Equal(["-R", file], reveal.ArgumentList);
        var winReveal = SystemShell.RevealCommand(@"C:\x\a b.txt", macOS: false);
        Assert.EndsWith("explorer.exe", winReveal.FileName);
        Assert.Equal([@"/select,C:\x\a b.txt"], winReveal.ArgumentList);

        var mac = Assert.Single(SystemShell.TerminalCommands(folder, macOS: true));
        Assert.Equal("open", mac.FileName);
        Assert.Equal(["-a", "Terminal", folder], mac.ArgumentList);
        var win = SystemShell.TerminalCommands(@"C:\x y", macOS: false);
        Assert.Equal(["wt.exe", "powershell.exe", "cmd.exe"], win.Select(p => p.FileName));
        Assert.Equal(["-d", @"C:\x y"], win[0].ArgumentList);
        Assert.All(win, p => Assert.Equal(@"C:\x y", p.WorkingDirectory));

        // Get Info: the paths are the script's arguments, after the script, never inside it.
        var info = SystemShell.GetInfoCommand([file, folder]);
        Assert.Equal("osascript", info.FileName);
        var a = info.ArgumentList.ToList();
        Assert.Equal([Path.GetFullPath(file), Path.GetFullPath(folder)], a[^2..]);
        var script = a.Take(a.Count - 2).ToList();
        Assert.All(script.Where((_, i) => i % 2 == 0), s => Assert.Equal("-e", s));
        Assert.DoesNotContain(script, s => s.Contains("My Files"));
        Assert.Contains("on run argv", script);
    }

    // ---------- tray ----------

    [AvaloniaFact]
    public void The_background_icon_menu_opens_a_window_and_quits()
    {
        var opened = 0;
        var quit = 0;
        var icon = new BackgroundIcon(() => opened++, () => quit++);
        var items = icon.Menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
        Assert.Equal(["Open window", OperatingSystem.IsMacOS() ? "Open Orbit at login" : "Start Orbit when I sign in", "Quit Orbit"], items.Select(i => i.Header));
        Assert.Equal(StartAtLogin.Get(), items[1].IsChecked);
        Assert.Equal(MenuItemToggleType.CheckBox, items[1].ToggleType);
        ((INativeMenuItemExporterEventsImplBridge)items[0]).RaiseClicked();
        ((INativeMenuItemExporterEventsImplBridge)items[2]).RaiseClicked();
        Assert.Equal((1, 1), (opened, quit));
        icon.Dispose();

        var image = BackgroundIcon.MenuBarImage();
        Assert.Equal(new Avalonia.PixelSize(36, 36), image.PixelSize);
        var png = Path.Combine(AppContext.BaseDirectory, "screenshots", "menu-bar-icon.png");
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        image.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    // ---------- properties ----------

    private PropertiesWindow ShowProperties(params string[] paths)
    {
        var w = new PropertiesWindow(paths, _w.Services);
        w.Show();
        Wait(w.Counting);
        _w.Pump();
        return w;
    }

    private static List<string> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Select(t => (t.Text ?? "").Replace("\u200B", "")).Where(t => t.Length > 0).ToList();

    [AvaloniaFact]
    public void Properties_of_one_file()
    {
        var f = _w.File("Projects/budget.xlsx", new string('x', 2048));
        _w.Tag("Team: Red", f);
        _w.Tag("Urgent", f);
        var w = ShowProperties(f);
        var texts = Texts(w);
        Assert.Contains("budget.xlsx", texts);
        Assert.Contains("XLSX file", texts);
        Assert.Contains(_w.P("Projects"), texts);
        Assert.Contains(texts, t => t.StartsWith("2 KB (2") && t.EndsWith(" bytes)"));
        Assert.Contains("Red", texts);
        Assert.Contains("Urgent", texts);
        Assert.DoesNotContain("Contains", texts);
        _w.Screenshot("properties-file", w);
        w.Close();
    }

    [AvaloniaFact]
    public void Properties_of_a_folder_add_up_what_is_inside()
    {
        var folder = _w.Folder("Projects");
        _w.File("Projects/a.txt", new string('a', 1000));
        _w.File("Projects/Notes/b.txt", new string('b', 500));
        _w.File("Projects/Notes/Deep/c.txt", new string('c', 24));
        _w.Folder("Projects/Empty");
        _w.Tag("Team: Blue", folder);
        var w = ShowProperties(folder);
        var texts = Texts(w);
        Assert.Contains("Projects", texts);
        Assert.Contains("Folder", texts);
        Assert.Contains($"{1524.ToString("N0")} bytes", texts.Single(t => t.Contains("bytes")));
        Assert.Contains("3 files, 3 folders", texts); // Notes, Deep, Empty: the folder itself isn't inside itself
        Assert.Contains("Blue", texts);
        _w.Screenshot("properties-folder", w);

        // The location wraps after separators, and copies as the plain path.
        var location = w.GetLogicalDescendants().OfType<SelectableTextBlock>().Single(t => t.Text!.Contains('\u200B'));
        location.SelectAll();
        location.Copy();
        Assert.Equal(_w.Root, Wait(w.Clipboard!.TryGetTextAsync()));
        Wait(w.Clipboard!.ClearAsync());
        w.Close();
    }

    [AvaloniaFact]
    public void Properties_of_several_items()
    {
        var a = _w.File("Mix/a.txt", "12345");
        var b = _w.File("Mix/b.md", "123");
        var notes = _w.Folder("Mix/Notes");
        _w.File("Mix/Notes/c.txt", "12");
        _w.Tag("Urgent", a, b);
        _w.Tag("Team: Red", a);
        var w = ShowProperties(a, b, notes);
        var texts = Texts(w);
        Assert.Contains("3 items", texts);
        Assert.Contains("2 files, 1 folder", texts);
        Assert.Contains("a.txt, b.md, Notes", texts);
        Assert.Contains(_w.P("Mix"), texts);
        Assert.Contains("10 B (10 bytes)", texts);
        Assert.Contains("3 files, 1 folder", texts);
        Assert.Contains("Urgent", texts);
        Assert.Contains("Red", texts);
        _w.Screenshot("properties-several", w);
        w.Close();
    }

    [Fact]
    public void Counting_skips_nothing_and_counts_the_given_items()
    {
        var root = _w.Folder("Count");
        _w.File("Count/1.bin", new string('x', 100));
        _w.File("Count/Sub/2.bin", new string('x', 200));
        _w.File("Count/Sub/Sub2/3.bin", new string('x', 300));
        var loose = _w.File("loose.bin", new string('x', 5));
        Assert.Equal(new FolderTotals(605, 4, 3), PropertiesWindow.Count([root, loose], CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => PropertiesWindow.Count([root], new CancellationToken(true)));
    }
}
