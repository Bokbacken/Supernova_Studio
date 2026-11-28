using Velopack;

namespace SupernovaStudio.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: handles installer/updater hooks and exits when invoked by them.
        VelopackApp.Build().Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
