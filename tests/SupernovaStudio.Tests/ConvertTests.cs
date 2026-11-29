using SupernovaStudio.Core.Convert;

namespace SupernovaStudio.Tests;

public class ConvertTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss_" + Guid.NewGuid().ToString("N"));
    public ConvertTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() => Directory.Delete(_tmp, true);

    // Expected values produced by running Get-Layout from tools/supernova_convert.ps1 (-Area 800x420).
    [Theory]
    [InlineData(1920, 1080, 738, 416, 752, 416)]
    [InlineData(1280, 720, 738, 414, 752, 416)]
    [InlineData(640, 480, 554, 416, 560, 416)]
    [InlineData(720, 576, 520, 416, 528, 416)]
    [InlineData(1080, 1920, 234, 416, 240, 416)]
    [InlineData(1000, 1000, 416, 416, 416, 416)]
    [InlineData(320, 240, 554, 416, 560, 416)]
    [InlineData(853, 480, 738, 416, 752, 416)]
    [InlineData(1440, 1080, 554, 416, 560, 416)]
    [InlineData(2560, 1080, 800, 336, 800, 336)]
    [InlineData(100, 3, 800, 24, 800, 32)]
    [InlineData(1, 1, 416, 416, 416, 416)]
    public void LayoutMatchesScript(int sw, int sh, int cw, int ch, int vw, int vh) =>
        Assert.Equal(new VideoLayout(cw, ch, vw, vh), VideoLayoutCalculator.Calculate(new VideoSize(sw, sh), 800, 420));

    [Fact]
    public void ProbeAppliesSarAndRotation()
    {
        Assert.Equal(new VideoSize(1047, 576),
            VideoLayoutCalculator.ParseProbe("""{"streams":[{"width":720,"height":576,"sample_aspect_ratio":"16:11"}]}"""));
        Assert.Equal(new VideoSize(1080, 1920),
            VideoLayoutCalculator.ParseProbe("""{"streams":[{"width":1920,"height":1080,"sample_aspect_ratio":"1:1","side_data_list":[{"rotation":-90}]}]}"""));
        Assert.Equal(new VideoSize(640, 360),
            VideoLayoutCalculator.ParseProbe("""{"streams":[{"width":640,"height":360,"sample_aspect_ratio":"0:1"}]}"""));
        Assert.Null(VideoLayoutCalculator.ParseProbe("""{"streams":[]}"""));
    }

    [Fact]
    public void AviArgsMatchScript()
    {
        var o = new ConvertOptions();
        var l = VideoLayoutCalculator.Calculate(new VideoSize(1920, 1080), 800, 420);
        Assert.Equal(new[]
        {
            "-y", "-v", "error", "-i", "in.mkv",
            "-vf", "scale=738:416:flags=lanczos,pad=752:416:(752-iw)/2:(416-ih)/2:black,setsar=1",
            "-r", "15", "-c:v", "mjpeg", "-pix_fmt", "yuvj420p", "-q:v", "10",
            "-c:a", "libmp3lame", "-b:a", "160k", "-ar", "44100", "-ac", "2", "out.avi",
        }, FfmpegArgs.Avi("in.mkv", "out.avi", l, o));
    }

    [Fact]
    public void Mp4ArgsMatchScript()
    {
        Assert.Equal(new[]
        {
            "-y", "-v", "error", "-i", "in.mkv",
            "-vf", @"scale=w=trunc(min(ih\,720)*dar/2)*2:h=trunc(min(ih\,720)/2)*2:flags=lanczos,setsar=1",
            "-c:v", "libx264", "-preset", "medium", "-profile:v", "high", "-pix_fmt", "yuv420p",
            "-crf", "23", "-maxrate", "2500k", "-bufsize", "5000k",
            "-c:a", "aac", "-b:a", "128k", "-ar", "44100", "-ac", "2", "-movflags", "+faststart", "out.mp4",
        }, FfmpegArgs.Mp4("in.mkv", "out.mp4", new ConvertOptions()));
    }

    [Fact]
    public void WebBitrateNeverExceedsSource()
    {
        var o = new ConvertOptions();
        Assert.Equal(1200, ConversionPlanner.CapBitrate(o, 1200).WebKbps);
        Assert.Equal(2500, ConversionPlanner.CapBitrate(o, 3747).WebKbps);
        Assert.Equal(2500, ConversionPlanner.CapBitrate(o, null).WebKbps);
        Assert.Equal(400, ConversionPlanner.CapBitrate(o, 100).WebKbps);
        Assert.Equal(1500, VideoLayoutCalculator.ParseBitrateKbps("{\"streams\":[{\"bit_rate\":\"1500000\"}],\"format\":{\"bit_rate\":\"1700000\"}}"));
        Assert.Equal(1700, VideoLayoutCalculator.ParseBitrateKbps("{\"streams\":[{}],\"format\":{\"bit_rate\":\"1700000\"}}"));
    }

    [Fact]
    public void LightAviAudioIsMono32k()
    {
        var l = new VideoLayout(800, 416, 800, 416);
        var a = FfmpegArgs.Avi("in.mkv", "out.avi", l, new ConvertOptions { AviLightAudio = true }).ToList();
        Assert.Equal(new[] { "-b:a", "64k", "-ar", "32000", "-ac", "1" }, a.Skip(a.IndexOf("-b:a")).Take(6));
    }

    [Fact]
    public void ReplanChangesJobsWithoutProbing()
    {
        var plan = new FolderPlan("src", "src\\v.mkv", "out", new List<CopyAction>(), "v");
        var item = new PlanItem(plan, new VideoSize(1920, 1080), ConversionPlanner.BuildJobs(plan, new VideoSize(1920, 1080), new ConvertOptions(), _ => false), null, null, 3747);
        Assert.Single(item.Jobs.Jobs);
        var re = ConversionRunner.Replan(item, new ConvertOptions { WebMp4 = true, WebKbps = 2000 });
        Assert.Equal(2, re.Jobs.Jobs.Count);
        Assert.Contains("2000k", re.Jobs.Jobs.First(j => j.Kind == JobKind.Mp4).FfmpegArgs);
    }

    [Fact]
    public void SongMetaReadsHeader()
    {
        var m = SupernovaStudio.Core.Usdx.SongMeta.ParseHeader(new[] { "#artist:Weird Al", "#TITLE:Bohemian Polka", "#GENRE:Comedy, Parody", "#YEAR:1993", "#BPM:598" });
        Assert.Equal(new("Weird Al", "Bohemian Polka", "Comedy, Parody", "1993"), m);
    }

    [Fact]
    public void ProbeArgs() => Assert.Equal("stream=width,height,sample_aspect_ratio,bit_rate:stream_side_data=rotation:format=bit_rate", FfmpegArgs.Probe("x")[5]);

    private string Touch(params string[] parts)
    {
        string path = Path.Combine(new[] { _tmp }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void PlansFolderTreeLikeScript()
    {
        Touch("Songs", "A - One", "b.mkv"); Touch("Songs", "A - One", "a.mp4"); Touch("Songs", "A - One", "song.TXT");
        Touch("Songs", "A - One", "notes.pdf"); Touch("Songs", "Empty", "only.txt");
        Touch("Songs", "root.avi");
        string dest = Path.Combine(_tmp, "out");
        var plans = ConversionPlanner.PlanFolders(Path.Combine(_tmp, "Songs"), dest);

        var one = plans.Single(p => p.SourceFolder.EndsWith("A - One"));
        Assert.Equal("a.mp4", Path.GetFileName(one.Video));                          // first by name
        Assert.Equal(Path.Combine(dest, "A - One"), one.OutDir);                     // relative to root
        Assert.Equal(new[] { "song.TXT" }, one.Copies.Select(c => Path.GetFileName(c.Destination)));
        var root = plans.Single(p => p.OutDir == Path.Combine(dest, "Songs"));       // root keeps its own name
        Assert.Equal("root.avi", Path.GetFileName(root.Video));
        Assert.Equal(2, plans.Count);                                                // folder without video is skipped
    }

    [Fact]
    public void FlattenPutsNestedSongFoldersDirectlyOnDest()
    {
        Touch("Src", "Singstar", "Atomic Kitten - X", "v.mp4");
        Touch("Src", "Singstar", "Other", "Deep", "w.mp4");
        string dest = Path.Combine(_tmp, "out");
        var flat = ConversionPlanner.PlanFolders(Path.Combine(_tmp, "Src"), dest, flatten: true);
        Assert.Contains(flat, p => p.OutDir == Path.Combine(dest, "Atomic Kitten - X"));
        Assert.Contains(flat, p => p.OutDir == Path.Combine(dest, "Deep"));
        var rooted = ConversionPlanner.PlanFolders(Path.Combine(_tmp, "Src"), dest, keepRootFolder: true, flatten: true);
        Assert.Contains(rooted, p => p.OutDir == Path.Combine(dest, "Src", "Atomic Kitten - X"));
    }

    [Fact]
    public void SingleFileUsesParentFolderName()
    {
        string v = Touch("Songs", "A - One", "v.mp4");
        var plan = ConversionPlanner.PlanFolders(v, Path.Combine(_tmp, "out")).Single();
        Assert.Equal(Path.Combine(_tmp, "out", "A - One"), plan.OutDir);
    }

    [Fact]
    public void JobsSkipExistingUnlessForceAndHonourMp4Only()
    {
        var plan = new FolderPlan(@"C:\s", @"C:\s\v.mkv", @"E:\o\A", Array.Empty<CopyAction>());
        var size = new VideoSize(1920, 1080);

        var def = ConversionPlanner.BuildJobs(plan, size, new ConvertOptions(), _ => false);
        Assert.Equal(new[] { JobKind.Avi }, def.Jobs.Select(j => j.Kind));
        Assert.Equal("v.mkv: 1920x1080 -> 738x416 in 752x416", def.Jobs[0].Description);

        var web = ConversionPlanner.BuildJobs(plan, size, new ConvertOptions { WebMp4 = true }, p => p.EndsWith(".avi"));
        Assert.Equal(new[] { JobKind.Mp4 }, web.Jobs.Select(j => j.Kind));
        Assert.Single(web.Skipped);

        var forced = ConversionPlanner.BuildJobs(plan, size, new ConvertOptions { WebMp4 = true, Force = true }, _ => true);
        Assert.Equal(2, forced.Jobs.Count);

        var mp4Only = ConversionPlanner.BuildJobs(plan, size, new ConvertOptions { Mp4Only = true }, _ => false);
        Assert.Equal(new[] { JobKind.Mp4 }, mp4Only.Jobs.Select(j => j.Kind));
        Assert.Equal("v.mkv: web MP4 (H.264, max 720p, 2500 kbit/s)", mp4Only.Jobs[0].Description);

        var self = new FolderPlan(@"E:\o\A", @"E:\o\A\v.avi", @"E:\o\A", Array.Empty<CopyAction>());
        Assert.Empty(ConversionPlanner.BuildJobs(self, size, new ConvertOptions(), _ => false).Jobs);   // source equals output
    }
}
