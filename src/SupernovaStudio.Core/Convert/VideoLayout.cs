using System.Text.Json;
using System.Text.RegularExpressions;

namespace SupernovaStudio.Core.Convert;

/// <summary>How the AVI for the device uses the video area. Fit = script behaviour (letterbox, whole picture kept).</summary>
public enum AviAspectMode { Fit, Fill, Stretch }

/// <summary>Web MP4 shape. Keep = script behaviour (source display aspect, no upscale).</summary>
public enum WebAspectMode { Keep, Pad16x9, Crop16x9 }

/// <summary>Conversion settings; defaults equal the parameters of tools/supernova_convert.ps1.</summary>
public sealed record ConvertOptions
{
    /// <summary>Video area WxH below the header on the 800x480 P4_43 (script: -Area).</summary>
    public int AreaWidth { get; init; } = 800;
    public int AreaHeight { get; init; } = 420;
    public int Fps { get; init; } = 15;
    /// <summary>MJPEG -q:v, lower = better/larger.</summary>
    public int Quality { get; init; } = 10;
    public int AudioKbps { get; init; } = 160;
    public int Jobs { get; init; } = 2;
    /// <summary>Small AVI audio for the device (mono, 32 kHz, 64k) instead of stereo 44.1 kHz AudioKbps. Off = script behaviour.</summary>
    public bool AviLightAudio { get; init; }
    /// <summary>Fit keeps the whole picture with black bars, Fill crops to cover the area, Stretch ignores aspect.</summary>
    public AviAspectMode AviAspect { get; init; } = AviAspectMode.Fit;
    public WebAspectMode WebAspect { get; init; } = WebAspectMode.Keep;
    /// <summary>Never enlarge small videos (AVI keeps the source size, web MP4 only pads or crops). Off = script behaviour.</summary>
    public bool NoUpscale { get; init; }
    /// <summary>Try ffmpeg hardware decoding of the source (-hwaccel auto); the runner retries in software on failure.</summary>
    public bool HwDecode { get; init; }
    /// <summary>Encode the web MP4 with Intel Quick Sync (h264_qsv); the runner retries with libx264 on failure.</summary>
    public bool Mp4Qsv { get; init; }
    /// <summary>Redo existing web MP4s that are larger than the current NoUpscale rules would produce (needs NoUpscale).</summary>
    public bool RepairUpscaled { get; init; }
    public bool WebMp4 { get; init; }
    public bool Mp4Only { get; init; }
    public int WebHeight { get; init; } = 720;
    public int WebKbps { get; init; } = 2500;
    /// <summary>AAC bitrate of the web MP4 (the AVI keeps AudioKbps). 128k is plenty for streaming.</summary>
    public int WebAudioKbps { get; init; } = 128;
    public bool Force { get; init; }
    public bool DryRun { get; init; }
}

/// <summary>Source video size after sample aspect ratio and rotation, as Get-VideoSize in the script.</summary>
public readonly record struct VideoSize(int Width, int Height);

/// <summary>Content size and 16-aligned canvas size (Get-Layout in the script).</summary>
public readonly record struct VideoLayout(int ContentWidth, int ContentHeight, int CanvasWidth, int CanvasHeight);

public static partial class VideoLayoutCalculator
{
    /// <summary>
    /// Content keeps the aspect ratio (even size); the canvas is the 16-aligned frame, padded with black
    /// (the hardware JPEG decoder needs 16-pixel multiples).
    /// </summary>
    /// <summary>The AVI mode actually used: with NoUpscale, Fill/Stretch fall back to Fit when they would enlarge the source.</summary>
    public static AviAspectMode EffectiveMode(VideoSize source, ConvertOptions o)
    {
        if (!o.NoUpscale || o.AviAspect == AviAspectMode.Fit) return o.AviAspect;
        int boxW = o.AreaWidth / 16 * 16, boxH = o.AreaHeight / 16 * 16;
        bool enlarges = o.AviAspect == AviAspectMode.Stretch
            ? source.Width < boxW || source.Height < boxH
            : Math.Max((double)boxW / source.Width, (double)boxH / source.Height) > 1;
        return enlarges ? AviAspectMode.Fit : o.AviAspect;
    }

    public static VideoLayout Calculate(VideoSize source, ConvertOptions o) =>
        Calculate(source, o.AreaWidth, o.AreaHeight, EffectiveMode(source, o), o.NoUpscale);

    public static VideoLayout Calculate(VideoSize source, int areaW, int areaH, AviAspectMode mode = AviAspectMode.Fit, bool noUpscale = false)
    {
        if (source.Width <= 0 || source.Height <= 0) throw new ArgumentOutOfRangeException(nameof(source));
        int boxW = areaW / 16 * 16;
        int boxH = areaH / 16 * 16;
        if (mode != AviAspectMode.Fit) return new VideoLayout(boxW, boxH, boxW, boxH);
        double scale = Math.Min((double)boxW / source.Width, (double)boxH / source.Height);
        if (noUpscale) scale = Math.Min(scale, 1.0);
        int cw = Math.Max(2, (int)Math.Floor(source.Width * scale / 2) * 2);
        int ch = Math.Max(2, (int)Math.Floor(source.Height * scale / 2) * 2);
        int vw = Math.Min(boxW, (int)Math.Ceiling(cw / 16.0) * 16);
        int vh = Math.Min(boxH, (int)Math.Ceiling(ch / 16.0) * 16);
        return new VideoLayout(cw, ch, vw, vh);
    }

    /// <summary>
    /// Parses ffprobe -of json output. Returns null when there is no video stream. SAR is applied to the
    /// width, rotation of +-90 degrees swaps width and height, and the result is rounded (as the script).
    /// </summary>
    /// <summary>Web MP4 size the current options produce for a source (display size, SAR applied). Mirrors Mp4Filter.</summary>
    public static VideoSize ExpectedMp4(VideoSize s, ConvertOptions o)
    {
        int w0 = s.Width / 2 * 2, h0 = s.Height;
        int maxH = o.WebHeight / 2 * 2, maxW = (int)((long)maxH * 16 / 9 / 2) * 2;
        if (o.WebAspect == WebAspectMode.Keep)
        {
            int h = Math.Min(h0, o.WebHeight) / 2 * 2;
            return new VideoSize((int)((long)Math.Min(h0, o.WebHeight) * w0 / h0 / 2) * 2, h);
        }
        int fw, fh;
        if (o.WebAspect == WebAspectMode.Pad16x9) { fw = (int)(Math.Max(w0, h0 * 16.0 / 9) / 2) * 2; fh = (int)(Math.Max(h0, w0 * 9.0 / 16) / 2) * 2; }
        else { fw = (int)(Math.Min(w0, h0 * 16.0 / 9) / 2) * 2; fh = (int)(Math.Min(h0, w0 * 9.0 / 16) / 2) * 2; }
        return new VideoSize(Math.Min(fw, maxW), Math.Min(fh, maxH));
    }

    /// <summary>Video bitrate in kbit/s from ffprobe (stream, else container); null when unknown.</summary>
    public static int? ParseBitrateKbps(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("streams", out var st) && st.GetArrayLength() > 0 && ReadRate(st[0]) is { } v) return v;
            if (doc.RootElement.TryGetProperty("format", out var f) && ReadRate(f) is { } c) return c;
        }
        catch (JsonException) { }
        return null;
    }

    private static int? ReadRate(JsonElement e) =>
        e.TryGetProperty("bit_rate", out var b) && long.TryParse(b.GetString(), out long bps) && bps > 0 ? (int)(bps / 1000) : null;

    public static VideoSize? ParseProbe(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0) return null;
        var s = streams[0];
        double w = s.GetProperty("width").GetDouble();
        double h = s.GetProperty("height").GetDouble();
        if (s.TryGetProperty("sample_aspect_ratio", out var sarEl) && sarEl.ValueKind == JsonValueKind.String)
        {
            var m = SarRegex().Match(sarEl.GetString()!);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int num) && int.TryParse(m.Groups[2].Value, out int den) && num > 0 && den > 0)
                w = w * num / den;
        }
        if (s.TryGetProperty("side_data_list", out var sd))
        {
            foreach (var item in sd.EnumerateArray())
            {
                if (item.TryGetProperty("rotation", out var rot) && rot.ValueKind == JsonValueKind.Number &&
                    Math.Abs((int)Math.Round(rot.GetDouble())) % 180 == 90)
                    (w, h) = (h, w);
            }
        }
        return new VideoSize((int)Math.Round(w), (int)Math.Round(h));
    }

    [GeneratedRegex(@"^(\d+):(\d+)$")]
    private static partial Regex SarRegex();
}
