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
    public void TempoChanges_Refused()
    {
        string s = Song.Replace("E\r\n", "B 8 130\r\nE\r\n");
        var d = UsdxParser.Parse(s).Document!;
        Assert.NotNull(UsdxWriter.Apply(s, d).Error);
    }
}
