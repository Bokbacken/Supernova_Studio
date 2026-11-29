using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace SupernovaStudio.App;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var asm = Assembly.GetExecutingAssembly();
        string v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "?";
        int plus = v.IndexOf('+');
        if (plus > 0) v = v.Substring(0, plus);
        VersionText.Text = "Version " + v;
        InfoText.Text = $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n" +
                        "Konvertering med ffmpeg (installeras separat). Inget här är verifierat på enheten förrän du testat på hårdvaran.";
    }

    private async void CheckUpdate(object sender, RoutedEventArgs e) => await UpdateService.CheckAsync(this, silent: false);

    private void OpenLink(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception) { }
        e.Handled = true;
    }
}
