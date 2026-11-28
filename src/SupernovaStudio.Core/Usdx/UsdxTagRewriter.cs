using System.Text;

namespace SupernovaStudio.Core.Usdx;

/// <summary>
/// Rewrites file references in the header of a .txt (#MP3, #AUDIO, ...) after the files were renamed.
/// Operates on text; keep a BOM by decoding with Encoding.UTF8.GetString (not ReadAllText).
/// </summary>
public static class UsdxTagRewriter
{
    private static readonly string[] FileTags = { "MP3", "AUDIO", "INSTRUMENTAL", "VOCALS", "COVER", "BACKGROUND" };

    private static string Key(string name) => name.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    /// <param name="renames">original file name -> new file name (matched ignoring case and NFC/NFD differences).</param>
    public static string RenameFileTags(string text, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return text;
        var map = new Dictionary<string, string>();
        foreach (var kv in renames) map[Key(kv.Key)] = kv.Value;

        var sb = new StringBuilder(text.Length);
        int pos = 0;
        bool body = false;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int lineEnd = nl < 0 ? text.Length : nl + 1;
            string line = text[pos..lineEnd];
            pos = lineEnd;

            string content = line.TrimEnd('\r', '\n');
            string eol = line[content.Length..];
            string trimmed = content.TrimStart('\uFEFF', ' ', '\t');
            if (!body && trimmed.StartsWith('#'))
            {
                int colon = trimmed.IndexOf(':');
                if (colon > 0)
                {
                    string tag = trimmed[1..colon].Trim();
                    string value = trimmed[(colon + 1)..].Trim();
                    if (FileTags.Contains(tag, StringComparer.OrdinalIgnoreCase) && map.TryGetValue(Key(value), out var repl))
                    {
                        int hash = content.IndexOf('#');
                        sb.Append(content[..(hash + 1)]).Append(trimmed[1..colon]).Append(':').Append(repl).Append(eol);
                        continue;
                    }
                }
            }
            else if (trimmed.Length > 0) body = true;
            sb.Append(line);
        }
        return sb.ToString();
    }
}
