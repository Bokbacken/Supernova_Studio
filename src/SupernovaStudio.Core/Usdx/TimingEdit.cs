namespace SupernovaStudio.Core.Usdx;

/// <summary>One recorded timing change, for the running total shown in the editor.</summary>
public sealed record TimingEntry(string Description, double DeltaMs, double AtMs);

/// <summary>Running record of delays added or removed. Stretches count as 0 ms but are listed.</summary>
public sealed class TimingLedger
{
    private readonly List<TimingEntry> _entries = new();
    public IReadOnlyList<TimingEntry> Entries => _entries;
    public double AddedMs => _entries.Where(e => e.DeltaMs > 0).Sum(e => e.DeltaMs);
    public double RemovedMs => -_entries.Where(e => e.DeltaMs < 0).Sum(e => e.DeltaMs);
    public double NetMs => _entries.Sum(e => e.DeltaMs);
    public void Add(TimingEntry e) => _entries.Add(e);
    public void Clear() => _entries.Clear();
}

/// <summary>
/// Pure edits of note/phrase times (milliseconds, as in UsdxDocument). Typical uses: add a delay at some point so every
/// later note moves equally; or map the whole song linearly from a new first/last word when the video was a different speed.
/// </summary>
public static class TimingEdit
{
    /// <summary>Everything starting at or after fromMs moves by deltaMs (negative = earlier). Notes that straddle fromMs are lengthened/shortened.</summary>
    public static void ShiftFrom(UsdxDocument d, double fromMs, double deltaMs, TimingLedger? ledger = null)
    {
        Map(d, t => t >= fromMs ? t + deltaMs : t);
        ledger?.Add(new($"{(deltaMs >= 0 ? "+" : "")}{deltaMs:0.#} ms from {fromMs:0.#} ms", deltaMs, fromMs));
    }

    /// <summary>Moves the whole song (all notes) by deltaMs.</summary>
    public static void ShiftAll(UsdxDocument d, double deltaMs, TimingLedger? ledger = null) => ShiftFrom(d, double.NegativeInfinity, deltaMs, ledger);

    /// <summary>Linear remap so oldFirst->newFirst and oldLast->newLast (fixes a wrong playback speed or trimmed video).</summary>
    public static void Stretch(UsdxDocument d, double oldFirstMs, double oldLastMs, double newFirstMs, double newLastMs, TimingLedger? ledger = null)
    {
        if (oldLastMs <= oldFirstMs || newLastMs <= newFirstMs) throw new ArgumentException("last must be after first");
        double k = (newLastMs - newFirstMs) / (oldLastMs - oldFirstMs);
        Map(d, t => newFirstMs + (t - oldFirstMs) * k);
        ledger?.Add(new($"stretch x{k:0.#####}: {oldFirstMs:0.#}..{oldLastMs:0.#} -> {newFirstMs:0.#}..{newLastMs:0.#} ms", 0, oldFirstMs));
    }

    public static (uint First, uint Last)? SpanMs(UsdxDocument d)
    {
        var notes = d.Phrases.SelectMany(p => p.Notes).ToList();
        return notes.Count == 0 ? null : (notes.Min(n => n.StartMs), notes.Max(n => n.EndMs));
    }

    private static uint Clamp(double t) => t <= 0 ? 0u : (uint)Math.Round(t, MidpointRounding.AwayFromZero);

    private static void Map(UsdxDocument d, Func<double, double> f)
    {
        foreach (var p in d.Phrases)
        {
            foreach (var n in p.Notes)
            {
                uint s = Clamp(f(n.StartMs)), e = Clamp(f(n.EndMs));
                n.StartMs = s;
                n.EndMs = Math.Max(s, e);
            }
            uint ps = Clamp(f(p.StartMs)), pe = Clamp(f(p.EndMs));
            if (p.Notes.Count > 0) { ps = Math.Min(ps, p.Notes.Min(n => n.StartMs)); pe = Math.Max(pe, p.Notes.Max(n => n.EndMs)); }
            p.StartMs = ps;
            p.EndMs = Math.Max(ps, pe);
        }
    }
}
