using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Orbit.Core;

public sealed record EverythingResult(int TotalCount, List<FileEntry> Items)
{
    /// <summary>Sizes as Everything reported them, folders included (-1 when not indexed).</summary>
    public List<long> RawSizes { get; init; } = [];
}

/// <summary>
/// Windows only. Talks to a running Everything (voidtools) instance over its WM_COPYDATA protocol (QUERY2).
/// Owns a hidden message-only window on its own thread to receive replies, so it works from WPF and console apps alike.
/// </summary>
public sealed class EverythingClient : IDisposable
{
    private const string IpcClass = "EVERYTHING_TASKBAR_NOTIFICATION";
    private const int WM_COPYDATA = 0x004A;
    private const int WM_CLOSE = 0x0010;
    private const int COPYDATA_QUERY2W = 18;

    private const uint REQ_NAME = 0x1, REQ_PATH = 0x2, REQ_SIZE = 0x10, REQ_DATE_CREATED = 0x20,
        REQ_DATE_MODIFIED = 0x40, REQ_ATTRIBUTES = 0x100;
    private const uint Requested = REQ_NAME | REQ_PATH | REQ_SIZE | REQ_DATE_CREATED | REQ_DATE_MODIFIED | REQ_ATTRIBUTES;

    private readonly ConcurrentDictionary<int, TaskCompletionSource<EverythingResult>> _pending = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private IntPtr _hwnd;
    private WndProc? _proc; // keep delegate alive
    private int _nextId = 0x1000;

    public static bool IsRunning => OperatingSystem.IsWindows() && FindWindowW(IpcClass, null) != IntPtr.Zero;

    private static readonly object StartLock = new();

    /// <summary>
    /// True when Everything is running. If it isn't but is installed, starts it in the background (tray only, like at
    /// sign-in) and waits up to <paramref name="wait"/> for it to answer. Blocks, so call it off the UI thread.
    /// </summary>
    public static bool EnsureRunning(TimeSpan wait)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (IsRunning) return true;
        lock (StartLock)
        {
            if (IsRunning) return true;
            if (FindExe() is not { } exe) return false;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "-startup") { UseShellExecute = false }); }
            catch { return false; }
            var until = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(100);
                if (IsRunning) return true;
            }
            return IsRunning;
        }
    }

    /// <summary>Where Everything.exe is installed, newest install first, or null.</summary>
    public static string? FindExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string?[] candidates =
        [
            AppPath(Microsoft.Win32.Registry.CurrentUser), AppPath(Microsoft.Win32.Registry.LocalMachine),
            Path.Combine(pf, "Everything", "Everything.exe"), Path.Combine(pf, "Everything 1.5a", "Everything64.exe"),
            Path.Combine(pf, "Everything 1.5a", "Everything.exe"), Path.Combine(local, "Programs", "Everything", "Everything.exe"),
            Path.Combine(pf86, "Everything", "Everything.exe"),
        ];
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c));

        static string? AppPath(Microsoft.Win32.RegistryKey root)
        {
            try
            {
                using var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Everything.exe");
                return (k?.GetValue(null) as string)?.Trim('"');
            }
            catch { return null; }
        }
    }

    public EverythingClient()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Everything only runs on Windows.");
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "Everything IPC" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    /// <summary>Sizes of the folders directly inside <paramref name="folder"/>, where Everything has indexed them.</summary>
    public async Task<Dictionary<string, long>> FolderSizesAsync(string folder, CancellationToken ct = default)
    {
        var r = await SearchAsync($"folder: parent:\"{folder.TrimEnd('\\')}\"", 100_000, ct);
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < r.Items.Count; i++)
            if (r.RawSizes.Count > i && r.RawSizes[i] > 0) /* 0 also means "folder sizes not indexed" */ map[r.Items[i].FullPath.TrimEnd('\\')] = r.RawSizes[i];
        return map;
    }

    /// <summary>Runs an Everything search (full Everything syntax). Throws if Everything is not running.</summary>
    public Task<EverythingResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default)
    {
        var target = FindWindowW(IpcClass, null);
        if (target == IntPtr.Zero) throw new InvalidOperationException("Everything is not running.");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<EverythingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        // EVERYTHING_IPC_QUERY2: 7 DWORDs followed by the null-terminated UTF-16 search string.
        var strBytes = (query.Length + 1) * 2;
        var size = 28 + strBytes;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buf, 0, (int)_hwnd);      // reply_hwnd
            Marshal.WriteInt32(buf, 4, id);              // reply_copydata_message
            Marshal.WriteInt32(buf, 8, 0);               // search_flags
            Marshal.WriteInt32(buf, 12, 0);              // offset
            Marshal.WriteInt32(buf, 16, maxResults);     // max_results
            Marshal.WriteInt32(buf, 20, (int)Requested); // request_flags
            Marshal.WriteInt32(buf, 24, 1);              // sort: name ascending
            var chars = (query + "\0").ToCharArray();
            Marshal.Copy(chars, 0, buf + 28, chars.Length);

            var cds = new COPYDATASTRUCT { dwData = COPYDATA_QUERY2W, cbData = size, lpData = buf };
            if (SendMessageW(target, WM_COPYDATA, _hwnd, ref cds) == IntPtr.Zero)
            {
                _pending.TryRemove(id, out _);
                throw new InvalidOperationException("Everything rejected the query.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var reg = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token).Token.Register(() =>
        {
            if (_pending.TryRemove(id, out var t))
                t.TrySetException(ct.IsCancellationRequested ? new OperationCanceledException(ct) : new TimeoutException("Everything did not answer."));
        });
        tcs.Task.ContinueWith(_ => { reg.Dispose(); timeout.Dispose(); }, TaskScheduler.Default);
        return tcs.Task;
    }

    private IntPtr Proc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_COPYDATA)
        {
            var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
            var id = (int)cds.dwData;
            if (_pending.TryRemove(id, out var tcs))
            {
                try { tcs.TrySetResult(ParseList2(cds.lpData)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                return 1;
            }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static unsafe EverythingResult ParseList2(IntPtr data)
    {
        var b = (byte*)data;
        var total = *(int*)b;
        var count = *(int*)(b + 4);
        var flags = *(uint*)(b + 12);
        var items = new List<FileEntry>(count);
        var raw = new List<long>(count);
        var itemArr = b + 20;
        for (var i = 0; i < count; i++)
        {
            var itemFlags = *(uint*)(itemArr + i * 8);
            var p = b + *(uint*)(itemArr + i * 8 + 4);
            string name = "", path = "";
            long size = -1, created = 0, modified = 0;
            uint attrs = 0;
            if ((flags & REQ_NAME) != 0) name = ReadStr(ref p);
            if ((flags & REQ_PATH) != 0) path = ReadStr(ref p);
            if ((flags & REQ_SIZE) != 0) { size = Unaligned<long>(p); p += 8; }
            if ((flags & REQ_DATE_CREATED) != 0) { created = Unaligned<long>(p); p += 8; }
            if ((flags & REQ_DATE_MODIFIED) != 0) { modified = Unaligned<long>(p); p += 8; }
            if ((flags & REQ_ATTRIBUTES) != 0) { attrs = Unaligned<uint>(p); p += 4; }

            var isDir = (itemFlags & 1) != 0 || (itemFlags & 2) != 0;
            var full = path.Length == 0 ? name : Path.Combine(path, name);
            if ((itemFlags & 2) != 0 && !full.EndsWith('\\')) full += "\\";
            raw.Add(size);
            items.Add(new FileEntry(full, name, isDir, isDir ? -1 : size,
                ToDate(modified), ToDate(created), (FileAttributes)attrs | (isDir ? FileAttributes.Directory : 0), default));
        }
        return new EverythingResult(total, items) { RawSizes = raw };

        static string ReadStr(ref byte* p)
        {
            var len = (int)Unaligned<uint>(p);
            p += 4;
            var s = new string((char*)p, 0, len);
            p += (len + 1) * 2;
            return s;
        }
        static T Unaligned<T>(byte* p) where T : unmanaged => System.Runtime.CompilerServices.Unsafe.ReadUnaligned<T>(p);
        static DateTime ToDate(long ft)
        {
            if (ft <= 0 || ft == -1) return DateTime.MinValue;
            try { return DateTime.FromFileTime(ft); } catch { return DateTime.MinValue; }
        }
    }

    private void MessageLoop()
    {
        _proc = Proc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = "Orbit.EverythingReply." + Environment.ProcessId + "." + GetHashCode(),
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, wc.lpszClassName, "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _ready.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        foreach (var p in _pending.Values) p.TrySetCanceled();
    }

    // ---------- interop ----------

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public IntPtr hInstance; public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageW(IntPtr h, int msg, IntPtr w, ref COPYDATASTRUCT l);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
}
