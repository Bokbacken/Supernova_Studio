using SupernovaStudio.Core.Convert;
using SupernovaStudio.Core.Fat;
using Xunit;

namespace SupernovaStudio.Tests;

public class PlannerNameTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "sns_" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private string Song()
    {
        string dir = Path.Combine(_tmp, "src", "Tom + Jerry \u00C5sa");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "L\u00E5t.mp4"), "x");
        File.WriteAllText(Path.Combine(dir, "L\u00E5t [kar].mp3"), "x");
        File.WriteAllText(Path.Combine(dir, "L\u00E5t.txt"), "#TITLE:x\n#MP3:L\u00E5t [kar].mp3\n: 0 1 0 a\n");
        return dir;
    }

    [Fact]
    public void PlanSanitisesFoldersFilesAndRewritesTags()
    {
        string src = Song();
        var plan = Assert.Single(ConversionPlanner.PlanFolders(src, Path.Combine(_tmp, "sd")));
        Assert.Equal(Path.Combine(_tmp, "sd", "Tom and Jerry Asa"), plan.OutDir);
        Assert.Equal("Lat", plan.OutStem);
        Assert.Contains(plan.Copies, c => c.Destination.EndsWith("Lat [kar].mp3"));
        var txt = Assert.Single(plan.Copies, c => c.Destination.EndsWith(".txt"));
        Assert.Equal("Lat [kar].mp3", txt.TagRenames!["L\u00E5t [kar].mp3"]);
    }

    [Fact]
    public void SubfoldersFlattenByDefaultAndKeepRootWhenAsked()
    {
        string root = Path.Combine(_tmp, "Singstar");
        foreach (string s in new[] { "A", "B" })
        {
            Directory.CreateDirectory(Path.Combine(root, s));
            File.WriteAllText(Path.Combine(root, s, s + ".mp4"), "x");
        }
        string dest = Path.Combine(_tmp, "sd");
        Assert.Equal(new[] { Path.Combine(dest, "A"), Path.Combine(dest, "B") },
            ConversionPlanner.PlanFolders(root, dest).Select(p => p.OutDir).OrderBy(x => x));
        Assert.Equal(new[] { Path.Combine(dest, "Singstar", "A"), Path.Combine(dest, "Singstar", "B") },
            ConversionPlanner.PlanFolders(root, dest, FatNameMode.Ascii, true).Select(p => p.OutDir).OrderBy(x => x));
    }

    [Fact]
    public async Task RunnerCopiesRenamedFilesAndRewritesTagFile()
    {
        string src = Song();
        string dest = Path.Combine(_tmp, "sd");
        var plan = ConversionPlanner.PlanFolders(src, dest);
        var item = new PlanItem(plan[0], null, new FolderJobs(Array.Empty<ConvertJob>(), Array.Empty<SkippedOutput>()), null);
        await new ConversionRunner("x", "x").RunAsync(new[] { item }, new ConvertOptions(), new Progress<RunProgress>(), CancellationToken.None);
        string text = File.ReadAllText(Path.Combine(dest, "Tom and Jerry Asa", "Lat.txt"));
        Assert.Contains("#MP3:Lat [kar].mp3", text);
        Assert.True(File.Exists(Path.Combine(dest, "Tom and Jerry Asa", "Lat [kar].mp3")));
    }

    [Fact]
    public async Task EndToEndWithRealFfmpegWhenAvailable()
    {
        var ff = FfmpegLocator.Find();
        if (ff is null) return;
        string src = Song();
        string video = Path.Combine(src, "L\u00E5t.mp4");
        var gen = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ff.Value.Ffmpeg,
            $"-y -v error -f lavfi -i testsrc=size=640x480:rate=5:duration=1 -f lavfi -i sine=d=1 -shortest \"{video}\"") { CreateNoWindow = true })!;
        await gen.WaitForExitAsync();
        Assert.Equal(0, gen.ExitCode);

        string dest = Path.Combine(_tmp, "sd");
        var runner = new ConversionRunner(ff.Value.Ffmpeg, ff.Value.Ffprobe);
        var o = new ConvertOptions { WebMp4 = true };
        var items = await runner.PrepareAsync(src, dest, o, FatNameMode.Ascii, CancellationToken.None);
        Assert.Null(items[0].Error);
        Assert.Equal(2, items[0].Jobs.Jobs.Count);
        await runner.RunAsync(items, o, new Progress<RunProgress>(), CancellationToken.None);
        string outDir = Path.Combine(dest, "Tom and Jerry Asa");
        Assert.True(new FileInfo(Path.Combine(outDir, "Lat.avi")).Length > 0);
        Assert.True(new FileInfo(Path.Combine(outDir, "Lat.mp4")).Length > 0);
        Assert.Empty(Directory.GetFiles(outDir, "*.part.*"));
    }
}
