using SupernovaStudio.Core.Usdx;

namespace SupernovaStudio.Tests;

/// <summary>Cases ported one-to-one from tests/test_supernova_lyrics.cpp in the firmware repo.</summary>
public class UsdxParserTests
{
    private static UsdxDocument Ok(string text)
    {
        var r = UsdxParser.Parse(text);
        Assert.Equal(UsdxError.Ok, r.Error);
        return r.Document!;
    }

    [Fact]
    public void ParsesBomCrlfKindsAndTiming()
    {
        const string song =
            "\uFEFF#VERSION:1.0.0\r\n#TITLE:Stjärnor\r\n#ARTIST:Demo\r\n#BPM:120\r\n#GAP:250\r\n" +
            ": 0 4 60 Stjärn\r\n* 4 2 62 or\r\nR 6 2 63  text\r\nX 8 2 64 extra\r\n- 10\r\n" +
            "F 0 4 64 Nästa\r\n- 4\r\nE\r\n: 0 4 60 ignored\r\n";
        var doc = UsdxParser.Parse(System.Text.Encoding.UTF8.GetBytes(song)).Document!;
        Assert.Equal("Stjärnor", doc.Title);
        Assert.Equal("Demo", doc.Artist);
        Assert.Equal(120, doc.Bpm);
        Assert.Equal(250, doc.GapMs);
        Assert.Equal(2, doc.Phrases.Count);
        Assert.Equal("Stjärnor textextra", doc.Phrases[0].Text);
        Assert.Equal(4, doc.Phrases[0].Notes.Count);
        Assert.Equal(" text", doc.Phrases[0].Notes[2].Text);
        Assert.Equal(250u, doc.Phrases[0].Notes[0].StartMs);
        Assert.Equal(750u, doc.Phrases[0].Notes[1].StartMs);
        Assert.Equal(NoteKind.Golden, doc.Phrases[0].Notes[1].Kind);
        Assert.Equal(NoteKind.Rap, doc.Phrases[0].Notes[2].Kind);
        Assert.Equal(NoteKind.Freestyle, doc.Phrases[0].Notes[3].Kind);
        Assert.Equal(NoteKind.Freestyle, doc.Phrases[1].Notes[0].Kind);
        Assert.Equal(0, UsdxParser.PhraseAt(doc, 251));
        Assert.Equal(1, UsdxParser.PhraseAt(doc, 1550));
        Assert.Equal(1, UsdxParser.NoteAt(doc.Phrases[0], 751));
        Assert.Equal("Let's \"go\"", UsdxParser.ToDisplayText("Let\u2019s \u201Cgo\u201D"));
    }

    [Fact]
    public void RelativeMode()
    {
        var doc = Ok("#BPM:60,0\n#GAP:0\n#RELATIVE:yes\n: 0 4 60 A\n- 4\n: 0 4 62 B\n- 4\nE\n");
        Assert.True(doc.Relative);
        Assert.Equal(2, doc.Phrases.Count);
        Assert.Equal(1000u, doc.Phrases[1].Notes[0].StartMs);
    }

    [Fact]
    public void OptionalTagsDuetAndSingerOrder()
    {
        var doc = Ok(
            "#TITLE:T\n#BPM:60\n#GAP:10120\n#START:2,5\n#END:90000\n#VIDEOGAP:-1.5\n#MP3:a.mp3\n#AUDIO:b.ogg\n" +
            "#GENRE:Pop\n#TAGS:a,b\n#P1:Anna\n#P2:Bo\n#VIDEO:x.mp4\n#UNKNOWN:1\n" +
            "P2\n: 4 4 60 Bo\n- 8\nP1\n: 0 4 60 Anna\n- 4\nE\n");
        Assert.Equal(2500u, doc.StartMs);
        Assert.Equal(90000u, doc.EndMs);
        Assert.Equal(-1500, doc.VideoGapMs);
        Assert.Equal("b.ogg", doc.Audio);
        Assert.Equal("Pop", doc.Genre);
        Assert.Equal("a,b", doc.Tags);
        Assert.Equal("Anna", doc.P1);
        Assert.Equal("Bo", doc.P2);
        Assert.True(doc.Duet);
        Assert.Equal(2, doc.Phrases.Count);
        Assert.Equal(1, doc.Phrases[0].Singer);
        Assert.Equal(2, doc.Phrases[1].Singer);
        Assert.Equal(10120u, doc.Phrases[0].StartMs);
        Assert.Equal(11120u, doc.Phrases[1].StartMs);
    }

    [Fact]
    public void Mp3TagDoesNotOverrideAudioTag()
    {
        Assert.Equal("b.ogg", Ok("#BPM:60\n#AUDIO:b.ogg\n#MP3:a.mp3\n: 0 4 60 A\nE\n").Audio);
    }

    [Fact]
    public void BpmChange()
    {
        var doc = Ok("#BPM:60\n: 0 4 60 A\nB 4 120\n: 4 4 60 B\n- 8\nE\n");
        Assert.Equal(1000u, doc.Phrases[0].Notes[1].StartMs);   // 4 beats at BPM 60
        Assert.Equal(1500u, doc.Phrases[0].Notes[1].EndMs);     // then 4 beats at BPM 120
        Assert.Equal(1500u, doc.Phrases[0].EndMs);
    }

    [Fact]
    public void RelativeLineWithOffset()
    {
        var doc = Ok("#BPM:60\n#RELATIVE:yes\n: 0 4 60 A\n- 4 8\n: 0 4 62 B\n- 4\nE\n");
        Assert.Equal(2000u, doc.Phrases[1].Notes[0].StartMs);
    }

    [Fact]
    public void RejectsBadInput()
    {
        Assert.Equal(UsdxError.BadHeader, UsdxParser.Parse("#TITLE:x\n: 0 4 60 hi\nE\n").Error);
        Assert.Equal(UsdxError.UnsupportedVersion, UsdxParser.Parse("#VERSION:2.0.0\n#BPM:100\n: 0 4 60 hi\nE\n").Error);
        Assert.Equal(UsdxError.InvalidUtf8, UsdxParser.Parse(new byte[] { (byte)'#', (byte)'B', (byte)'P', (byte)'M', (byte)':', (byte)'1', (byte)'0', (byte)'0', (byte)'\n', 0xFF }).Error);
        Assert.Equal(UsdxError.Empty, UsdxParser.Parse(ReadOnlySpan<byte>.Empty).Error);
    }

    [Fact]
    public void RejectsLeadingBlankBeforeNote()
    {
        // Matches the firmware: parseNote reads from byte 1 of the raw line.
        Assert.Equal(UsdxError.BadNote, UsdxParser.Parse("#BPM:60\n : 0 4 60 A\nE\n").Error);
    }

    [Fact]
    public void RejectsOverlongLineAndFile()
    {
        Assert.Equal(UsdxError.LineTooLong, UsdxParser.Parse("#BPM:60\n: 0 4 60 " + new string('a', 600) + "\nE\n").Error);
        Assert.Equal(UsdxError.TooBig, UsdxParser.Parse(new byte[UsdxParser.MaxFileBytes + 1]).Error);
    }

    [Fact]
    public void Countdown()
    {
        var gap = new UsdxDocument();
        gap.Phrases.Add(new Phrase { StartMs = 5000, EndMs = 7000 });
        gap.Phrases.Add(new Phrase { StartMs = 8000, EndMs = 9000 });     // 1 s gap: no dots
        gap.Phrases.Add(new Phrase { StartMs = 19000, EndMs = 20000 });   // 10 s gap: capped at 8 dots
        Assert.Equal(5, UsdxParser.CountdownAt(gap, 0).Dots);
        Assert.Equal(0, UsdxParser.CountdownAt(gap, 0).Lit);
        Assert.Equal(3, UsdxParser.CountdownAt(gap, 3200).Lit);
        Assert.Equal(0, UsdxParser.CountdownAt(gap, 5000).Dots);
        Assert.Equal(0, UsdxParser.CountdownAt(gap, 7500).Dots);
        Assert.Equal((8, 0), UsdxParser.CountdownAt(gap, 9000));
        Assert.Equal(4, UsdxParser.CountdownAt(gap, 15500).Lit);
        Assert.Equal(0, UsdxParser.CountdownAt(gap, 19000).Dots);
        Assert.Equal(0, UsdxParser.CountdownAt(gap, 25000).Dots);
    }
}
