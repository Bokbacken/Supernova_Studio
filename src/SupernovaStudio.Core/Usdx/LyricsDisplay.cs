namespace SupernovaStudio.Core.Usdx;

/// <summary>What the sing-along view shows at one moment.</summary>
public readonly record struct LyricsFrame(
    string Sung, string Rest, string Next, int Dots, int LitDots, byte Singer);

/// <summary>
/// Mirrors drawLyrics() in main/web/supernova-play.html: current line with the sung part
/// highlighted, the next line, and countdown dots over the last 5 s of a gap of 3 s or more.
/// </summary>
public static class LyricsDisplay
{
    private static string Text(Phrase p) => string.Concat(p.Notes.Select(n => n.Text));

    private static int PhraseAt(IReadOnlyList<Phrase> ps, double ms)
    {
        int lo = 0, hi = ps.Count - 1, r = -1;
        while (lo <= hi)
        {
            int m = (lo + hi) >> 1;
            if (ps[m].StartMs <= ms) { r = m; lo = m + 1; } else hi = m - 1;
        }
        return r;
    }

    public static LyricsFrame At(UsdxDocument doc, double ms)
    {
        var ps = doc.Phrases;
        if (ps.Count == 0) return default;
        int i = PhraseAt(ps, ms);
        Phrase? next = i + 1 < ps.Count ? ps[i + 1] : null;
        Phrase? cur = i >= 0 ? ps[i] : null;
        int dots = 0, lit = 0;
        bool hide = false;
        if (cur is null || ms > cur.EndMs)
        {
            var upcoming = cur is not null ? next : ps[0];
            double from = cur?.EndMs ?? 0;
            double gap = upcoming is null ? 0 : upcoming.StartMs - from;
            double lead = Math.Min(gap, 5000), left = upcoming is null ? 0 : upcoming.StartMs - ms;
            if (upcoming is not null && gap >= 3000)
            {
                hide = left > lead;
                if (hide) cur = null;
                else
                {
                    dots = (int)Math.Min(8, Math.Max(1, Math.Round(lead / 1000)));
                    lit = (int)Math.Min(dots, Math.Floor((lead - left) / lead * dots));
                }
            }
        }
        string sung = "", rest = "";
        if (cur is not null)
        {
            sung = string.Concat(cur.Notes.Where(n => n.StartMs <= ms).Select(n => n.Text));
            string full = Text(cur);
            rest = full[Math.Min(sung.Length, full.Length)..];
        }
        string nxt = next is not null && !hide ? Text(next) : "";
        return new LyricsFrame(sung, rest, nxt, dots, lit, cur?.Singer ?? 0);
    }
}
