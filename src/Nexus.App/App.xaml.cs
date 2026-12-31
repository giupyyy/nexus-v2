using System.Windows;
using Nexus.App.Services.Tracking;

namespace Nexus.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Worker mode: NEXUS.exe --replay-worker <replay-copy> <normal|events>
        // Runs the Fortnite replay parser in a separate process, prints one JSON line and exits.
        if (e.Args.Length > 0 && string.Equals(e.Args[0], ReplayWorker.Flag, StringComparison.OrdinalIgnoreCase))
        {
            var code = ReplayWorker.Run(e.Args);
            Environment.Exit(code);
            return;
        }

        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
