using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Orbit.Desktop.Services;

/// <summary>Pixel size and length of a picture, video or sound, from the file itself or as Spotlight knows them (macOS).</summary>
public static partial class MediaFacts
{
    public sealed record Facts(int Width, int Height, TimeSpan? Duration);

    [GeneratedRegex(@"^(\w+)\s+= ([\d.]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();

    public static async Task<Facts?> GetAsync(string path, CancellationToken ct)
    {
        // Common picture formats say it themselves; it works for new files and temporary copies too.
        try
        {
            var size = await Task.Run(() =>
            {
                using var codec = SkiaSharp.SKCodec.Create(path);
                if (codec == null) return (0, 0);
                var turned = (int)codec.EncodedOrigin >= 5; // a photo taken with the camera on its side
                return turned ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
            }, ct);
            if (size.Item1 > 0) return new Facts(size.Item1, size.Item2, null);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* not a picture Skia knows */ }
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/mdls") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-name", "kMDItemPixelWidth", "-name", "kMDItemPixelHeight", "-name", "kMDItemDurationSeconds", path }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
            var text = await p.StandardOutput.ReadToEndAsync(ct);
            var v = Line().Matches(text).ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            return new Facts((int)v.GetValueOrDefault("kMDItemPixelWidth"), (int)v.GetValueOrDefault("kMDItemPixelHeight"),
                v.TryGetValue("kMDItemDurationSeconds", out var s) ? TimeSpan.FromSeconds(s) : null);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
