using System.Configuration;
using System.Data;
using System.Windows;

namespace SupernovaStudio.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, a) =>
        {
            a.Handled = true;
            MessageBox.Show("Oväntat fel (programmet fortsätter): " + a.Exception.Message, "Supernova Studio");
        };
        base.OnStartup(e);
    }
}

