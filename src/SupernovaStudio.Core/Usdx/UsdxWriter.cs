using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SupernovaStudio.Core.Usdx;

public sealed record UsdxWriteResult(
    string? Text, string? Error, int NewGapMs, int ChangedNotes, double MaxErrorMs, bool VideoGapChanged);

/// <summary>
/// Writes timing edits made on a UsdxDocument back into the original .txt. Only the lines that change are touched,
/// so tags, lyrics, line endings and BOM stay as they were. A common shift of the first note goes into #GAP (exact
/// to the millisecond); other notes are rounded to whole beats, which is what the format can express.
/// Not supported (returns an error): #RELATIVE files and files with BPM changes.
/// </summary>
public static class UsdxWriter
{
    private static readonly Regex NoteLine = new(@"^(?<k>\S)(?<s1>[ \t]*)(?<a>-?\d+)(?<s2>[ \t]+)(?<b>\d+)(?<s3>[ \t]+)(?<c>[+-]?\d+)(?<rest>[ \t].*)$", RegexOptions.Compiled);
    private static readonly Regex BreakLine = new(@"^(?<k>-[ \t]*)(?<a>-?\d+)(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex TagLine = new(@"^(?<pre>[ \t]*#(?<tag>[A-Za-z0-9_]+)[ \t]*:)(?<val>.*)$", RegexOptions.Compiled);

    public static UsdxWriteResult Apply(string originalText, UsdxDocument edited)
    {
        var parsed = UsdxParser.Parse(Encoding.UTF8.GetBytes(originalText));
        if (!parsed.Success) return Fail($"Originalfilen kan inte tolkas ({parsed.Error}).");
        var orig = parsed.Document!;
        if (orig.Relative) return Fail("#RELATIVE-filer stöds inte för skrivning än.");
        if (orig.HasTempoChanges) return Fail("Filer med BPM-ändringar (B-rader) stöds inte för skrivning än.");

        var oNotes = orig.Phrases.SelectMany(p => p.Notes).OrderBy(n => n.SourceLine).ToList();
        var eNotes = edited.Phrases.SelectMany(p => p.Notes).OrderBy(n => n.SourceLine).ToList();
        if (oNotes.Count != eNotes.Count || oNotes.Zip(eNotes).Any(z => z.First.SourceLine != z.Second.SourceLine))
            return Fail("Noterna i editorn matchar inte filen (har filen ändrats?).");

        double beatMs = 15000.0 / orig.Bpm;
        int deltaFirst = (int)((long)eNotes[0].StartMs - oNotes[0].StartMs);
        int newGap = orig.GapMs + deltaFirst;

        var byLine = new Dictionary<int, (Note O, Note E)>();
        for (int i = 0; i < oNotes.Count; i++) byLine[oNotes[i].SourceLine] = (oNotes[i], eNotes[i]);

        var lines = SplitKeepEol(originalText);
        var oldBeats = new Dictionary<int, (long S, long D)>();
        var newBeats = new Dictionary<int, (long S, long D)>();
        double maxErr = 0;
        int changed = 0;

        foreach (var (lineNo, pair) in byLine)
        {
            var m = NoteLine.Match(lines[lineNo].Content);
            if (!m.Success) return Fail($"Rad {lineNo + 1} kunde inte tolkas för skrivning.");
            long oa = long.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture);
            long ob = long.Parse(m.Groups["b"].Value, CultureInfo.InvariantCulture);
            oldBeats[lineNo] = (oa, ob);
            var (o, e) = pair;
            bool sameShape = (long)e.EndMs - e.StartMs == (long)o.EndMs - o.StartMs;
            bool shiftedLikeFirst = (long)e.StartMs - o.StartMs == deltaFirst;
            if (sameShape && shiftedLikeFirst) { newBeats[lineNo] = (oa, ob); continue; }

            long na = Math.Max(0, (long)Math.Round((e.StartMs - (double)newGap) / beatMs, MidpointRounding.AwayFromZero));
            long nb = Math.Max(1, (long)Math.Round(((double)e.EndMs - e.StartMs) / beatMs, MidpointRounding.AwayFromZero));
            newBeats[lineNo] = (na, nb);
            if (na == oa && nb == ob) continue;
            changed++;
            maxErr = Math.Max(maxErr, Math.Abs(na * beatMs + newGap - e.StartMs));
            maxErr = Math.Max(maxErr, Math.Abs((na + nb) * beatMs + newGap - e.EndMs));
            lines[lineNo] = lines[lineNo] with
            {
                Content = $"{m.Groups["k"].Value}{m.Groups["s1"].Value}{na}{m.Groups["s2"].Value}{nb}{m.Groups["s3"].Value}{m.Groups["c"].Value}{m.Groups["rest"].Value}",
            };
        }

        // Phrase breaks follow the notes around them but stay between the previous note's end and the next note's start.
        var noteLines = byLine.Keys.OrderBy(x => x).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            var m = BreakLine.Match(lines[i].Content);
            if (!m.Success || byLine.ContainsKey(i) || !IsBody(lines, i)) continue;
            long n = long.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture);
            int next = noteLines.FirstOrDefault(l => l > i, -1), prev = noteLines.LastOrDefault(l => l < i, -1);
            long moved = n;
            if (next >= 0) moved = n + (newBeats[next].S - oldBeats[next].S);
            else if (prev >= 0) moved = n + ((newBeats[prev].S + newBeats[prev].D) - (oldBeats[prev].S + oldBeats[prev].D));
            if (prev >= 0) moved = Math.Max(moved, newBeats[prev].S + newBeats[prev].D);
            if (next >= 0) moved = Math.Min(moved, newBeats[next].S);
            moved = Math.Max(0, moved);
            if (moved != n) lines[i] = lines[i] with { Content = $"{m.Groups["k"].Value}{moved}{m.Groups["rest"].Value}" };
        }

        bool videoChanged = edited.VideoGapMs != orig.VideoGapMs;
        lines = SetHeader(lines, "GAP", newGap != orig.GapMs, newGap.ToString(CultureInfo.InvariantCulture));
        lines = SetHeader(lines, "VIDEOGAP", videoChanged,
            (edited.VideoGapMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        lines = SetHeader(lines, "START", edited.StartMs != orig.StartMs,
            edited.StartMs == 0 ? null : (edited.StartMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        lines = SetHeader(lines, "END", edited.EndMs != orig.EndMs,
            edited.EndMs == 0 ? null : edited.EndMs.ToString(CultureInfo.InvariantCulture));

        string text = string.Concat(lines.Select(l => l.Content + l.Eol));

        var check = UsdxParser.Parse(Encoding.UTF8.GetBytes(text));
        if (!check.Success) return Fail($"Resultatet skulle inte kunna tolkas ({check.Error}); inget skrevs.");
        var cNotes = check.Document!.Phrases.SelectMany(p => p.Notes).OrderBy(n => n.SourceLine).ToList();
        if (cNotes.Count != eNotes.Count) return Fail("Antalet noter ändrades vid skrivning; inget skrevs.");

        return new UsdxWriteResult(text, null, newGap, changed, maxErr, videoChanged);
    }

    private static UsdxWriteResult Fail(string e) => new(null, e, 0, 0, 0, false);

    private readonly record struct Line(string Content, string Eol);

    private static List<Line> SplitKeepEol(string text)
    {
        var res = new List<Line>();
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl + 1;
            string raw = text[pos..end];
            string content = raw.TrimEnd('\r', '\n');
            res.Add(new Line(content, raw[content.Length..]));
            pos = end;
        }
        return res;
    }

    private static bool IsBody(List<Line> lines, int index)
    {
        for (int i = 0; i < index; i++)
        {
            string t = lines[i].Content.TrimStart('\uFEFF', ' ', '\t');
            if (t.Length > 0 && !t.StartsWith('#')) return true;
        }
        return false;
    }

    private static List<Line> SetHeader(List<Line> lines, string tag, bool needed, string? value)
    {
        if (!needed) return lines;
        int firstBody = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            string t = lines[i].Content.TrimStart('\uFEFF', ' ', '\t');
            if (t.Length > 0 && !t.StartsWith('#')) { firstBody = i; break; }
            var m = TagLine.Match(lines[i].Content.TrimStart('\uFEFF'));
            if (m.Success && m.Groups["tag"].Value.Equals(tag, StringComparison.OrdinalIgnoreCase))
            {
                int bom = lines[i].Content.Length - lines[i].Content.TrimStart('\uFEFF').Length;
                if (value is null) { lines.RemoveAt(i); return lines; }
                lines[i] = lines[i] with { Content = lines[i].Content[..bom] + m.Groups["pre"].Value + value };
                return lines;
            }
        }
        if (value is null) return lines;
        string eol = lines.Select(l => l.Eol).FirstOrDefault(e => e.Length > 0) ?? "\n";
        lines.Insert(firstBody, new Line($"#{tag}:{value}", eol));
        return lines;
    }
}
