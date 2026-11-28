using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SupernovaStudio.Core.Fat;

public enum FatNameMode
{
    /// <summary>Only A-Z a-z 0-9 and a few punctuation marks; åäö -> aao, é -> e. Safest for the device.</summary>
    Ascii,
    /// <summary>Keep non-ASCII letters (normalised to NFC); the same punctuation rules as <see cref="Ascii"/>.</summary>
    Unicode,
}

/// <summary>
/// Turns arbitrary song folder/file names into names that are safe on the device's FAT32 card and in
/// web URLs. Idempotent: sanitising a sanitised name returns it unchanged.
/// </summary>
public static partial class FatName
{
    public const int DefaultMaxStem = 100;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    // Letters whose decomposition does not remove them, plus typographic punctuation.
    private static readonly Dictionary<char, string> Special = new()
    {
        ['ø'] = "o", ['Ø'] = "O", ['æ'] = "ae", ['Æ'] = "AE", ['œ'] = "oe", ['Œ'] = "OE", ['ß'] = "ss",
        ['ð'] = "d", ['Ð'] = "D", ['þ'] = "th", ['Þ'] = "Th", ['đ'] = "d", ['Đ'] = "D", ['ł'] = "l", ['Ł'] = "L", ['ı'] = "i",
        ['\u2018'] = "'", ['\u2019'] = "'", ['\u201A'] = "'", ['\u201C'] = "'", ['\u201D'] = "'", ['\u201E'] = "'",
        ['\u2013'] = "-", ['\u2014'] = "-", ['\u2212'] = "-", ['\u2026'] = "...", ['\u00A0'] = " ",
    };

    /// <summary>Sanitises a folder name (no extension handling).</summary>
    public static string SanitizeFolder(string name, FatNameMode mode = FatNameMode.Ascii, int maxLength = DefaultMaxStem) =>
        Finish(Clean(name, mode), maxLength, checkReserved: true);

    /// <summary>Sanitises a file name; the extension is kept (sanitised separately, never truncated).</summary>
    public static string SanitizeFile(string name, FatNameMode mode = FatNameMode.Ascii, int maxStem = DefaultMaxStem)
    {
        string ext = Path.GetExtension(name);
        string stem = ext.Length > 0 ? name[..^ext.Length] : name;
        string cleanExt = "";
        if (ext.Length > 1)
        {
            string e = Finish(Clean(ext[1..], FatNameMode.Ascii), 16, checkReserved: false).Trim('.');
            if (e.Length > 0) cleanExt = "." + e;
        }
        return Finish(Clean(stem, mode), maxStem, checkReserved: true) + cleanExt;
    }

    private static string Clean(string input, FatNameMode mode)
    {
        string s = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(s.Length);
        foreach (Rune r in s.EnumerateRunes())
        {
            if (mode == FatNameMode.Ascii && Rune.GetUnicodeCategory(r) == UnicodeCategory.NonSpacingMark) continue;
            if (r.IsBmp && Special.TryGetValue((char)r.Value, out var rep)) { sb.Append(rep); continue; }
            sb.Append(r.ToString());
        }
        s = sb.ToString();
        if (mode == FatNameMode.Unicode) s = s.Normalize(NormalizationForm.FormC);

        s = ColonRegex().Replace(s, " - ");
        s = AndRegex().Replace(s, " and ");

        sb.Clear();
        foreach (Rune r in s.EnumerateRunes())
        {
            if (r.IsAscii)
            {
                char c = (char)r.Value;
                if (char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-' or '(' or ')' or '[' or ']' or ',' or '\'' or '!') sb.Append(c);
                else if (c == '"') sb.Append('\'');
                else if (c == '\t') sb.Append(' ');
                else if (c < 0x20 || c == 0x7F) { }
                else sb.Append('_');
            }
            else if (mode == FatNameMode.Unicode && (Rune.IsLetterOrDigit(r) ||
                     Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                sb.Append(r.ToString());
            else if (Rune.IsWhiteSpace(r)) sb.Append(' ');
            else sb.Append('_');
        }
        return sb.ToString();
    }

    private static string Finish(string s, int maxLength, bool checkReserved)
    {
        s = SpacesRegex().Replace(s, " ");
        s = UnderscoresRegex().Replace(s, "_");
        if (s.Length > maxLength)
        {
            int cut = maxLength;
            if (char.IsLowSurrogate(s[cut])) cut--;
            s = s[..cut];
        }
        s = s.Trim(' ').TrimEnd('.', ' ');
        if (s.Length == 0) return "_";
        if (checkReserved)
        {
            int dot = s.IndexOf('.');
            string head = dot >= 0 ? s[..dot] : s;
            if (Reserved.Contains(head.TrimEnd())) s = "_" + s;
        }
        return s;
    }

    [GeneratedRegex(@"\s*:\s*")]
    private static partial Regex ColonRegex();

    // "A + B" and "A & B" read as "A and B"; "AC&DC" becomes "AC_DC" via the character rules.
    [GeneratedRegex(@"\s+[&+]\s+")]
    private static partial Regex AndRegex();

    [GeneratedRegex(@" {2,}")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"_{2,}")]
    private static partial Regex UnderscoresRegex();
}

/// <summary>Hands out unique (case-insensitive, as FAT) names per output directory.</summary>
public sealed class NameAllocator
{
    private readonly Dictionary<string, HashSet<string>> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Dir, string Original), string> _assigned = new();

    /// <summary>Same (directory, original) always returns the same result; different originals never share a name.</summary>
    public string Allocate(string outDir, string original, string sanitized, bool isFile = true)
    {
        if (_assigned.TryGetValue((outDir, original), out var known)) return known;
        if (!_used.TryGetValue(outDir, out var set)) _used[outDir] = set = new(StringComparer.OrdinalIgnoreCase);
        string ext = isFile ? Path.GetExtension(sanitized) : "";
        string stem = ext.Length > 0 ? sanitized[..^ext.Length] : sanitized;
        string candidate = sanitized;
        for (int n = 2; !set.Add(candidate); n++) candidate = $"{stem} ({n}){ext}";
        _assigned[(outDir, original)] = candidate;
        return candidate;
    }
}
