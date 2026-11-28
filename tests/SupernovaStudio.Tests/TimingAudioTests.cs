using SupernovaStudio.Audio;
using SupernovaStudio.Core.Usdx;

namespace SupernovaStudio.Tests;

public class TimingEditTests
{
    private static UsdxDocument Doc()
    {
        var d = new UsdxDocument();
        var p1 = new Phrase { StartMs = 1000, EndMs = 3000 };
        p1.Notes.Add(new Note { StartMs = 1000, EndMs = 1500 });
        p1.Notes.Add(new Note { StartMs = 2000, EndMs = 3000 });
        var p2 = new Phrase { StartMs = 5000, EndMs = 6000 };
        p2.Notes.Add(new Note { StartMs = 5000, EndMs = 6000 });
        d.Phrases.Add(p1); d.Phrases.Add(p2);
        return d;
    }

    [Fact]
    public void ShiftFromMovesOnlyLaterNotesAndTracksTotal()
    {
        var d = Doc(); var led = new TimingLedger();
        TimingEdit.ShiftFrom(d, 4000, 250, led);
        TimingEdit.ShiftFrom(d, 5500, -100, led);
        Assert.Equal(1000u, d.Phrases[0].Notes[0].StartMs);
        Assert.Equal(5250u, d.Phrases[1].Notes[0].StartMs);
        Assert.Equal(6250u, d.Phrases[1].Notes[0].EndMs);
        Assert.Equal(150, led.NetMs);
        Assert.Equal(250, led.AddedMs);
        Assert.Equal(100, led.RemovedMs);
    }

    [Fact]
    public void ShiftFromLeavesNoteStraddlingTheMarkerUntouched()
    {
        var d = Doc();
        var n = d.Phrases[0].Notes[0];
        uint s = n.StartMs, e = n.EndMs;
        TimingEdit.ShiftFrom(d, s + 10, 310);
        Assert.Equal(s, n.StartMs);
        Assert.Equal(e, n.EndMs);
    }

    [Fact]
    public void StretchMapsFirstAndLastWord()
    {
        var d = Doc();
        TimingEdit.Stretch(d, 1000, 6000, 1100, 6600);
        var span = TimingEdit.SpanMs(d)!.Value;
        Assert.Equal(1100u, span.First);
        Assert.Equal(6600u, span.Last);
        Assert.Equal(2200u, d.Phrases[0].Notes[1].StartMs); // 1100 + (2000-1000)*1.1
    }

    [Fact]
    public void NegativeShiftClampsAtZero()
    {
        var d = Doc();
        TimingEdit.ShiftAll(d, -2000);
        Assert.Equal(0u, d.Phrases[0].Notes[0].StartMs);
    }
}

public class AudioAnalysisTests
{
    private static float[] Noise(int n, int seed) { var r = new Random(seed); var a = new float[n]; for (int i = 0; i < n; i++) a[i] = (float)(r.NextDouble() * 2 - 1); return a; }

    [Fact]
    public void FindsDelayBetweenTwoVersions()
    {
        const int sr = 8000;
        var a = Noise(sr * 10, 1);
        int d = (int)(0.5 * sr);
        var b = new float[a.Length];
        for (int i = d; i < b.Length; i++) b[i] = a[i - d];
        Assert.Equal(0.5, Alignment.FindLagSeconds(a, b, sr, 5), 3);
        Assert.Equal(-0.5, Alignment.FindLagSeconds(b, a, sr, 5), 3);
    }

    [Fact]
    public void DifferenceKeepsOnlyTheRemovedVocals()
    {
        const int sr = 8000;
        var band = Noise(sr * 5, 2); var voice = new float[band.Length];
        for (int i = 2 * sr; i < band.Length; i++) voice[i] = 0.5f * (float)Math.Sin(i * 0.3);
        var original = new float[band.Length];
        for (int i = 0; i < band.Length; i++) original[i] = band[i] + voice[i];
        var diff = Alignment.Difference(band, original, sr, 0);
        double before = 0, after = 0;
        for (int i = 0; i < sr; i++) before += Math.Abs(diff[i]);
        for (int i = 3 * sr; i < 4 * sr; i++) after += Math.Abs(diff[i]);
        Assert.True(before < after / 10);
        var onset = VocalDetector.FirstActiveSeconds(diff, sr)!.Value;
        Assert.InRange(onset, 1.9, 2.1);
    }

    [Fact]
    public void MidSideAndPeaks()
    {
        var l = new float[] { 1, 1, 1, 1 }; var r = new float[] { 1, -1, 1, -1 };
        var pcm = new StereoPcm(l, r, 4);
        Assert.Equal(new float[] { 1, 0, 1, 0 }, pcm.Apply(ChannelFilter.Mid));
        Assert.Equal(new float[] { 0, 1, 0, 1 }, pcm.Apply(ChannelFilter.Side));
        var (mn, mx) = Waveform.Peaks(new float[] { -1, 0.5f, 0.2f, 1 }, 4, 0, 1, 2);
        Assert.Equal(new float[] { -1, 0 }, mn);
        Assert.Equal(new float[] { 0.5f, 1 }, mx);
    }

    [Fact]
    public async Task DecodesRealMp3WithFfmpegWhenAvailable()
    {
        var ff = SupernovaStudio.Core.Convert.FfmpegLocator.Find();
        if (ff is null) return;
        string mp3 = Path.Combine(Path.GetTempPath(), "snova_dec_" + Guid.NewGuid().ToString("N") + ".mp3");
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ff.Value.Ffmpeg, $"-v error -f lavfi -i sine=frequency=440:duration=2 -ac 2 \"{mp3}\"") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi)!) await p.WaitForExitAsync();
            var pcm = await StereoPcm.DecodeAsync(ff.Value.Ffmpeg, mp3);
            Assert.InRange(pcm.DurationSeconds, 1.9, 2.2);
            Assert.True(pcm.Left.Max() > 0.05f);
        }
        finally { File.Delete(mp3); }
    }

    [Fact]
    public void InterleavedBytesDecode()
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(0.25f).CopyTo(bytes, 0); BitConverter.GetBytes(-0.5f).CopyTo(bytes, 4);
        BitConverter.GetBytes(1f).CopyTo(bytes, 8); BitConverter.GetBytes(0f).CopyTo(bytes, 12);
        var p = StereoPcm.FromInterleaved(bytes, 44100);
        Assert.Equal(new float[] { 0.25f, 1f }, p.Left);
        Assert.Equal(new float[] { -0.5f, 0f }, p.Right);
    }
}

public class LyricsDisplayTests
{
    private static UsdxDocument Doc()
    {
        var d = new UsdxDocument();
        var a = new Phrase { StartMs = 10000, EndMs = 12000 };
        a.Notes.Add(new Note { StartMs = 10000, EndMs = 11000, Text = "Hel" });
        a.Notes.Add(new Note { StartMs = 11000, EndMs = 12000, Text = "lo " });
        var b = new Phrase { StartMs = 20000, EndMs = 22000 };
        b.Notes.Add(new Note { StartMs = 20000, EndMs = 22000, Text = "World" });
        d.Phrases.Add(a); d.Phrases.Add(b);
        return d;
    }

    [Fact]
    public void HighlightsSungNotesAndShowsNextLine()
    {
        var f = LyricsDisplay.At(Doc(), 11500);
        Assert.Equal("Hello ", f.Sung + f.Rest);
        Assert.Equal("Hel" + "lo ", f.Sung);
        Assert.Equal("World", f.Next);
    }

    [Fact]
    public void LongGapHidesThenCountsDownOverLastFiveSeconds()
    {
        var d = Doc();
        var early = LyricsDisplay.At(d, 14000);
        Assert.Equal("", early.Sung + early.Rest + early.Next);
        var late = LyricsDisplay.At(d, 17500);
        Assert.Equal(5, late.Dots);
        Assert.Equal(2, late.LitDots);
        Assert.Equal("World", late.Next);
    }

    [Fact]
    public void CountsDownBeforeFirstLine()
    {
        var f = LyricsDisplay.At(Doc(), 6000);
        Assert.Equal(5, f.Dots);
        Assert.Equal("Hello ", f.Next);
    }
}