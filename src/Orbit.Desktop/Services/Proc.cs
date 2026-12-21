using System.Diagnostics;

namespace Orbit.Desktop.Services;

internal static class Proc
{
    /// <summary>Starts a program without waiting and without a console window. Arguments are passed as a list, never through a shell.</summary>
    public static void Start(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi);
        if (p == null) return;
        // Drain output so a chatty tool (qlmanage) can't block on a full pipe.
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => p.Dispose();
    }

    public static void ShellOpen(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}
