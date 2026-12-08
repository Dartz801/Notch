using System.Threading;
using System.Windows;

namespace NotchApp;

public partial class App : Application
{
    private Mutex? _mutex;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Cegah aplikasi jalan dua kali
        _mutex = new Mutex(true, "NotchApp_YudhaPrastyo_SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }
}
