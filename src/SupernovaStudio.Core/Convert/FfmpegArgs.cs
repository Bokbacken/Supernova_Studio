using System.Globalization;

namespace SupernovaStudio.Core.Convert;

/// <summary>
/// ffmpeg/ffprobe argument lists identical to tools/supernova_convert.ps1. Pass them through
/// ProcessStartInfo.ArgumentList (no manual quoting). This is the format contract against the firmware repo.
/// </summary>
public static class FfmpegArgs
{
    private static string I(int v) => v.ToString(CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> ProbeBitrate(string videoPath) => new[]
    {
        "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=bit_rate:format=bit_rate", "-of", "json", videoPath,
    };

    public static IReadOnlyList<string> Probe(string videoPath) => new[]
    {
        "-v", "error", "-select_streams", "v:0",
        "-show_entries", "stream=width,height,sample_aspect_ratio:stream_side_data=rotation",
        "-of", "json", videoPath,
    };

    public static string AviFilter(VideoLayout l, AviAspectMode mode = AviAspectMode.Fit) => mode switch
    {
        AviAspectMode.Fill => $"scale={I(l.CanvasWidth)}:{I(l.CanvasHeight)}:force_original_aspect_ratio=increase:flags=lanczos,crop={I(l.CanvasWidth)}:{I(l.CanvasHeight)},setsar=1",
        AviAspectMode.Stretch => $"scale={I(l.CanvasWidth)}:{I(l.CanvasHeight)}:flags=lanczos,setsar=1",
        _ => FitFilter(l),
    };

    private static string FitFilter(VideoLayout l) =>
        $"scale={I(l.ContentWidth)}:{I(l.ContentHeight)}:flags=lanczos," +
        $"pad={I(l.CanvasWidth)}:{I(l.CanvasHeight)}:({I(l.CanvasWidth)}-iw)/2:({I(l.CanvasHeight)}-ih)/2:black,setsar=1";

    /// <summary>MJPEG + MP3 AVI for local playback on the device.</summary>
    public static IReadOnlyList<string> Avi(string input, string output, VideoLayout layout, ConvertOptions o, AviAspectMode? mode = null) => WithHw(o, new[]
    {
        "-y", "-v", "error", "-i", input, "-vf", AviFilter(layout, mode ?? o.AviAspect), "-r", I(o.Fps), "-c:v", "mjpeg", "-pix_fmt", "yuvj420p",
        "-q:v", I(o.Quality), "-c:a", "libmp3lame", "-b:a", o.AviLightAudio ? "64k" : $"{I(o.AudioKbps)}k", "-ar", o.AviLightAudio ? "32000" : "44100", "-ac", o.AviLightAudio ? "1" : "2", output,
    });

    /// <summary>Height capped without upscaling, width from the display aspect ratio, both even (the backslash is ffmpeg filter escaping).</summary>
    public static string Mp4Filter(ConvertOptions o)
    {
        if (o.WebAspect == WebAspectMode.Keep) return KeepFilter(o);
        int h = o.WebHeight / 2 * 2;
        int w = (int)((long)h * 16 / 9 / 2) * 2;
        // Square the pixels first (apply SAR), then fit (Pad16x9) or cover (Crop16x9) the 16:9 frame.
        string square = "scale=trunc(iw*sar/2)*2:ih";
        if (o.NoUpscale)
        {
            // Frame = smallest 16:9 around the source (pad) or largest 16:9 inside it (crop), then only ever scaled down.
            string frame = o.WebAspect == WebAspectMode.Pad16x9
                ? "pad=w=trunc(max(iw\\,ih*16/9)/2)*2:h=trunc(max(ih\\,iw*9/16)/2)*2:x=(ow-iw)/2:y=(oh-ih)/2:color=black"
                : "crop=w=trunc(min(iw\\,ih*16/9)/2)*2:h=trunc(min(ih\\,iw*9/16)/2)*2";
            return $"{square},{frame},scale=w=min(iw\\,{I(w)}):h=min(ih\\,{I(h)}):flags=lanczos,setsar=1";
        }
        return o.WebAspect == WebAspectMode.Pad16x9
            ? $"{square},scale={I(w)}:{I(h)}:force_original_aspect_ratio=decrease:flags=lanczos,pad={I(w)}:{I(h)}:(ow-iw)/2:(oh-ih)/2:black,setsar=1"
            : $"{square},scale={I(w)}:{I(h)}:force_original_aspect_ratio=increase:flags=lanczos,crop={I(w)}:{I(h)},setsar=1";
    }

    /// <summary>Same job without hardware acceleration: drops -hwaccel and swaps h264_qsv for libx264.</summary>
    public static List<string> SoftwareFallback(IEnumerable<string> args)
    {
        var l = args.ToList();
        int h = l.IndexOf("-hwaccel");
        if (h >= 0) l.RemoveRange(h, 2);
        int q = l.IndexOf("h264_qsv");
        if (q >= 0)
        {
            l[q] = "libx264";
            l[q + 1] = "-preset";
            l[q + 2] = "medium";
            int bv = l.IndexOf("-b:v"); l[bv] = "-crf"; l[bv + 1] = "23";
        }
        return l;
    }

    private static IReadOnlyList<string> WithHw(ConvertOptions o, string[] a)
    {
        if (!o.HwDecode) return a;
        var l = a.ToList();
        l.InsertRange(l.IndexOf("-i"), new[] { "-hwaccel", "auto" });
        return l;
    }

    private static string KeepFilter(ConvertOptions o) =>
        $"scale=w=trunc(min(ih\\,{I(o.WebHeight)})*dar/2)*2:h=trunc(min(ih\\,{I(o.WebHeight)})/2)*2:flags=lanczos,setsar=1";

    /// <summary>H.264 High + AAC web MP4, faststart.</summary>
    public static IReadOnlyList<string> Mp4(string input, string output, ConvertOptions o) => WithHw(o, new[]
    {
        "-y", "-v", "error", "-i", input, "-vf", Mp4Filter(o), "-c:v", o.Mp4Qsv ? "h264_qsv" : "libx264", o.Mp4Qsv ? "-look_ahead" : "-preset", o.Mp4Qsv ? "0" : "medium",
        "-profile:v", "high", "-pix_fmt", "yuv420p", o.Mp4Qsv ? "-b:v" : "-crf", o.Mp4Qsv ? $"{I(o.WebKbps)}k" : "23", "-maxrate", $"{I(o.WebKbps)}k", "-bufsize", $"{I(o.WebKbps * 2)}k",
        "-c:a", "aac", "-b:a", $"{I(o.WebAudioKbps)}k", "-ar", "44100", "-ac", "2", "-movflags", "+faststart", output,
    });
}
