using System.IO;
using System.Text.Json;

namespace SupernovaStudio.App;

/// <summary>Saved to %APPDATA%\SupernovaStudio\settings.json.</summary>
public sealed class AppSettings
{
    public const int MaxHistory = 15;

    public Dictionary<string, List<string>> History { get; set; } = new();
    public Dictionary<string, string> Values { get; set; } = new();

    private static string PathFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SupernovaStudio", "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(PathFile))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Current = new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathFile)!);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public List<string> GetHistory(string key) =>
        History.TryGetValue(key, out var l) ? l : (History[key] = new());

    /// <summary>Most recent first, no duplicates.</summary>
    public void Remember(string key, string value)
    {
        value = value.Trim();
        if (value.Length == 0) return;
        var l = GetHistory(key);
        l.RemoveAll(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        l.Insert(0, value);
        if (l.Count > MaxHistory) l.RemoveRange(MaxHistory, l.Count - MaxHistory);
    }

    public string Get(string key, string fallback = "") => Values.TryGetValue(key, out var v) ? v : fallback;
    public void Set(string key, string value) => Values[key] = value;
}
