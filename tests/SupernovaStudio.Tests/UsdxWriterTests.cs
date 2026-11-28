using SupernovaStudio.Core.Usdx;
using Xunit;

namespace SupernovaStudio.Tests;

public class UsdxWriterTests
{
    private const string Song =
        "#TITLE:T\r\n#ARTIST:A\r\n#BPM:120\r\n#GAP:1000\r\n: 0 4 0 Hel\r\n: 4 4 0 lo \r\n- 10\r\n: 12 4 0 Bye\r\nE\r\n";

    [Fact]
    public void ShiftAll_OnlyChangesGap()
    {
        var d = UsdxParser.Parse(Song).Document!;
        TimingEdit.ShiftAll(d, 310);
        var r = UsdxWriter.Apply(Song, d);
        Assert.Null(r.Error);
        Assert.Equal(1310, r.NewGapMs);
        Assert.Equal(0, r.ChangedNotes);
        Assert.Contains("#GAP:1310\r\n", r.Text);
        Assert.Contains(": 12 4 0 Bye", r.Text);
    }

    [Fact]
    public void ShiftFrom_MovesLaterNotesOnly()
    {
        var d = UsdxParser.Parse(Song).Document!;
        TimingEdit.ShiftFrom(d, 1000 + 12 * 125 - 1, 250);
        var r = UsdxWriter.Apply(Song, d);
        Assert.Null(r.Error);
        Assert.Contains(": 0 4 0 Hel", r.Text);
        Assert.Contains(": 14 4 0 Bye", r.Text);
        Assert.Contains("- 12", r.Text);
    }

    [Fact]
    public void StartEnd_WrittenAndRemoved()
    {
        var d = UsdxParser.Parse(Song).Document!;
        d.StartMs = 73440; d.EndMs = 200000;
        var r = UsdxWriter.Apply(Song, d);
        Assert.Null(r.Error);
        Assert.Contains("#START:73.44\r\n", r.Text);
        Assert.Contains("#END:200000\r\n", r.Text);
        var d2 = UsdxParser.Parse(r.Text!).Document!;
        Assert.Equal(73440u, d2.StartMs);
        d2.StartMs = 0;
        var r2 = UsdxWriter.Apply(r.Text!, d2);
        Assert.DoesNotContain("#START", r2.Text);
        Assert.Contains("#END:200000", r2.Text);
    }

    [Fact]
    public void VideoTrim_ArgsAccurateSeekAndCodec()
    {
        var a = SupernovaStudio.Core.Convert.VideoTrim.BuildArgs("in.mp4", "out.mp4", 73.44);
        Assert.Equal(new[] { "-ss", "73.44", "-i", "in.mp4" }, a.Skip(a.IndexOf("-ss")).Take(4));
        Assert.Contains("libx264", a);
        Assert.Equal("out.mp4", a[^1]);
        Assert.Contains("mpeg4", SupernovaStudio.Core.Convert.VideoTrim.BuildArgs("in.avi", "out.avi", 5));
        Assert.Equal(System.IO.Path.Combine("d", "v.trim.mp4"), SupernovaStudio.Core.Convert.VideoTrim.TempPath(System.IO.Path.Combine("d", "v.mp4")));
    }

    [Fact]
    public void TempoChanges_Refused()
    {
        string s = Song.Replace("E\r\n", "B 8 130\r\nE\r\n");
        var d = UsdxParser.Parse(s).Document!;
        Assert.NotNull(UsdxWriter.Apply(s, d).Error);
    }
}
