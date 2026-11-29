using System.Diagnostics;
using System.Text;
using SupernovaStudio.Core.Fat;
using SupernovaStudio.Core.Usdx;

namespace SupernovaStudio.Core.Convert;

/// <summary>Finds ffmpeg: own path if given, else a bundled copy next to the program, else PATH.</summary>
public static class FfmpegLocator
{
    public static (string Ffmpeg, string Ffprobe)? Find(string? customPath = null)
    {
        foreach (string? dir in new[] { customPath, Path.Combine(AppContext.BaseDirectory, "ffmpeg") })
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string d = File.Exists(dir) ? Path.GetDirectoryName(dir)! : dir;
            string ff = Path.Combine(d, "ffmpeg.exe"), fp = Path.Combine(d, "ffprobe.exe");
            if (File.Exists(ff) && File.Exists(fp)) return (ff, fp);
        }
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string ff = Path.Combine(dir.Trim('"'), "ffmpeg.exe"), fp = Path.Combine(dir.Trim('"'), "ffprobe.exe");
                if (File.Exists(ff) && File.Exists(fp)) return (ff, fp);
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}

public sealed record PlanItem(FolderPlan Plan, VideoSize? Size, FolderJobs Jobs, string? Error, VideoSize? ExistingMp4 = null, int? SourceKbps = null, SongMeta? Meta = null);

public sealed record RunProgress(int Done, int Total, string Message, bool IsError = false);

/// <summary>Probes videos, builds the plan and runs copies and ffmpeg jobs with limited parallelism and cancel.</summary>
public sealed class ConversionRunner
{
    private readonly string _ffmpeg;
    private readonly string _ffprobe;

    public ConversionRunner(string ffmpeg, string ffprobe) { _ffmpeg = ffmpeg; _ffprobe = ffprobe; }

    public async Task<IReadOnlyList<PlanItem>> PrepareAsync(string source, string dest, ConvertOptions o, FatNameMode mode, CancellationToken ct, bool keepRootFolder = false, bool flatten = false, IProgress<(int Done, int Total, string Name)>? progress = null)
    {
        var plans = ConversionPlanner.PlanFolders(source, dest, mode, keepRootFolder, flatten).ToList();
        var items = new PlanItem?[plans.Count];
        int done = 0;
        progress?.Report((0, plans.Count, ""));
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(plans.Select(async (plan, idx) =>
        {
            await gate.WaitAsync(ct);
            try { items[idx] = await ProbeOneAsync(plan, o, ct); }
            finally { gate.Release(); }
            progress?.Report((Interlocked.Increment(ref done), plans.Count, Path.GetFileName(plan.SourceFolder)));
        }));
        return items!;
    }

    private async Task<PlanItem> ProbeOneAsync(FolderPlan plan, ConvertOptions o, CancellationToken ct)
    {
        var (code, output, err) = await RunProcessAsync(_ffprobe, FfmpegArgs.Probe(plan.Video), ct);
        VideoSize? size = null;
        string? error = null;
        if (code != 0) error = $"ffprobe failed: {err.Trim()}";
        else
        {
            try { size = VideoLayoutCalculator.ParseProbe(output); }
            catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException) { error = "unreadable ffprobe output"; }
            if (size is null && error is null) error = "no video stream";
        }
        int? srcKbps = size is not null ? VideoLayoutCalculator.ParseBitrateKbps(output) : null;
        VideoSize? existing = null;
        string mp4 = ConversionPlanner.Mp4Path(plan);
        if (size is not null && File.Exists(mp4))
        {
            var (c2, out2, _) = await RunProcessAsync(_ffprobe, FfmpegArgs.Probe(mp4), ct);
            if (c2 == 0) { try { existing = VideoLayoutCalculator.ParseProbe(out2); } catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException) { } }
        }
        var jobs = size is { } s
            ? ConversionPlanner.BuildJobs(plan, s, o, File.Exists, existing, srcKbps)
            : new FolderJobs(Array.Empty<ConvertJob>(), Array.Empty<SkippedOutput>());
        return new PlanItem(plan, size, jobs, error, existing, srcKbps, SongMeta.ReadFolder(plan.SourceFolder));
    }
    /// <summary>Rebuilds the jobs of an analysed folder for new options without probing again (paths/names stay as analysed).</summary>
    public static PlanItem Replan(PlanItem item, ConvertOptions o) =>
        item.Size is { } s && item.Error is null
            ? item with { Jobs = ConversionPlanner.BuildJobs(item.Plan, s, o, File.Exists, item.ExistingMp4, item.SourceKbps) }
            : item;

    public async Task RunAsync(IReadOnlyList<PlanItem> items, ConvertOptions o, IProgress<RunProgress> progress, CancellationToken ct)
    {
        var copies = items.Where(i => i.Error is null).SelectMany(i => i.Plan.Copies).ToList();
        var jobs = items.SelectMany(i => i.Jobs.Jobs).ToList();
        int total = copies.Count + jobs.Count, done = 0;

        foreach (var c in copies)
        {
            ct.ThrowIfCancellationRequested();
            try { CopyOne(c, o.Force); progress.Report(new(++done, total, $"Copied {Path.GetFileName(c.Destination)}")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { progress.Report(new(++done, total, $"Kopiering misslyckades\n   källa: {c.Source}\n   mål:   {c.Destination}\n   {e.Message}", true)); }
        }

        using var gate = new SemaphoreSlim(Math.Max(1, o.Jobs));
        var tasks = jobs.Select(async job =>
        {
            await gate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(job.Destination)!);
                string part = Path.Combine(Path.GetDirectoryName(job.Destination)!,
                    Path.GetFileNameWithoutExtension(job.Destination) + ".part" + Path.GetExtension(job.Destination));
                var args = job.FfmpegArgs.ToList();
                args[^1] = part;
                try
                {
                    var (code, _, err) = await RunProcessAsync(_ffmpeg, args, ct);
                    if (code != 0 && (args.Contains("-hwaccel") || args.Contains("h264_qsv")))
                    {
                        args = FfmpegArgs.SoftwareFallback(args);
                        TryDelete(part);
                        (code, _, err) = await RunProcessAsync(_ffmpeg, args, ct);
                    }
                    if (code == 0) { File.Move(part, job.Destination, true); progress.Report(new(Interlocked.Increment(ref done), total, $"OK {job.Description}  [{job.SourceVideo}]")); }
                    else progress.Report(new(Interlocked.Increment(ref done), total, $"FAILED {job.Description}\n   källa: {job.SourceVideo}\n   mål:   {job.Destination}\n   {err.Trim()}", true));
                }
                finally { TryDelete(part); }
            }
            finally { gate.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
    }

    private static void CopyOne(CopyAction c, bool force)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(c.Destination)!);
        if (File.Exists(c.Destination) && !force) return;
        if (c.TagRenames is { Count: > 0 })
        {
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(c.Source)); // keeps the BOM character
            File.WriteAllBytes(c.Destination, Encoding.UTF8.GetBytes(UsdxTagRewriter.RenameFileTags(text, c.TagRenames)));
        }
        else File.Copy(c.Source, c.Destination, true);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }

    private static async Task<(int Code, string Out, string Err)> RunProcessAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + exe);
        using var reg = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, await outTask, await errTask);
    }
}
