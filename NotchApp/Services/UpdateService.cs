using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace NotchApp.Services;

/// <summary>
/// Update otomatis dari GitHub Releases (Dartz801/Notch).
/// Cek versi terbaru → unduh Notch-Setup-x.y.z.exe → pasang diam-diam → Notch dibuka ulang.
/// </summary>
internal sealed class UpdateService
{
    private const string LatestApi = "https://api.github.com/repos/Dartz801/Notch/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    public Version CurrentVersion { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
    public Version? LatestVersion { get; private set; }
    public string? InstallerUrl { get; private set; }
    public string? ReleaseNotes { get; private set; }
    public string Status { get; private set; } = "Belum dicek";
    public bool Busy { get; private set; }
    public bool UpdateAvailable => LatestVersion != null && InstallerUrl != null && LatestVersion > CurrentVersion;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Notch-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    private static Version Normalize(Version? v)
        => v == null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Cek versi terbaru. True jika ada versi yang lebih baru.</summary>
    public async Task<bool> CheckAsync()
    {
        if (Busy) return UpdateAvailable;
        Busy = true;
        try
        {
            string json = await Http.GetStringAsync(LatestApi);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
            {
                Status = "Format versi rilis tidak dikenali";
                return false;
            }
            LatestVersion = Normalize(latest);
            ReleaseNotes = root.TryGetProperty("body", out var b) ? b.GetString() : null;

            InstallerUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.StartsWith("Notch-Setup", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        a.TryGetProperty("browser_download_url", out var u))
                    {
                        InstallerUrl = u.GetString();
                        break;
                    }
                }
            }

            Status = UpdateAvailable
                ? $"Versi baru tersedia: {LatestVersion} (sekarang {CurrentVersion})"
                : $"Sudah versi terbaru ({CurrentVersion}) · dicek {DateTime.Now:HH:mm}";
            return UpdateAvailable;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Status = "Belum ada rilis di GitHub";
            return false;
        }
        catch (Exception ex)
        {
            Status = "Gagal cek update: " + ex.Message;
            return false;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// Unduh installer lalu jalankan diam-diam setelah Notch menutup.
    /// True jika installer sudah dijalankan (pemanggil harus segera menutup Notch).
    /// </summary>
    public async Task<bool> DownloadAndRunAsync(IProgress<int>? progress = null)
    {
        if (!UpdateAvailable || InstallerUrl == null || Busy) return false;
        Busy = true;
        try
        {
            string file = Path.Combine(Path.GetTempPath(), $"Notch-Setup-{LatestVersion}.exe");
            using (var resp = await Http.GetAsync(InstallerUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(file);
                var buffer = new byte[81920];
                long done = 0;
                int read, lastPct = -1;
                while ((read = await src.ReadAsync(buffer)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (total > 0)
                    {
                        int pct = (int)(done * 100 / total);
                        if (pct != lastPct) { lastPct = pct; progress?.Report(pct); }
                    }
                }
            }

            // Tunggu 2 detik (Notch menutup dulu), lalu pasang tanpa jendela.
            // Installer membuka Notch lagi setelah selesai.
            // (Arguments ditulis mentah: cmd.exe tidak mengenal escape \" ala ArgumentList)
            var psi = new ProcessStartInfo("cmd.exe",
                $"/c ping -n 3 127.0.0.1 >nul & \"{file}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process.Start(psi);
            Status = $"Memasang versi {LatestVersion}…";
            return true;
        }
        catch (Exception ex)
        {
            Status = "Gagal mengunduh update: " + ex.Message;
            return false;
        }
        finally
        {
            Busy = false;
        }
    }
}
