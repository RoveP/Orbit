using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Orbit.Desktop.Services.Archives;

/// <summary>
/// The system's bsdtar (libarchive), which reads and writes the formats that aren't zip: Windows 10 1803 and later ship it
/// as System32\tar.exe, macOS as /usr/bin/tar. Both are the same program, so they behave alike.
/// </summary>
internal static partial class Tar
{
    static Tar() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Executable =>
        OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe")
        : File.Exists("/usr/bin/bsdtar") ? "/usr/bin/bsdtar" // Linux with libarchive-tools; its tar is GNU tar, which can't do 7z
        : "/usr/bin/tar";

    /// <summary>
    /// Windows' tar.exe takes its arguments and prints names in the ANSI code page (Encoding 0 once code pages are
    /// registered); elsewhere it's UTF-8, which <see cref="RunAsync"/> asks for with LC_ALL.
    /// </summary>
    private static Encoding TextEncoding => OperatingSystem.IsWindows() ? Encoding.GetEncoding(0) : new UTF8Encoding(false);

    /// <summary>
    /// False when Windows' tar.exe would get <paramref name="s"/> garbled: a name with letters outside the system's code page
    /// ("日本" on a Western system) reaches it as "??", and 3.8.9 even crashes when it meets such a name in a folder it compresses.
    /// </summary>
    public static bool CanPass(string s)
    {
        if (!OperatingSystem.IsWindows()) return true;
        var strict = Encoding.GetEncoding(0, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try { return strict.GetString(strict.GetBytes(s)) == s; }
        catch (EncoderFallbackException) { return false; }
    }

    /// <summary>
    /// Runs tar and returns what it printed. Killed when <paramref name="ct"/> is cancelled. Failures become an
    /// <see cref="ArchiveException"/> about <paramref name="archive"/>.
    /// </summary>
    public static async Task<string> RunAsync(IReadOnlyList<string> args, string archive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = Path.GetFileName(archive);
        if (args.FirstOrDefault(a => !CanPass(a)) is { } bad)
            throw new ArchiveException($"Windows' tar can't work with “{name}”: “{bad}” has letters outside your system's language. ZIP files don't have this problem.");

        var psi = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = TextEncoding,
            StandardErrorEncoding = TextEncoding,
        };
        // An app started from Finder has no LANG: tar would then escape every non-ASCII letter in names as \ooo.
        if (!OperatingSystem.IsWindows()) psi.Environment["LC_ALL"] = "en_US.UTF-8";
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process p;
        try { p = Process.Start(psi) ?? throw new Win32Exception(); }
        catch (Win32Exception e)
        {
            throw new ArchiveException($"Orbit uses the system's tar ({Executable}) to open “{name}”, and couldn't start it.", e);
        }
        using (p)
        {
            // Read both streams at once: tar blocks when a pipe nobody reads fills up.
            var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
            try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            var stdout = await output.ConfigureAwait(false);
            var stderr = (await error.ConfigureAwait(false)).Trim();
            if (p.ExitCode != 0) throw Failure(name, p.ExitCode, stderr);
            return stdout;
        }
    }

    /// <summary>Turns tar's complaint into something a person can act on.</summary>
    private static ArchiveException Failure(string name, int exitCode, string stderr)
    {
        bool Says(string s) => stderr.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Says("passphrase") || Says("encrypt") || Says("password"))
            return new ArchiveException($"“{name}” is password-protected. Orbit can't open password-protected archives.");
        if (Says("unrecognized archive format") || Says("not supported") || Says("unsupported"))
            return new ArchiveException($"Orbit can't read “{name}”: it's damaged, or a kind of archive the system's tar doesn't know.");
        if (Says("unreadable filename"))
            return new ArchiveException($"Windows' tar can't read the names in “{name}”: they have letters outside your system's language.");
        // Windows reports a crash as an NTSTATUS (0xC0000005 is negative as an int); a signal shows as 128 + its number.
        if (exitCode < 0 || exitCode > 128)
            return new ArchiveException($"The system's tar stopped unexpectedly while working on “{name}”."
                                        + (OperatingSystem.IsWindows() ? " Windows' tar does this with names in other alphabets; ZIP files don't have this problem." : ""));
        var first = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        first = first == null ? $"tar failed ({exitCode})." : Regex.Replace(first, @"^(bsd)?tar(\.exe)?:\s*", "");
        return new ArchiveException($"Couldn't work with “{name}”: {first}");
    }

    // ---------- listing ----------

    /// <summary>A raw entry as tar names it: maybe with "./" or a trailing '/'.</summary>
    public sealed record Line(string Name, bool IsFolder, long Size, DateTime? Modified);

    // "-rw-r--r--  0 user group   1234 Dec 21 08:12 path/inside" (or "Dec 21  2023" for older dates)
    [GeneratedRegex(@"^(?<type>\S)\S*\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+(?<month>\S+)\s+(?<day>\d{1,2})\s+(?<when>\d{1,2}:\d{2}|\d{4})\s(?<name>.+)$")]
    private static partial Regex ListLine();

    public static async Task<List<Line>> ListAsync(string archive, CancellationToken ct)
    {
        var output = await RunAsync(["-tvf", archive], archive, ct).ConfigureAwait(false);
        var list = new List<Line>();
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = ListLine().Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var type = m.Groups["type"].Value;
            var name = m.Groups["name"].Value;
            var link = type == "l" ? name.IndexOf(" -> ", StringComparison.Ordinal) : type == "h" ? name.IndexOf(" link to ", StringComparison.Ordinal) : -1;
            if (link > 0) name = name[..link];
            list.Add(new Line(name, type == "d", long.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture),
                Date(m.Groups["month"].Value, m.Groups["day"].Value, m.Groups["when"].Value)));
        }
        return list;
    }

    /// <summary>
    /// The date in a listing, like ls prints it: a time for the last six months, else a year. The month is abbreviated in
    /// the user's language on Windows ("des" in Norwegian), in English on macOS (LC_ALL). Null when it can't be read.
    /// </summary>
    private static DateTime? Date(string month, string day, string when)
    {
        var mon = MonthOf(month);
        if (mon == 0 || !int.TryParse(day, out var d)) return null;
        try
        {
            if (when.Contains(':'))
            {
                var parts = when.Split(':');
                var now = DateTime.Now;
                var date = new DateTime(now.Year, mon, d, int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), 0, DateTimeKind.Local);
                return date > now.AddDays(1) ? date.AddYears(-1) : date;
            }
            return new DateTime(int.Parse(when, CultureInfo.InvariantCulture), mon, d, 0, 0, 0, DateTimeKind.Local);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static int MonthOf(string s)
    {
        s = s.Trim('.');
        foreach (var culture in new[] { CultureInfo.CurrentCulture, CultureInfo.InvariantCulture })
        {
            var names = culture.DateTimeFormat.AbbreviatedMonthNames;
            for (var i = 0; i < 12; i++)
                if (names[i].Trim('.').Equals(s, StringComparison.CurrentCultureIgnoreCase)) return i + 1;
        }
        return 0;
    }
}
