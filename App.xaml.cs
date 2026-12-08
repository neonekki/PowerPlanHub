using System.IO;
using System.Windows;
using PowerPlanHub.Services;

namespace PowerPlanHub;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0)
        {
            var first = e.Args[0];

            // Switch -> headless CLI (scriptable, same semantics as the old .bat).
            if (first.StartsWith('-') || first.StartsWith('/'))
            {
                Shutdown(Cli.Run(e.Args));
                return;
            }

            // A .pow dragged onto the exe -> open the GUI and import it right away.
            if (File.Exists(first))
            {
                var win = new MainWindow(first);
                MainWindow = win;
                win.Show();
                return;
            }
        }

        var main = new MainWindow(null);
        MainWindow = main;
        main.Show();
    }
}
