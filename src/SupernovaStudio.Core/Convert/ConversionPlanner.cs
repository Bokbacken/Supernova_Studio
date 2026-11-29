using SupernovaStudio.Core.Fat;

namespace SupernovaStudio.Core.Convert;

/// <summary>TagRenames is set for .txt files whose #MP3/#AUDIO/... tags must follow renamed side files.</summary>
public sealed record CopyAction(string Source, string Destination, IReadOnlyDictionary<string, string>? TagRenames = null);

/// <summary>One song folder that has a video: where it goes and which side files to copy.</summary>
/// <param name="OutStem">Sanitised output file name without extension; null = derived from the video name.</param>
public sealed record FolderPlan(string SourceFolder, string Video, string OutDir, IReadOnlyList<CopyAction> Copies, string? OutStem = null);

public enum JobKind { Avi, Mp4 }

public sealed record ConvertJob(JobKind Kind, string Destination, IReadOnlyList<string> FfmpegArgs, string Description, string SourceVideo = "");

public sealed record SkippedOutput(JobKind Kind, string Destination, string Reason);

public sealed record FolderJobs(IReadOnlyList<ConvertJob> Jobs, IReadOnlyList<SkippedOutput> Skipped);

/// <summary>Folder discovery and output layout, same rules as tools/supernova_convert.ps1.</summary>
public static class ConversionPlanner
{
    public static readonly string[] VideoExtensions = { ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".webm", ".mpg", ".mpeg", ".wmv", ".flv" };
    public static readonly string[] CopyExtensions = { ".txt", ".mp3", ".jpg", ".jpeg", ".png", ".lrc" };

    private static bool Has(string[] list, string path) =>
        list.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="source"/> is a song folder, a folder of song folders, or one video file. The first video
    /// by name in a folder wins. The root folder is written to Dest\&lt;root name&gt;, sub folders to
    /// Dest\&lt;path relative to the root&gt; (script behaviour); for a single file, relative to the file's grandparent.
    /// </summary>
    public static IReadOnlyList<FolderPlan>     PlanFolders(string source, string dest, FatNameMode nameMode = FatNameMode.Ascii, bool keepRootFolder = false, bool flatten = false)
    {
            var names = new NameAllocator();
        string root = Path.GetFullPath(source).TrimEnd('\\', '/');
        bool isFile = File.Exists(root);
        if (!isFile && !Directory.Exists(root)) throw new DirectoryNotFoundException(root);

        List<string> folders;
        string basePath;
        if (isFile)
        {
            folders = new List<string> { Path.GetDirectoryName(root)! };
            basePath = Path.GetDirectoryName(Path.GetDirectoryName(root)) ?? "";
        }
        else
        {
            folders = new List<string> { root };
            folders.AddRange(Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories));
            basePath = root;
        }

        var plans = new List<FolderPlan>();
        foreach (string folder in folders)
        {
            string? video = isFile
                ? root
                : Directory.EnumerateFiles(folder).Where(f => Has(VideoExtensions, f))
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (video is null) continue;

            string relative = !isFile && keepRootFolder ? Path.Combine(Path.GetFileName(root), folder.Substring(root.Length).TrimStart('\\', '/')) : string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(folder)
                : folder.Substring(basePath.Length).TrimStart('\\', '/');
            if (flatten && !isFile)
            {
                string leaf = Path.GetFileName(folder);
                relative = keepRootFolder && !string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ? Path.Combine(Path.GetFileName(root), leaf) : leaf;
            }
            string outDir = dest;
            foreach (string segment in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                outDir = Path.Combine(outDir, names.Allocate(outDir, segment, FatName.SanitizeFolder(segment, nameMode), isFile: false));

            var renames = new Dictionary<string, string>();
            var targets = new List<(string Src, string Name)>();
            foreach (string f in Directory.EnumerateFiles(folder).Where(f => Has(CopyExtensions, f)))
            {
                string orig = Path.GetFileName(f);
                string clean = names.Allocate(outDir, orig, FatName.SanitizeFile(orig, nameMode));
                if (clean != orig) renames[orig] = clean;
                targets.Add((f, clean));
            }
            var copies = targets.Select(t => new CopyAction(t.Src, Path.Combine(outDir, t.Name),
                renames.Count > 0 && t.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? renames : null)).ToList();
            string stem = FatName.SanitizeFolder(Path.GetFileNameWithoutExtension(video), nameMode);
            plans.Add(new FolderPlan(folder, video, outDir, copies, stem));
        }
        return plans;
    }

    /// <summary>
    /// Decides which outputs to produce for one folder. <paramref name="fileExists"/> is injected so this is
    /// testable; existing outputs are skipped unless Force. An output equal to the source video is skipped too.
    /// </summary>
    public static FolderJobs BuildJobs(FolderPlan plan, VideoSize size, ConvertOptions o, Func<string, bool> fileExists, VideoSize? existingMp4 = null, int? sourceKbps = null)
    {
        var jobs = new List<ConvertJob>();
        var skipped = new List<SkippedOutput>();
        string name = Path.GetFileName(plan.Video);
        string stem = plan.OutStem ?? Path.GetFileNameWithoutExtension(plan.Video);
        string avi = Path.Combine(plan.OutDir, stem + ".avi");
        string mp4 = Path.Combine(plan.OutDir, stem + ".mp4");

        if (!o.Mp4Only)
        {
            if (fileExists(avi) && !o.Force) skipped.Add(new(JobKind.Avi, avi, "exists"));
            else if (!SamePath(plan.Video, avi))
            {
                var l = VideoLayoutCalculator.Calculate(size, o);
                string desc = $"{name}: {size.Width}x{size.Height} -> {l.ContentWidth}x{l.ContentHeight} in {l.CanvasWidth}x{l.CanvasHeight}";
                jobs.Add(new ConvertJob(JobKind.Avi, avi, FfmpegArgs.Avi(plan.Video, avi, l, o, VideoLayoutCalculator.EffectiveMode(size, o)), desc, plan.Video));
            }
        }
        if (o.WebMp4 || o.Mp4Only)
        {
            if (fileExists(mp4) && !o.Force && !NeedsRepair(size, o, existingMp4)) skipped.Add(new(JobKind.Mp4, mp4, "exists"));
            else if (!SamePath(plan.Video, mp4))
            {
                var mo = CapBitrate(o, sourceKbps);
                string desc = $"{name}: web MP4 ({(o.WebAspect == WebAspectMode.Keep ? "" : o.WebAspect + ", ")}H.264, max {o.WebHeight}p, {mo.WebKbps} kbit/s)";
                jobs.Add(new ConvertJob(JobKind.Mp4, mp4, FfmpegArgs.Mp4(plan.Video, mp4, mo), desc, plan.Video));
            }
        }
        return new FolderJobs(jobs, skipped);
    }

    /// <summary>The web MP4 never gets a higher video bitrate than the source (floor 400 kbit/s).</summary>
    public static ConvertOptions CapBitrate(ConvertOptions o, int? sourceKbps) =>
        sourceKbps is { } s && s < o.WebKbps ? o with { WebKbps = Math.Max(400, s) } : o;

    public static string Mp4Path(FolderPlan plan) =>
        Path.Combine(plan.OutDir, (plan.OutStem ?? Path.GetFileNameWithoutExtension(plan.Video)) + ".mp4");

    /// <summary>True when an earlier run made the MP4 larger than the current NoUpscale rules allow (2 px tolerance).</summary>
    public static bool NeedsRepair(VideoSize source, ConvertOptions o, VideoSize? existing)
    {
        if (!o.RepairUpscaled || !o.NoUpscale || existing is not { } e) return false;
        var x = VideoLayoutCalculator.ExpectedMp4(source, o);
        return e.Width > x.Width + 2 || e.Height > x.Height + 2;
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
