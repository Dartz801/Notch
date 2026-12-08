using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace NotchApp.Services;

/// <summary>
/// Membaca lagu yang sedang diputar lewat kontrol media Windows
/// (Spotify, YouTube di Chrome/Edge, VLC, dll) dan mengendalikannya.
/// Berbasis event, tanpa polling.
/// </summary>
internal sealed class MediaService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _lastKey = "";
    private TimeSpan _position, _duration;
    private DateTimeOffset _updatedAt;

    public event Action? Changed;

    public bool HasMedia { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool HasTimeline { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public BitmapImage? Thumbnail { get; private set; }
    public Color? Accent { get; private set; }

    public async Task InitAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Attach();
            Attach();
        }
        catch
        {
            // Kontrol media tidak tersedia; notch tetap jalan tanpa fitur musik.
        }
    }

    private void Attach()
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnProperties;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }

        _session = _manager?.GetCurrentSession();

        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnProperties;
            _session.PlaybackInfoChanged += OnPlayback;
            _session.TimelinePropertiesChanged += OnTimeline;
        }

        _ = RefreshAsync(includeProperties: true);
    }

    private void OnProperties(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e)
        => _ = RefreshAsync(includeProperties: true);

    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e)
        => _ = RefreshAsync(includeProperties: false);

    private void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e)
    {
        // Browser mengirim ini sangat sering. Cukup simpan posisinya; progress & lirik
        // membacanya sendiri. UI hanya diperbarui jika ada/tidaknya timeline berubah.
        bool had = HasTimeline;
        ReadTimeline(s);
        if (had != HasTimeline) Changed?.Invoke();
    }

    private void ReadTimeline(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var t = s.GetTimelineProperties();
            _duration = t.EndTime - t.StartTime;
            _position = t.Position - t.StartTime;
            _updatedAt = t.LastUpdatedTime;
            HasTimeline = _duration > TimeSpan.FromSeconds(1);
        }
        catch
        {
            HasTimeline = false;
        }
    }

    /// <summary>Posisi lagu saat ini (diperkirakan dari waktu update terakhir).</summary>
    public (TimeSpan Position, TimeSpan Duration) GetProgress()
    {
        var pos = _position;
        if (IsPlaying && _updatedAt.Year > 2000)
        {
            var elapsed = DateTimeOffset.Now - _updatedAt;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6)) pos += elapsed;
        }
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
        if (pos > _duration) pos = _duration;
        return (pos, _duration);
    }

    private async Task RefreshAsync(bool includeProperties)
    {
        var s = _session;
        try
        {
            if (s == null)
            {
                HasMedia = IsPlaying = HasTimeline = false;
                Title = Artist = "";
                Thumbnail = null;
                Accent = null;
                _lastKey = "";
            }
            else
            {
                HasMedia = true;
                IsPlaying = s.GetPlaybackInfo()?.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                ReadTimeline(s);

                if (includeProperties)
                {
                    var p = await s.TryGetMediaPropertiesAsync();
                    Title = string.IsNullOrWhiteSpace(p.Title) ? "Tanpa judul" : p.Title;
                    Artist = p.Artist ?? "";

                    string key = Title + "|" + Artist;
                    if (key != _lastKey || Thumbnail == null)
                    {
                        _lastKey = key;
                        var (bmp, accent) = await LoadThumbnailAsync(p.Thumbnail);
                        Thumbnail = bmp;
                        Accent = accent;
                    }
                }
            }
        }
        catch
        {
            // Pemutar bisa tertutup di tengah jalan; abaikan.
        }

        Changed?.Invoke();
    }

    private static async Task<(BitmapImage?, Color?)> LoadThumbnailAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return (null, null);
        try
        {
            using IRandomAccessStreamWithContentType ras = await reference.OpenReadAsync();
            using Stream src = ras.AsStreamForRead();
            var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 112; // cukup untuk kotak 56px, hemat RAM
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            ms.Dispose();

            return (bmp, ComputeAccent(bmp));
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>Ambil warna dominan yang cerah dari cover lagu.</summary>
    private static Color? ComputeAccent(BitmapSource source)
    {
        try
        {
            var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);

            double r = 0, g = 0, b = 0, total = 0;
            for (int i = 0; i < px.Length; i += 16) // sampel tiap 4 piksel
            {
                if (px[i + 3] < 128) continue;
                byte pb = px[i], pg = px[i + 1], pr = px[i + 2];
                int max = Math.Max(pr, Math.Max(pg, pb));
                int min = Math.Min(pr, Math.Min(pg, pb));
                if (max < 30) continue;
                double sat = (max - min) / (double)max;
                double weight = sat * sat * (max / 255.0) + 0.01;
                r += pr * weight; g += pg * weight; b += pb * weight; total += weight;
            }
            if (total <= 0) return null;
            r /= total; g /= total; b /= total;

            // Cerahkan agar kontras di atas latar hitam
            double m = Math.Max(r, Math.Max(g, b));
            if (m < 1) return null;
            double k = 235 / m;
            r = Math.Min(255, r * k); g = Math.Min(255, g * k); b = Math.Min(255, b * k);

            // Jika hampir abu-abu, pakai warna default
            double spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            if (spread < 40) return null;

            return Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
        catch
        {
            return null;
        }
    }

    public void PlayPause() => Run(s => s.TryTogglePlayPauseAsync());
    public void Next() => Run(s => s.TrySkipNextAsync());
    public void Previous() => Run(s => s.TrySkipPreviousAsync());

    private void Run(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        var s = _session;
        if (s == null) return;
        try { _ = action(s); } catch { }
    }
}
