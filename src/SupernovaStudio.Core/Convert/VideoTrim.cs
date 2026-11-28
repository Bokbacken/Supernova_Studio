using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SupernovaStudio.Core.Convert;

/// <summary>
/// Cuts the first N seconds off a video/audio source (used to drop the #VIDEOGAP part). Always re-encodes so the cut
/// is frame-accurate. Only .mp4 and .avi are supported; the output uses generic settings, so run the Convert tab on
/// the result for the firmware format.
/// </summary>
public static class VideoTrim
{
    public static bool IsSupported(string path) =>
        Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".avi", StringComparison.OrdinalIgnoreCase);

    public static string TempPath(string input) =>
        Path.Combine(Path.GetDirectoryName(input) ?? "", Path.GetFileNameWithoutExtension(input) + ".trim" + Path.GetExtension(input));

    public static List<string> BuildArgs(string input, string output, double skipSeconds)
    {
        var a = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error",
            "-ss", skipSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", input,
        };
        if (Path.GetExtension(output).Equals(".avi", StringComparison.OrdinalIgnoreCase))
            a.AddRange(new[] { "-c:v", "mpeg4", "-q:v", "3", "-c:a", "libmp3lame", "-b:a", "192k" });
        else
            a.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
                               "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" });
        a.Add(output);
        return a;
    }

    /// <summary>Writes the trimmed copy to <see cref="TempPath"/>; the caller swaps files. Returns an error text or null.</summary>
    public static async Task<string?> RunAsync(string ffmpeg, string input, double skipSeconds, CancellationToken ct = default)
    {
        if (!IsSupported(input)) return "Bara .mp4 och .avi kan kapas.";
        if (skipSeconds <= 0) return "Inget att kapa (VIDEOGAP måste vara större än 0).";
        string tmp = TempPath(input);
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in BuildArgs(input, tmp, skipSeconds)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p is null) return "Kunde inte starta ffmpeg.";
        using var reg = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        var err = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync(CancellationToken.None);
        if (ct.IsCancellationRequested) { TryDelete(tmp); return "Avbrutet."; }
        if (p.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            TryDelete(tmp);
            return "ffmpeg misslyckades: " + (await err).Trim();
        }
        return null;
    }

    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } }
}
