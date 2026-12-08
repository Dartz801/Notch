using System;
using System.IO;
using System.Text.Json;

namespace NotchApp.Services;

/// <summary>Pengaturan Notch, disimpan di %APPDATA%\Notch\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Notch");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    // ---- Tampilan ----
    public string Position { get; set; } = "Center";   // Left / Center / Right (atas), SideLeft / SideRight (samping)
    public double SideOffset { get; set; } = 0.5;       // posisi naik/turun saat di samping (0 = atas, 1 = bawah)
    public double Scale { get; set; } = 1.0;           // 0.5 .. 2.0
    public double NotchOpacity { get; set; } = 0.98;   // 0.6 .. 1.0
    public bool AutoHide { get; set; } = true;          // mengecil jadi garis tipis saat tidak dipakai
    public double MiniLength { get; set; } = 180;       // panjang garis mini (px)
    public double MiniThickness { get; set; } = 10;     // tebal garis mini (px)
    public double ExpandedWidth { get; set; } = 460;    // lebar notch saat dibuka (px)
    public bool ClockCenter { get; set; } = true;       // jam di tengah pada mode pil

    // ---- Warna ----
    public bool AccentFromCover { get; set; } = true;
    public string AccentColor { get; set; } = "#4ADE80";

    // ---- Fitur ----
    public bool ShowCpuCompact { get; set; } = true;
    public bool ShowMedia { get; set; } = true;
    public bool ShowLyrics { get; set; } = true;        // lirik lagu (subtitle)
    public bool LyricsInIdle { get; set; } = true;      // tampilkan baris lirik di notch saat diam
    public bool LyricsRomaji { get; set; } = true;      // lirik Jepang ditampilkan dalam huruf latin
    public bool LyricsApprox { get; set; } = true;      // lirik tanpa timing tetap ditampilkan (perkiraan)
    public bool ShowNotifications { get; set; } = true;
    public bool NotifyChatOnly { get; set; } = false;
    public bool ShowAlerts { get; set; } = true;
    public bool AutoOptimizeRam { get; set; } = true;
    public bool RunAsAdmin { get; set; } = false;
    public bool AutoUpdate { get; set; } = true;           // pasang update otomatis dari GitHub          // optimasi RAM tingkat sistem (seperti ASC)
    public int AutoOptimizeThreshold { get; set; } = 30; // persen
    public bool ShowTemps { get; set; } = true;
    public bool GpuTempOnlyOnAc { get; set; } = true;
    public bool ShowNetwork { get; set; } = true;
    public bool NotifyNetwork { get; set; } = true;
    public bool ShowPowerMode { get; set; } = true;
    public bool ShowVolumeOsd { get; set; } = true;
    public bool ShowWeather { get; set; } = true;
    public string WeatherCity { get; set; } = "";       // kosong = otomatis dari IP

    // ---- Efficiency mode & profil ----
    public bool EcoAuto { get; set; } = true;
    public string EcoApps { get; set; } = "Telegram, Discord, Steam, steamwebhelper, HoYoPlay, EpicGamesLauncher";
    public string ActiveProfile { get; set; } = "Normal"; // Normal / Kerja / Game
    public string NonWorkApps { get; set; } = "Steam, steamwebhelper, HoYoPlay, EpicGamesLauncher, RobloxPlayerBeta, lostsaga, Discord";
    public string GameEcoApps { get; set; } = "opera, Telegram";

    public bool ShowCalendar { get; set; } = true;
    public string CalendarIcsUrl { get; set; } = "";

    public static AppSettings Current { get; } = Load();

    /// <summary>Dipanggil setiap ada perubahan (untuk diterapkan langsung).</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Changed?.Invoke();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // File rusak: pakai bawaan
        }
        return new AppSettings();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Gagal simpan bukan masalah besar
        }
    }
}
