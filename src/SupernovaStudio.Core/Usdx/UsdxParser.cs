using System.Globalization;
using System.Text;

namespace SupernovaStudio.Core.Usdx;

/// <summary>
/// Port of main/supernova_lyrics.cpp (firmware repo). Same accept/reject rules and the same limits, so
/// Studio reports what the device would reject. Known difference: numbers use .NET double parsing, so
/// C strtod extras (e.g. hex floats) are rejected here.
/// </summary>
public static class UsdxParser
{
    public const int MaxFileBytes = 64 * 1024;
    public const int MaxNotes = 4096;
    public const int MaxPhrases = 1024;
    public const int MaxLineBytes = 512;

    private readonly record struct Tempo(double Beat, double Bpm, double StartMs);

    public static UsdxParseResult Parse(string text) => Parse(Encoding.UTF8.GetBytes(text));

    public static UsdxParseResult Parse(ReadOnlySpan<byte> data)
    {
        var doc = new UsdxDocument();
        var err = ParseInto(data, doc);
        return err == UsdxError.Ok ? new(err, doc) : new(err, null);
    }

    private static UsdxError ParseInto(ReadOnlySpan<byte> data, UsdxDocument doc)
    {
        int len = data.Length;
        if (len == 0) return UsdxError.Empty;
        if (len > MaxFileBytes) return UsdxError.TooBig;
        if (!ValidUtf8(data)) return UsdxError.InvalidUtf8;

        int pos = len >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;

        bool body = false, hasVersion = false, hasBpm = false;
        uint versionMajor = 1;
        var relativeBase = new long[3];
        byte singer = 0;
        var tempo = new List<Tempo>();
        int noteCount = 0;
        var phrase = new Phrase();
        bool phraseHasNotes = false;

        UsdxError FlushPhrase()
        {
            if (!phraseHasNotes) return UsdxError.Ok;
            if (doc.Phrases.Count >= MaxPhrases) return UsdxError.TooManyPhrases;
            phrase.Singer = singer;
            doc.Phrases.Add(phrase);
            phrase = new Phrase();
            phraseHasNotes = false;
            return UsdxError.Ok;
        }

        int lineNo = -1;
        while (pos < len)
        {
            lineNo++;
            int lineEnd = pos;
            while (lineEnd < len && data[lineEnd] != (byte)'\n') lineEnd++;
            int trimmedEnd = lineEnd;
            if (trimmedEnd > pos && data[trimmedEnd - 1] == (byte)'\r') trimmedEnd--;
            if (trimmedEnd - pos > MaxLineBytes) return UsdxError.LineTooLong;
            var line = data[pos..trimmedEnd];
            pos = lineEnd + (lineEnd < len ? 1 : 0);

            int p = 0, end = line.Length;
            while (p < end && IsBlank(line[p])) p++;
            if (p == end) continue;

            if (!body && line[p] == (byte)'#')
            {
                int colon = p + 1;
                while (colon < end && line[colon] != (byte)':') colon++;
                if (colon == end) return UsdxError.BadHeader;
                var key = line[(p + 1)..colon];
                int value = colon + 1;
                while (value < end && IsBlank(line[value])) value++;
                int valueEnd = end;
                while (valueEnd > value && IsBlank(line[valueEnd - 1])) valueEnd--;
                var val = line[value..valueEnd];
                double ms;

                if (IEquals(key, "TITLE")) doc.Title = Str(val);
                else if (IEquals(key, "ARTIST")) doc.Artist = Str(val);
                else if (IEquals(key, "BPM"))
                {
                    if (!ParseNumber(val, out double bpm) || bpm <= 0 || bpm > 10000) return UsdxError.BadHeader;
                    doc.Bpm = bpm;
                    hasBpm = true;
                }
                else if (IEquals(key, "GAP"))
                {
                    if (!ParseNumber(val, out double gap) || gap < int.MinValue || gap > int.MaxValue) return UsdxError.BadHeader;
                    doc.GapMs = (int)RoundAway(gap);
                }
                else if (IEquals(key, "RELATIVE"))
                {
                    if (!ParseFlag(val, out bool rel)) return UsdxError.BadHeader;
                    doc.Relative = rel;
                }
                else if (IEquals(key, "VERSION"))
                {
                    if (!ParseVersion(val, out versionMajor)) return UsdxError.UnsupportedVersion;
                    hasVersion = true;
                }
                else if (IEquals(key, "VIDEOGAP")) { if (ScaledMs(val, 1000.0, out ms)) doc.VideoGapMs = (int)RoundAway(ms); }
                else if (IEquals(key, "MP3")) { if (doc.Audio.Length == 0) doc.Audio = Str(val); }
                else if (IEquals(key, "START")) { if (ScaledMs(val, 1000.0, out ms) && ms > 0) doc.StartMs = (uint)RoundAway(ms); }
                else if (IEquals(key, "END")) { if (ScaledMs(val, 1.0, out ms) && ms > 0) doc.EndMs = (uint)RoundAway(ms); }
                else if (IEquals(key, "PREVIEWSTART")) { if (ScaledMs(val, 1000.0, out ms) && ms > 0) doc.PreviewMs = (uint)RoundAway(ms); }
                else if (IEquals(key, "AUDIO")) doc.Audio = Str(val);
                else if (IEquals(key, "INSTRUMENTAL")) doc.Instrumental = Str(val);
                else if (IEquals(key, "VOCALS")) doc.Vocals = Str(val);
                else if (IEquals(key, "COVER")) doc.Cover = Str(val);
                else if (IEquals(key, "BACKGROUND")) doc.Background = Str(val);
                else if (IEquals(key, "GENRE")) doc.Genre = Str(val);
                else if (IEquals(key, "LANGUAGE")) doc.Language = Str(val);
                else if (IEquals(key, "YEAR")) doc.Year = Str(val);
                else if (IEquals(key, "EDITION")) doc.Edition = Str(val);
                else if (IEquals(key, "TAGS")) doc.Tags = Str(val);
                else if (IEquals(key, "CREATOR")) doc.Creator = Str(val);
                else if (IEquals(key, "P1")) doc.P1 = Str(val);
                else if (IEquals(key, "P2")) doc.P2 = Str(val);
                continue;
            }

            if (!body && !hasBpm) return UsdxError.BadHeader;
            if (!body) { tempo.Clear(); tempo.Add(new Tempo(0, doc.Bpm, 0)); }
            body = true;
            byte c = line[p];
            if (c == (byte)'E') break;
            if (c == (byte)'P' && p + 1 < end && (line[p + 1] == (byte)'1' || line[p + 1] == (byte)'2'))
            {
                var r = FlushPhrase();
                if (r != UsdxError.Ok) return r;
                singer = (byte)(line[p + 1] - '0');
                doc.Duet = true;
                continue;
            }
            if (c == (byte)'P' || c == (byte)'V') continue;
            if (c == (byte)'B')
            {
                doc.HasTempoChanges = true;
                int q = p + 1;
                if (!ReadDouble(line, ref q, end, out double beat) || !ReadDouble(line, ref q, end, out double bpm) ||
                    bpm <= 0 || bpm > 10000 || beat < 0)
                    return UsdxError.BadNote;
                if (doc.Relative) beat += relativeBase[singer];
                var last = tempo[^1];
                if (beat > last.Beat)
                {
                    double startMs = last.StartMs + (beat - last.Beat) * (60000.0 / (last.Bpm * 4.0));
                    tempo.Add(new Tempo(beat, bpm, startMs));
                }
                else if (beat == last.Beat)
                {
                    tempo[^1] = last with { Bpm = bpm };
                }
                continue;
            }
            if (c == (byte)'-')
            {
                p++;
                if (!ReadInteger(line, ref p, end, out int lineStart) || lineStart < 0) return UsdxError.BadNote;
                bool hasOffset = ReadInteger(line, ref p, end, out int nextOffset);
                long absolute = relativeBase[singer] + lineStart;
                if (phraseHasNotes)
                {
                    if (!TimeFromTicks(tempo, absolute, doc.GapMs, out uint lineEndMs)) return UsdxError.BadNote;
                    phrase.EndMs = Math.Max(phrase.EndMs, lineEndMs);
                }
                var r = FlushPhrase();
                if (r != UsdxError.Ok) return r;
                if (doc.Relative) relativeBase[singer] = hasOffset ? relativeBase[singer] + nextOffset : absolute;
                continue;
            }

            NoteKind kind;
            switch ((char)c)
            {
                case ':': kind = NoteKind.Normal; break;
                case '*': kind = NoteKind.Golden; break;
                case 'F': case 'f': kind = NoteKind.Freestyle; break;
                case 'R': case 'r': kind = NoteKind.Rap; break;
                case 'G': case 'g': kind = NoteKind.GoldenRap; break;
                default:
                    if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) kind = NoteKind.Freestyle;
                    else return UsdxError.BadNote;
                    break;
            }
            if (!ParseNote(line, out long startTick, out long endTick, out sbyte pitch, out string noteText)) return UsdxError.BadNote;
            if (++noteCount > MaxNotes) return UsdxError.TooManyNotes;
            if (!TimeFromTicks(tempo, relativeBase[singer] + startTick, doc.GapMs, out uint sMs) ||
                !TimeFromTicks(tempo, relativeBase[singer] + endTick, doc.GapMs, out uint eMs))
                return UsdxError.BadNote;
            var note = new Note { StartMs = sMs, EndMs = eMs, Pitch = pitch, Kind = kind, Text = noteText, SourceLine = lineNo };
            if (!phraseHasNotes)
            {
                phrase.StartMs = note.StartMs;
                phrase.EndMs = note.EndMs;
                phraseHasNotes = true;
            }
            else
            {
                phrase.StartMs = Math.Min(phrase.StartMs, note.StartMs);
                phrase.EndMs = Math.Max(phrase.EndMs, note.EndMs);
            }
            phrase.Text += note.Text;
            phrase.Notes.Add(note);
        }

        if (hasVersion && versionMajor != 1) return UsdxError.UnsupportedVersion;
        if (!hasBpm) return UsdxError.BadHeader;
        var fr = FlushPhrase();
        if (fr != UsdxError.Ok) return fr;
        if (doc.Phrases.Count == 0) return UsdxError.Empty;
        if (doc.Duet)
        {
            var sorted = doc.Phrases.OrderBy(x => x.StartMs).ToList();   // stable, like std::stable_sort
            doc.Phrases.Clear();
            doc.Phrases.AddRange(sorted);
        }
        return UsdxError.Ok;
    }

    /// <summary>Firmware toDisplayText: curly quotes to ASCII.</summary>
    public static string ToDisplayText(string text) =>
        text.Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201C', '"').Replace('\u201D', '"');

    public static int PhraseAt(UsdxDocument doc, uint timeMs)
    {
        if (doc.Phrases.Count == 0) return 0;
        for (int i = 0; i < doc.Phrases.Count; i++)
            if (timeMs < doc.Phrases[i].EndMs) return i;
        return doc.Phrases.Count - 1;
    }

    public static int NoteAt(Phrase phrase, uint timeMs)
    {
        for (int i = 0; i < phrase.Notes.Count; i++)
            if (timeMs < phrase.Notes[i].EndMs) return i;
        return phrase.Notes.Count == 0 ? 0 : phrase.Notes.Count - 1;
    }

    public const uint CountdownGapMs = 3000;
    public const int CountdownMax = 8;

    public static (int Dots, int Lit) CountdownAt(UsdxDocument doc, uint timeMs)
    {
        if (doc.Phrases.Count == 0) return (0, 0);
        int next = PhraseAt(doc, timeMs);
        uint nextStart = doc.Phrases[next].StartMs;
        if (timeMs >= nextStart) return (0, 0);
        uint gapStart = next > 0 ? doc.Phrases[next - 1].EndMs : 0;
        if (timeMs < gapStart || nextStart <= gapStart || nextStart - gapStart < CountdownGapMs) return (0, 0);
        int dots = (int)((nextStart - gapStart + 500) / 1000);
        if (dots > CountdownMax) dots = CountdownMax;
        int remainSec = (int)((nextStart - timeMs + 999) / 1000);
        return (dots, Math.Max(0, dots - remainSec));
    }

    private static bool IsBlank(byte b) => b == (byte)' ' || b == (byte)'\t';
    private static string Str(ReadOnlySpan<byte> b) => Encoding.UTF8.GetString(b);
    private static long RoundAway(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

    private static bool IEquals(ReadOnlySpan<byte> a, string b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            int x = a[i], y = b[i];
            if (x >= 'a' && x <= 'z') x -= 'a' - 'A';
            if (y >= 'a' && y <= 'z') y -= 'a' - 'A';
            if (x != y) return false;
        }
        return true;
    }

    private static bool ValidUtf8(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length;)
        {
            byte c = data[i];
            if (c < 0x80)
            {
                if (c == 0 || c == 0x7F || (c < 0x20 && c != '\t' && c != '\r' && c != '\n')) return false;
                i++;
                continue;
            }
            uint cp;
            int count;
            if (c >= 0xC2 && c <= 0xDF) { cp = (uint)(c & 0x1F); count = 2; }
            else if (c >= 0xE0 && c <= 0xEF) { cp = (uint)(c & 0x0F); count = 3; }
            else if (c >= 0xF0 && c <= 0xF4) { cp = (uint)(c & 0x07); count = 4; }
            else return false;
            if (i + count > data.Length) return false;
            for (int j = 1; j < count; j++)
            {
                byte d = data[i + j];
                if ((d & 0xC0) != 0x80) return false;
                cp = (cp << 6) | (uint)(d & 0x3F);
            }
            if ((count == 3 && cp < 0x800) || (count == 4 && cp < 0x10000) || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF))
                return false;
            i += count;
        }
        return true;
    }

    private static bool ParseNumber(ReadOnlySpan<byte> bytes, out double result)
    {
        string s = Encoding.UTF8.GetString(bytes).Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);
    }

    private static bool ScaledMs(ReadOnlySpan<byte> bytes, double scale, out double ms)
    {
        ms = 0;
        if (!ParseNumber(bytes, out double v) || v * scale > int.MaxValue || v * scale < int.MinValue) return false;
        ms = v * scale;
        return true;
    }

    private static bool ParseVersion(ReadOnlySpan<byte> v, out uint major)
    {
        major = 0;
        var parts = Str(v).Split('.');
        if (parts.Length != 3) return false;
        return TryVersionPart(parts[0], out major) && TryVersionPart(parts[1], out _) && TryVersionPart(parts[2], out _);
    }

    private static bool TryVersionPart(string s, out uint value)
    {
        value = 0;
        if (s.Length == 0) return false;
        foreach (char ch in s) if (ch < '0' || ch > '9') return false;
        return uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool ParseFlag(ReadOnlySpan<byte> v, out bool value)
    {
        value = false;
        int p = 0, end = v.Length;
        while (p < end && IsBlank(v[p])) p++;
        while (end > p && IsBlank(v[end - 1])) end--;
        var s = v[p..end];
        if (IEquals(s, "yes")) { value = true; return true; }
        return IEquals(s, "no");
    }

    private static bool ReadInteger(ReadOnlySpan<byte> s, ref int p, int end, out int value)
    {
        value = 0;
        while (p < end && IsBlank(s[p])) p++;
        if (p == end) return false;
        bool negative = false;
        if (s[p] == (byte)'+' || s[p] == (byte)'-') { negative = s[p] == (byte)'-'; p++; }
        if (p == end || s[p] < '0' || s[p] > '9') return false;
        ulong parsed = 0;
        ulong limit = negative ? (ulong)int.MaxValue + 1 : int.MaxValue;
        while (p < end && s[p] >= '0' && s[p] <= '9')
        {
            uint digit = (uint)(s[p] - '0');
            if (parsed > (limit - digit) / 10) return false;
            parsed = parsed * 10 + digit;
            p++;
        }
        value = negative ? (parsed == (ulong)int.MaxValue + 1 ? int.MinValue : -(int)parsed) : (int)parsed;
        return true;
    }

    private static bool ReadDouble(ReadOnlySpan<byte> s, ref int p, int end, out double value)
    {
        value = 0;
        while (p < end && IsBlank(s[p])) p++;
        int begin = p;
        while (p < end && !IsBlank(s[p])) p++;
        return begin != p && ParseNumber(s[begin..p], out value);
    }

    // Like the firmware, this reads from byte 1 of the raw line, so a note line with leading blanks is rejected.
    private static bool ParseNote(ReadOnlySpan<byte> line, out long startTick, out long endTick, out sbyte pitch, out string text)
    {
        startTick = endTick = 0;
        pitch = 0;
        text = "";
        int p = 1, end = line.Length;
        if (!ReadInteger(line, ref p, end, out int start) || !ReadInteger(line, ref p, end, out int duration) ||
            !ReadInteger(line, ref p, end, out int pit) || start < 0 || duration <= 0 || pit < sbyte.MinValue || pit > sbyte.MaxValue)
            return false;
        if (p == end || !IsBlank(line[p]) || start > int.MaxValue - duration) return false;
        p++;
        if (p == end) return false;
        startTick = start;
        endTick = (long)start + duration;
        pitch = (sbyte)pit;
        text = Str(line[p..end]);
        return true;
    }

    private static bool TimeFromTicks(List<Tempo> tempo, double ticks, int gap, out uint result)
    {
        result = 0;
        int k = tempo.Count - 1;
        while (k > 0 && tempo[k].Beat > ticks) k--;
        double millis = tempo[k].StartMs + (ticks - tempo[k].Beat) * (60000.0 / (tempo[k].Bpm * 4.0)) + gap;
        if (!double.IsFinite(millis) || millis > uint.MaxValue) return false;
        if (millis < 0) return true;
        result = (uint)Math.Round(millis, MidpointRounding.AwayFromZero);
        return true;
    }
}
