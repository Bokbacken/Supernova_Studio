using SupernovaStudio.Core.Fat;
using SupernovaStudio.Core.Usdx;
using Xunit;

namespace SupernovaStudio.Tests;

public class FatNameTests
{
    [Theory]
    [InlineData("Åsa är Östen.mp3", "Asa ar Osten.mp3")]
    [InlineData("Say \"Hello\".txt", "Say 'Hello'.txt")]
    [InlineData("Tom + Jerry.avi", "Tom and Jerry.avi")]
    [InlineData("AC+DC.mp4", "AC_DC.mp4")]
    [InlineData("Artist: Title?.mp3", "Artist - Title_.mp3")]
    [InlineData("Song [kar].mp3", "Song [kar].mp3")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("name...txt", "name.txt")]
    public void Ascii(string input, string expected) => Assert.Equal(expected, FatName.SanitizeFile(input));

    [Fact]
    public void NfdInputGivesSameResultAsNfc() =>
        Assert.Equal(FatName.SanitizeFile("å.mp3"), FatName.SanitizeFile("a\u030A.mp3"));

    [Fact]
    public void UnicodeModeKeepsLetters() =>
        Assert.Equal("Åsa ö.mp3", FatName.SanitizeFile("Åsa ö.mp3", FatNameMode.Unicode));

    [Theory]
    [InlineData("Åsa + Öl: \"x\".mp3")]
    [InlineData("CON")]
    [InlineData("???")]
    public void Idempotent(string input)
    {
        string once = FatName.SanitizeFile(input);
        Assert.Equal(once, FatName.SanitizeFile(once));
    }

    [Fact]
    public void LongStemTruncatedExtensionKept()
    {
        string r = FatName.SanitizeFile(new string('a', 300) + ".mp3");
        Assert.Equal(104, r.Length);
        Assert.EndsWith(".mp3", r);
    }

    [Fact]
    public void AllocatorResolvesCollisions()
    {
        var a = new NameAllocator();
        Assert.Equal("a.txt", a.Allocate("d", "å.txt", "a.txt"));
        Assert.Equal("a (2).txt", a.Allocate("d", "ä.txt", "a.txt"));
        Assert.Equal("a.txt", a.Allocate("d", "å.txt", "a.txt"));
    }

    [Fact]
    public void TagRewriterFollowsRename()
    {
        string src = "#TITLE:x\r\n#MP3:Låt [kar].mp3\r\n: 0 1 0 a\r\n";
        string r = UsdxTagRewriter.RenameFileTags(src, new Dictionary<string, string> { ["Låt [kar].mp3"] = "Lat [kar].mp3" });
        Assert.Equal("#TITLE:x\r\n#MP3:Lat [kar].mp3\r\n: 0 1 0 a\r\n", r);
    }
}

public class AspectModeTests
{
    [Fact]
    public void DefaultsMatchScript()
    {
        var o = new SupernovaStudio.Core.Convert.ConvertOptions();
        Assert.Equal(SupernovaStudio.Core.Convert.AviAspectMode.Fit, o.AviAspect);
        Assert.Equal(SupernovaStudio.Core.Convert.WebAspectMode.Keep, o.WebAspect);
    }

    [Fact]
    public void FillAndStretchUseFullBox()
    {
        var l = SupernovaStudio.Core.Convert.VideoLayoutCalculator.Calculate(new(1920, 1080), 800, 420, SupernovaStudio.Core.Convert.AviAspectMode.Fill);
        Assert.Equal(new SupernovaStudio.Core.Convert.VideoLayout(800, 416, 800, 416), l);
        Assert.Contains("crop=800:416", SupernovaStudio.Core.Convert.FfmpegArgs.AviFilter(l, SupernovaStudio.Core.Convert.AviAspectMode.Fill));
        Assert.DoesNotContain("pad=", SupernovaStudio.Core.Convert.FfmpegArgs.AviFilter(l, SupernovaStudio.Core.Convert.AviAspectMode.Stretch));
    }

    [Fact]
    public void WebPadAndCrop()
    {
        var pad = new SupernovaStudio.Core.Convert.ConvertOptions { WebAspect = SupernovaStudio.Core.Convert.WebAspectMode.Pad16x9 };
        Assert.Contains("pad=1280:720", SupernovaStudio.Core.Convert.FfmpegArgs.Mp4Filter(pad));
        var crop = pad with { WebAspect = SupernovaStudio.Core.Convert.WebAspectMode.Crop16x9 };
        Assert.Contains("crop=1280:720", SupernovaStudio.Core.Convert.FfmpegArgs.Mp4Filter(crop));
    }
}

public class NoUpscaleTests
{
    private static readonly SupernovaStudio.Core.Convert.ConvertOptions O = new() { NoUpscale = true };

    [Fact]
    public void SmallSourceKeepsSize()
    {
        var l = SupernovaStudio.Core.Convert.VideoLayoutCalculator.Calculate(new(320, 240), O);
        Assert.Equal(new SupernovaStudio.Core.Convert.VideoLayout(320, 240, 320, 240), l);
    }

    [Fact]
    public void LargeSourceStillScalesDown()
    {
        var l = SupernovaStudio.Core.Convert.VideoLayoutCalculator.Calculate(new(1920, 1080), O);
        Assert.Equal(new SupernovaStudio.Core.Convert.VideoLayout(738, 416, 752, 416), l);
    }

    [Fact]
    public void FillFallsBackToFitWhenItWouldEnlarge()
    {
        var o = O with { AviAspect = SupernovaStudio.Core.Convert.AviAspectMode.Fill };
        Assert.Equal(SupernovaStudio.Core.Convert.AviAspectMode.Fit, SupernovaStudio.Core.Convert.VideoLayoutCalculator.EffectiveMode(new(320, 240), o));
        Assert.Equal(SupernovaStudio.Core.Convert.AviAspectMode.Fill, SupernovaStudio.Core.Convert.VideoLayoutCalculator.EffectiveMode(new(1920, 1080), o));
    }

    [Fact]
    public void WebFiltersNeverUpscale()
    {
        var pad = O with { WebAspect = SupernovaStudio.Core.Convert.WebAspectMode.Pad16x9 };
        Assert.Contains("min(iw\\,1280)", SupernovaStudio.Core.Convert.FfmpegArgs.Mp4Filter(pad));
        Assert.DoesNotContain("force_original_aspect_ratio", SupernovaStudio.Core.Convert.FfmpegArgs.Mp4Filter(pad));
    }
}
public class HwDecodeTests
{
    [Fact]
    public void HwaccelIsInsertedBeforeInput()
    {
        var o = new SupernovaStudio.Core.Convert.ConvertOptions { HwDecode = true };
        var a = SupernovaStudio.Core.Convert.FfmpegArgs.Mp4("in.mp4", "out.mp4", o).ToList();
        Assert.Equal(a.IndexOf("-i") - 2, a.IndexOf("-hwaccel"));
        Assert.DoesNotContain("-hwaccel", SupernovaStudio.Core.Convert.FfmpegArgs.Mp4("in.mp4", "out.mp4", new SupernovaStudio.Core.Convert.ConvertOptions()));
    }
}

public class QsvTests
{
    [Fact]
    public void QsvUsesGlobalQualityAndFallsBackToX264()
    {
        var o = new SupernovaStudio.Core.Convert.ConvertOptions { HwDecode = true, Mp4Qsv = true };
        var a = SupernovaStudio.Core.Convert.FfmpegArgs.Mp4("in.mp4", "out.mp4", o);
        Assert.Contains("h264_qsv", a);
        Assert.Contains("-global_quality", a);
        var s = SupernovaStudio.Core.Convert.FfmpegArgs.SoftwareFallback(a);
        Assert.Contains("libx264", s);
        Assert.Contains("-crf", s);
        Assert.DoesNotContain("-hwaccel", s);
        Assert.DoesNotContain("-look_ahead", s);
    }
}

public class RepairTests
{
    private static readonly SupernovaStudio.Core.Convert.ConvertOptions Pad = new() { NoUpscale = true, RepairUpscaled = true, WebAspect = SupernovaStudio.Core.Convert.WebAspectMode.Pad16x9 };

    [Fact]
    public void ExpectedSizesMatchNoUpscaleRules()
    {
        var E = (int w, int h) => SupernovaStudio.Core.Convert.VideoLayoutCalculator.ExpectedMp4(new(w, h), Pad);
        Assert.Equal(new(426, 240), E(320, 240));
        Assert.Equal(new(1280, 720), E(1080, 1080));
        Assert.Equal(new(1280, 720), E(3840, 2160));
    }

    [Fact]
    public void OnlyTooLargeExistingFilesNeedRepair()
    {
        var src = new SupernovaStudio.Core.Convert.VideoSize(320, 240);
        Assert.True(SupernovaStudio.Core.Convert.ConversionPlanner.NeedsRepair(src, Pad, new(1280, 720)));
        Assert.False(SupernovaStudio.Core.Convert.ConversionPlanner.NeedsRepair(src, Pad, new(426, 240)));
        Assert.False(SupernovaStudio.Core.Convert.ConversionPlanner.NeedsRepair(src, Pad, null));
        Assert.False(SupernovaStudio.Core.Convert.ConversionPlanner.NeedsRepair(src, Pad with { RepairUpscaled = false }, new(1280, 720)));
    }
}