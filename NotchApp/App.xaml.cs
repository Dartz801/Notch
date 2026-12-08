using System;
using System.Linq;
using System.Threading;
using System.Windows;
using NotchApp.Services;

namespace NotchApp;

public partial class App : Application
{
    private Mutex? _mutex;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Hemat CPU: semua animasi maksimal 40 fps (bawaan WPF 60 fps)
        try
        {
            System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(System.Windows.Media.Animation.Timeline),
                new FrameworkPropertyMetadata { DefaultValue = 40 });
        }
        catch { }

        // Notch mengalah ke aplikasi lain saat CPU sibuk
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; }
        catch { }

        // Pengaturan "Jalankan sebagai administrator": minta izin UAC sekali saat mulai
        bool alreadyTried = e.Args.Contains("--elevated");
        if (AppSettings.Current.RunAsAdmin && !Optimizer.IsAdmin && !alreadyTried)
        {
            if (Optimizer.RelaunchAsAdmin())
            {
                Shutdown();
                return;
            }
            // UAC ditolak: lanjut tanpa admin
        }

        // Cegah aplikasi jalan dua kali (tunggu sebentar jika instance lama sedang menutup)
        _mutex = new Mutex(false, "NotchApp_YudhaPrastyo_SingleInstance");
        bool owned;
        try { owned = _mutex.WaitOne(TimeSpan.FromSeconds(alreadyTried ? 5 : 0)); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }

    /// <summary>Tutup instance ini lalu buka lagi sebagai administrator.</summary>
    public void RestartAsAdmin()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
        if (Optimizer.RelaunchAsAdmin()) Shutdown();
        else
        {
            // UAC ditolak: ambil kembali kunci instance
            _mutex = new Mutex(false, "NotchApp_YudhaPrastyo_SingleInstance");
            try { _mutex.WaitOne(0); } catch { }
        }
    }
}
