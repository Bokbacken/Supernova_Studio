using System.Text;

namespace SupernovaStudio.Core.Usdx;

/// <summary>Artist/title/genre/year from a song's .txt header, for sorting and picking songs. Reads only the header lines.</summary>
public sealed record SongMeta(string Artist, string Title, string Genre, string Year, string Language = "", string Edition = "")
{
    public static readonly SongMeta Empty = new("", "", "", "");

    /// <summary>First .txt in the folder; <see cref="Empty"/> when missing or unreadable.</summary>
    public static SongMeta ReadFolder(string folder)
    {
        try
        {
            string? txt = Directory.EnumerateFiles(folder, "*.txt").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (txt is null) return Empty;
            using var r = new StreamReader(txt, new UTF8Encoding(false), true);
            var lines = new List<string>();
            for (string? l; (l = r.ReadLine()) is not null && lines.Count < 200;)
            {
                if (l.Length > 0 && l[0] != '#') break;
                lines.Add(l);
            }
            return ParseHeader(lines);
        }
        catch (Exception) { return Empty; }
    }

    public static SongMeta ParseHeader(IEnumerable<string> lines)
    {
        string artist = "", title = "", genre = "", year = "", language = "", edition = "";
        foreach (string raw in lines)
        {
            string l = raw.TrimStart('\uFEFF');
            int c = l.IndexOf(':');
            if (l.Length == 0 || l[0] != '#' || c < 2) continue;
            string key = l.Substring(1, c - 1).Trim().ToUpperInvariant(), v = l.Substring(c + 1).Trim();
            switch (key)
            {
                case "ARTIST": artist = v; break;
                case "TITLE": title = v; break;
                case "GENRE": genre = v; break;
                case "YEAR": year = v; break;
                case "LANGUAGE": language = v; break;
                case "EDITION": edition = v; break;
            }
        }
        return new SongMeta(artist, title, genre, year, language, edition);
    }
}
