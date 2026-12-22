using System.IO.Pipes;
using System.Text;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// One Orbit per user. A second start hands its arguments (folders to open; none means "open a window") to the Orbit that
/// is already running and exits, before any UI loads, so opening a folder from outside is quick.
/// </summary>
/// <remarks>
/// The channel is a named pipe that only the same user can connect to. On macOS, .NET pipes are Unix domain sockets: the
/// socket is a short file in the user's temp folder. A listener that crashed leaves nothing on Windows; on macOS it leaves
/// the socket file, which nobody answers (the next start notices that and listens in its place). ORBIT_INSTANCE gives a
/// separate Orbit its own channel, for testing one next to the real one.
/// </remarks>
public static class SingleInstance
{
    private const string Magic = "orbit-args/1";
    private const byte Ack = 1;

    /// <summary>This user's channel name.</summary>
    public static string DefaultName
    {
        get
        {
            var user = new string(Environment.UserName.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').Take(32).ToArray());
            var suffix = Environment.GetEnvironmentVariable("ORBIT_INSTANCE") is { Length: > 0 } x ? "-" + x : "";
            return "orbit-" + user + suffix;
        }
    }

    /// <summary>
    /// Call first in Main. If another Orbit runs for this user, sends it <paramref name="args"/> (relative paths made full
    /// here, since its current folder differs) and returns true: this process should exit. False: start normally.
    /// </summary>
    public static bool TryHandOff(string[] args) => TryHandOff(args, DefaultName);

    /// <inheritdoc cref="TryHandOff(string[])"/>
    public static bool TryHandOff(string[] args, string name, int timeoutMs = 1500)
    {
        if (!SomeoneListens(name)) return false;
        var sent = args.Select(a => a.StartsWith('-') || a.Contains("://") ? a : TryFullPath(a)).ToArray();
        try { return Send(sent, name, timeoutMs).GetAwaiter().GetResult(); }
        catch { return false; }
    }

    private static async Task<bool> Send(string[] args, string name, int timeoutMs)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        await using var client = new NamedPipeClientStream(".", PipeName(name), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(timeout.Token);
        var message = new MemoryStream();
        using (var w = new BinaryWriter(message, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(args.Length);
            foreach (var a in args) w.Write(a);
        }
        // Its length first, so the listener reads exactly one message and never waits on a half-sent one.
        await client.WriteAsync(BitConverter.GetBytes((int)message.Length), timeout.Token);
        await client.WriteAsync(message.ToArray(), timeout.Token);
        await client.FlushAsync(timeout.Token);
        // Only an answer proves it got them: a listener that hangs or went away must not swallow a folder.
        var answer = new byte[1];
        return await client.ReadAsync(answer, timeout.Token) == 1 && answer[0] == Ack;
    }

    /// <summary>
    /// The running Orbit: <paramref name="onArgs"/> gets each later start's arguments, on a background thread (moving to the
    /// UI thread is the caller's job). Dispose to stop listening. If another Orbit already listens, this does nothing.
    /// </summary>
    public static IDisposable Listen(Action<string[]> onArgs) => Listen(onArgs, DefaultName);

    /// <inheritdoc cref="Listen(Action{string[]})"/>
    public static IDisposable Listen(Action<string[]> onArgs, string name)
    {
        var listener = new Listener(name, onArgs);
        listener.Start();
        return listener;
    }

    private static string TryFullPath(string a)
    {
        try { return Path.GetFullPath(a); } catch { return a; }
    }

    /// <summary>
    /// The pipe's name. On Unix a rooted name is used as the socket's path; the user's temp folder (per user on macOS) keeps
    /// it under the 104-character limit for socket paths.
    /// </summary>
    private static string PipeName(string name) => OperatingSystem.IsWindows() ? name : Path.Combine(Path.GetTempPath(), name + ".sock");

    /// <summary>
    /// A quick check before connecting, so a normal start doesn't wait for a timeout. Windows: the listener holds a named
    /// mutex, gone with its process. Unix: the socket file (a stale one fails to connect and is replaced by the next listener).
    /// </summary>
    private static bool SomeoneListens(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!Mutex.TryOpenExisting(MutexName(name), out var m)) return false;
            m.Dispose();
            return true;
        }
        return File.Exists(PipeName(name));
    }

    private static string MutexName(string name) => @"Local\" + name;

    private sealed class Listener(string name, Action<string[]> onArgs) : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private Mutex? _mutex;

        public void Start()
        {
            NamedPipeServerStream first;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    _mutex = new Mutex(false, MutexName(name), out var created);
                    if (!created) { _mutex.Dispose(); _mutex = null; return; } // another Orbit listens
                }
                // FirstPipeInstance on Windows: fail rather than share the name with another Orbit. Not on Unix, where it
                // would also refuse to replace a crashed listener's socket file.
                first = Create(OperatingSystem.IsWindows() ? PipeOptions.FirstPipeInstance : PipeOptions.None);
            }
            catch
            {
                _mutex?.Dispose();
                _mutex = null;
                return;
            }
            _ = Task.Run(() => Loop(first));
        }

        private NamedPipeServerStream Create(PipeOptions extra) =>
            new(PipeName(name), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | extra);

        private async Task Loop(NamedPipeServerStream server)
        {
            var ct = _cts.Token;
            while (!ct.IsCancellationRequested)
            {
                try { await server.WaitForConnectionAsync(ct); }
                catch
                {
                    await server.DisposeAsync();
                    if (ct.IsCancellationRequested) return;
                    try { server = Create(PipeOptions.None); } catch { return; }
                    continue;
                }
                // The next one listens before this one is handled, so there's never a moment with nobody listening.
                NamedPipeServerStream? next = null;
                try { next = Create(PipeOptions.None); } catch { /* can't listen any more: handle this one, then stop */ }
                var connected = server;
                _ = Task.Run(() => Handle(connected, ct));
                if (next == null) return;
                server = next;
            }
            await server.DisposeAsync();
        }

        private async Task Handle(NamedPipeServerStream server, CancellationToken ct)
        {
            await using var _ = server;
            string[] args;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(5000);
                var length = new byte[4];
                await server.ReadExactlyAsync(length, timeout.Token);
                var n = BitConverter.ToInt32(length);
                if (n is < 0 or > 1 << 20) return;
                var message = new byte[n];
                await server.ReadExactlyAsync(message, timeout.Token);
                args = Parse(message) ?? throw new InvalidDataException();
                await server.WriteAsync(new[] { Ack }, timeout.Token);
                await server.FlushAsync(timeout.Token);
            }
            catch { return; } // something else knocked, or it gave up: nothing to do
            try { onArgs(args); } catch { /* the app's handler failed: keep listening */ }
        }

        private static string[]? Parse(byte[] message)
        {
            using var r = new BinaryReader(new MemoryStream(message), Encoding.UTF8);
            if (r.ReadString() != Magic) return null;
            var n = r.ReadInt32();
            if (n is < 0 or > 10_000) return null;
            var list = new string[n];
            for (var i = 0; i < n; i++) list[i] = r.ReadString();
            return list;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _mutex?.Dispose();
            _mutex = null;
        }
    }
}
