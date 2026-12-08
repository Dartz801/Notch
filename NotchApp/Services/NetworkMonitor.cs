using System;
using System.Net.NetworkInformation;
using Windows.Networking.Connectivity;

namespace NotchApp.Services;

/// <summary>Kecepatan download/upload dan status koneksi internet.</summary>
internal sealed class NetworkMonitor
{
    private long _rx, _tx;
    private DateTime _sampledAt = DateTime.MinValue;
    private bool _connected;
    private string _name = "";

    /// <summary>Dipanggil (dari thread lain) saat Windows melaporkan perubahan jaringan.</summary>
    public event Action? StatusMaybeChanged;

    public void Start()
    {
        _connected = ReadStatus(out _name, out _);
        try
        {
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += _ => StatusMaybeChanged?.Invoke();
        }
        catch
        {
            // tidak tersedia
        }
    }

    /// <summary>Kembalikan perubahan status jika memang berubah sejak terakhir dicek.</summary>
    public (bool Connected, string Name, bool Wifi)? CheckChange()
    {
        bool connected = ReadStatus(out var name, out var wifi);
        if (connected == _connected && name == _name) return null;
        bool wasConnected = _connected;
        _connected = connected;
        _name = name;
        // Ganti nama jaringan tanpa putus juga dilaporkan sebagai "tersambung"
        if (!connected && !wasConnected) return null;
        return (connected, name, wifi);
    }

    private static bool ReadStatus(out string name, out bool wifi)
    {
        name = "";
        wifi = false;
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) return false;
            name = profile.ProfileName ?? "";
            wifi = profile.IsWlanConnectionProfile;
            return profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch
        {
            return false;
        }
    }

    public void ResetSpeed() => _sampledAt = DateTime.MinValue;

    /// <summary>Byte per detik sejak pemanggilan sebelumnya (dipakai hanya saat notch terbuka).</summary>
    public (double Down, double Up) SampleSpeed()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var st = ni.GetIPStatistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
                catch { }
            }
        }
        catch { }

        var now = DateTime.UtcNow;
        double dt = (now - _sampledAt).TotalSeconds;
        (double, double) result = (-1, -1); // -1 = belum ada data
        if (_sampledAt != DateTime.MinValue && dt > 0.2 && dt < 10)
            result = (Math.Max(0, (rx - _rx) / dt), Math.Max(0, (tx - _tx) / dt));

        _rx = rx;
        _tx = tx;
        _sampledAt = now;
        return result;
    }
}
