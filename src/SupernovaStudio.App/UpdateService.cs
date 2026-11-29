using System.Windows;
using Velopack;
using Velopack.Sources;

namespace SupernovaStudio.App;

/// <summary>Checks GitHub Releases for a newer installed build and offers to install it. Only works when installed via Velopack.</summary>
public static class UpdateService
{
    private const string RepoUrl = "https://github.com/Bokbacken/Supernova_Studio";

    /// <summary>Called just before the app restarts to apply an update.</summary>
    public static Action? BeforeRestart { get; set; }

    private static UpdateManager Create() => new(new GithubSource(RepoUrl, null, false));

    /// <summary>Returns a status text; asks the user before downloading. <paramref name="silent"/> suppresses "up to date"/error messages.</summary>
    public static async Task<string> CheckAsync(Window? owner, bool silent)
    {
        try
        {
            var mgr = Create();
            if (!mgr.IsInstalled)
            {
                const string msg = "Uppdatering fungerar bara i den installerade versionen.";
                if (!silent) MessageBox.Show(owner, msg, "Uppdatering", MessageBoxButton.OK, MessageBoxImage.Information);
                return msg;
            }
            var info = await mgr.CheckForUpdatesAsync();
            if (info is null)
            {
                const string msg = "Du har senaste versionen.";
                if (!silent) MessageBox.Show(owner, msg, "Uppdatering", MessageBoxButton.OK, MessageBoxImage.Information);
                return msg;
            }
            string ver = info.TargetFullRelease.Version.ToString();
            var ask = MessageBox.Show(owner, $"Version {ver} finns. Ladda ner och starta om nu? (En pågående körning sparas så du kan fortsätta efter omstarten.)", "Uppdatering", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ask != MessageBoxResult.Yes) return $"Version {ver} finns att installera.";
            await mgr.DownloadUpdatesAsync(info);
            BeforeRestart?.Invoke();
            mgr.ApplyUpdatesAndRestart(info);
            return "Startar om för uppdatering…";
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show(owner, "Kunde inte söka uppdatering: " + ex.Message, "Uppdatering", MessageBoxButton.OK, MessageBoxImage.Warning);
            return "Uppdateringskoll misslyckades: " + ex.Message;
        }
    }
}
