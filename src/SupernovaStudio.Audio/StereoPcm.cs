using System.Diagnostics;
using System.Numerics;

namespace SupernovaStudio.Audio;

public enum ChannelFilter { Mid, Side, Left, Right }

/// <summary>Decoded stereo audio (float, -1..1).</summary>
public sealed class StereoPcm
{
    public StereoPcm(float[] left, float[] right, int sampleRate) { Left = left; Right = right; SampleRate = sampleRate; }
    public float[] Left { get; }
    public float[] Right { get; }
    public int SampleRate { get; }
    public int Length => Left.Length;
    public double DurationSeconds => (double)Length / SampleRate;

    /// <summary>Mid = (L+R)/2, Side = (L-R)/2 (centre-panned vocals cancel in Side).</summary>
    public float[] Apply(ChannelFilter f)
    {
        switch (f)
        {
            case ChannelFilter.Left: return Left;
            case ChannelFilter.Right: return Right;
        }
        var o = new float[Length];
        for (int i = 0; i < o.Length; i++) o[i] = f == ChannelFilter.Mid ? (Left[i] + Right[i]) * 0.5f : (Left[i] - Right[i]) * 0.5f;
        return o;
    }

    public static string[] DecodeArgs(string input, int sampleRate = 44100) => new[]
    {
        "-v", "error", "-i", input, "-vn", "-ac", "2", "-ar", sampleRate.ToString(), "-f", "f32le", "pipe:1",
    };

    public static StereoPcm FromInterleaved(ReadOnlySpan<byte> bytes, int sampleRate)
    {
        int n = bytes.Length / 8;
        var l = new float[n]; var r = new float[n];
        var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes[..(n * 8)]);
        for (int i = 0; i < n; i++) { l[i] = f[2 * i]; r[i] = f[2 * i + 1]; }
        return new StereoPcm(l, r, sampleRate);
    }

    public static async Task<StereoPcm> DecodeAsync(string ffmpeg, string input, int sampleRate = 44100, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in DecodeArgs(input, sampleRate)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("cannot start ffmpeg");
        var err = p.StandardError.ReadToEndAsync(ct);
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new IOException($"ffmpeg failed: {(await err).Trim()}");
        return FromInterleaved(ms.GetBuffer().AsSpan(0, (int)ms.Length), sampleRate);
    }
}

/// <summary>Waveform min/max per pixel for any zoom range, scanned from raw samples (no precomputed pyramid needed at song size).</summary>
public static class Waveform
{
    public static (float[] Min, float[] Max) Peaks(float[] samples, int sampleRate, double startSec, double endSec, int pixels)
    {
        var mn = new float[pixels]; var mx = new float[pixels];
        double perPx = (endSec - startSec) * sampleRate / pixels;
        for (int x = 0; x < pixels; x++)
        {
            int a = (int)Math.Clamp(startSec * sampleRate + x * perPx, 0, samples.Length);
            int b = (int)Math.Clamp(startSec * sampleRate + (x + 1) * perPx, 0, samples.Length);
            if (b <= a) b = Math.Min(a + 1, samples.Length);
            float lo = 0, hi = 0;
            for (int i = a; i < b; i++) { float v = samples[i]; if (v < lo) lo = v; if (v > hi) hi = v; }
            mn[x] = lo; mx[x] = hi;
        }
        return (mn, mx);
    }
}

public static class Alignment
{
    /// <summary>Seconds by which b is delayed relative to a (b(t) ≈ a(t - lag)); negative means b is earlier. Coarse FFT correlation, refined at full rate.</summary>
    public static double FindLagSeconds(float[] a, float[] b, int sampleRate, double maxLagSeconds = 30)
    {
        const int Decim = 8;
        var da = Decimate(a, Decim); var db = Decimate(b, Decim);
        int n = 1; while (n < da.Length + db.Length) n <<= 1;
        var fa = new Complex[n]; var fb = new Complex[n];
        for (int i = 0; i < da.Length; i++) fa[i] = da[i];
        for (int i = 0; i < db.Length; i++) fb[i] = db[i];
        Fft(fa, false); Fft(fb, false);
        for (int i = 0; i < n; i++) fa[i] = Complex.Conjugate(fa[i]) * fb[i];
        Fft(fa, true);
        int maxLag = (int)(maxLagSeconds * sampleRate / Decim);
        int best = 0; double bv = double.MinValue;
        for (int k = -maxLag; k <= maxLag; k++)
        {
            int idx = k >= 0 ? k : n + k;
            if (idx < 0 || idx >= n || (k >= 0 && k >= db.Length) || (k < 0 && -k >= da.Length)) continue;
            double v = fa[idx].Real;
            if (v > bv) { bv = v; best = k; }
        }
        int coarse = best * Decim, bestFine = coarse; double bf = double.MinValue;
        for (int k = coarse - Decim; k <= coarse + Decim; k++)
        {
            double s = 0;
            int from = Math.Max(0, -k), to = Math.Min(a.Length, b.Length - k);
            int step = Math.Max(1, (to - from) / 400000);
            for (int i = from; i < to; i += step) s += (double)a[i] * b[i + k];
            if (s > bf) { bf = s; bestFine = k; }
        }
        return (double)bestFine / sampleRate;
    }

    /// <summary>shifted(original) - g*karaoke: what remains is mostly the vocals that the karaoke version lacks. lag = FindLagSeconds(karaoke, original).</summary>
    public static float[] Difference(float[] karaoke, float[] original, int sampleRate, double originalLagSeconds)
    {
        int lag = (int)Math.Round(originalLagSeconds * sampleRate);
        var o = new float[karaoke.Length];
        double num = 0, den = 1e-12;
        for (int i = 0; i < karaoke.Length; i++)
        {
            int j = i + lag;
            if (j < 0 || j >= original.Length) continue;
            num += (double)karaoke[i] * original[j]; den += (double)karaoke[i] * karaoke[i];
        }
        float g = (float)(num / den);
        for (int i = 0; i < o.Length; i++)
        {
            int j = i + lag;
            o[i] = (j >= 0 && j < original.Length) ? original[j] - g * karaoke[i] : 0f;
        }
        return o;
    }

    private static float[] Decimate(float[] s, int f)
    {
        var o = new float[s.Length / f];
        for (int i = 0; i < o.Length; i++) { float a = 0; for (int j = 0; j < f; j++) a += s[i * f + j]; o[i] = a / f; }
        return o;
    }

    private static void Fft(Complex[] x, bool inverse)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (int j = 0; j < len / 2; j++)
                {
                    var u = x[i + j]; var v = x[i + j + len / 2] * w;
                    x[i + j] = u + v; x[i + j + len / 2] = u - v;
                    w *= wl;
                }
            }
        }
        if (inverse) for (int i = 0; i < n; i++) x[i] /= n;
    }
}

public static class VocalDetector
{
    /// <summary>First time (seconds) the 20 ms RMS exceeds fraction × the 95th-percentile RMS for at least minHoldMs; null if never. A suggestion, not a certainty.</summary>
    public static double? FirstActiveSeconds(float[] s, int sampleRate, double fraction = 0.15, int minHoldMs = 100)
    {
        int win = Math.Max(1, sampleRate / 50);
        int frames = s.Length / win;
        if (frames == 0) return null;
        var rms = new double[frames];
        for (int f = 0; f < frames; f++) { double a = 0; for (int i = 0; i < win; i++) { double v = s[f * win + i]; a += v * v; } rms[f] = Math.Sqrt(a / win); }
        var sorted = rms.OrderBy(v => v).ToArray();
        double top = sorted[(int)(sorted.Length * 0.95)];
        if (top <= 1e-6) return null;
        double th = top * fraction;
        int hold = Math.Max(1, minHoldMs / 20);
        for (int f = 0; f + hold <= frames; f++)
        {
            bool ok = true;
            for (int h = 0; h < hold; h++) if (rms[f + h] < th) { ok = false; break; }
            if (ok) return (double)f * win / sampleRate;
        }
        return null;
    }
}
