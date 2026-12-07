using System.Windows;
using System.Windows.Threading;

namespace DocSorter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        window.Show();

        if (!e.Args.Contains("--smoke")) return;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(8000) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.Close();
            Shutdown(0);
        };
        timer.Start();
    }
}
