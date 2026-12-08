using System;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace NotchApp.Services;

/// <summary>
/// Cuaca saat ini dari Open-Meteo (gratis, tanpa API key). Lokasi dari nama kota di
/// Pengaturan, atau otomatis dari alamat IP jika kosong. Diperbarui tiap 20 menit.
/// </summary>
internal sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    private DateTime _lastFetch = DateTime.MinValue;
    private string _lastCity = "\0";
    private bool _busy;

    public bool HasData { get; private set; }
    public double Temperature { get; private set; }
    public string Symbol { get; private set; } = "";
    public string Description { get; private set; } = "";
    public string Place { get; private set; } = "";
    public string Status { get; private set; } = "Belum dimuat";

    public async Task<bool> RefreshIfNeededAsync()
    {
        string city = AppSettings.Current.WeatherCity?.Trim() ?? "";
        if (_busy) return false;
        if (city == _lastCity && (DateTime.Now - _lastFetch).TotalMinutes < 20) return false;

        _busy = true;
        try
        {
            double lat, lon;
            string place;
            if (city.Length > 0)
            {
                string geo = await Http.GetStringAsync(
                    "https://geocoding-api.open-meteo.com/v1/search?count=1&language=id&name=" + Uri.EscapeDataString(city));
                using var gdoc = JsonDocument.Parse(geo);
                if (!gdoc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                {
                    Status = $"Kota \"{city}\" tidak ditemukan";
                    return false;
                }
                var r = results[0];
                lat = r.GetProperty("latitude").GetDouble();
                lon = r.GetProperty("longitude").GetDouble();
                place = r.TryGetProperty("name", out var n) ? n.GetString() ?? city : city;
            }
            else
            {
                string ip = await Http.GetStringAsync("https://ipwho.is/");
                using var idoc = JsonDocument.Parse(ip);
                var root = idoc.RootElement;
                lat = root.GetProperty("latitude").GetDouble();
                lon = root.GetProperty("longitude").GetDouble();
                place = root.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            }

            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,weather_code,is_day&timezone=auto",
                lat, lon);
            using var wdoc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var cur = wdoc.RootElement.GetProperty("current");
            Temperature = cur.GetProperty("temperature_2m").GetDouble();
            int code = cur.GetProperty("weather_code").GetInt32();
            bool day = !cur.TryGetProperty("is_day", out var d) || d.GetInt32() == 1;
            (Symbol, Description) = Describe(code, day);
            Place = place;
            HasData = true;
            Status = $"{Place} · {Temperature:0}°C {Description} · {DateTime.Now:HH:mm}";
            return true;
        }
        catch (Exception ex)
        {
            Status = "Gagal memuat cuaca: " + ex.Message;
            return false;
        }
        finally
        {
            _lastFetch = DateTime.Now;
            _lastCity = city;
            _busy = false;
        }
    }

    public void Invalidate() => _lastFetch = DateTime.MinValue;

    private static (string, string) Describe(int code, bool day) => code switch
    {
        0 => (day ? "☀" : "☾", "Cerah"),
        1 or 2 => (day ? "⛅" : "☁", "Cerah berawan"),
        3 => ("☁", "Berawan"),
        45 or 48 => ("≡", "Berkabut"),
        >= 51 and <= 57 => ("☂", "Gerimis"),
        >= 61 and <= 67 => ("☂", "Hujan"),
        >= 71 and <= 77 => ("❄", "Salju"),
        >= 80 and <= 82 => ("☂", "Hujan lokal"),
        85 or 86 => ("❄", "Hujan salju"),
        >= 95 => ("⚡", "Badai petir"),
        _ => ("☁", "Berawan"),
    };
}
