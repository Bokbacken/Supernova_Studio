using System.IO;
using System.Text.Json;

namespace SupernovaStudio.App;

/// <summary>An interrupted conversion run: paths, sorting/filter and which folders were unchecked. Saved to %APPDATA%\SupernovaStudio\session.json.</summary>
public sealed class SessionState
{
    public string Source { get; set; } = "";
    public string Dest { get; set; } = "";
    public int Sort { get; set; }
    public string Filter { get; set; } = "";
    public List<string> Unchecked { get; set; } = new();
    public DateTime Saved { get; set; } = DateTime.Now;

    private static string PathFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SupernovaStudio", "session.json");

    public void Save()
    {
        try
        {
            Saved = DateTime.Now;
            Directory.CreateDirectory(Path.GetDirectoryName(PathFile)!);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static SessionState? Load()
    {
        try { return File.Exists(PathFile) ? JsonSerializer.Deserialize<SessionState>(File.ReadAllText(PathFile)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Clear()
    {
        try { if (File.Exists(PathFile)) File.Delete(PathFile); } catch (IOException) { }
    }
}
