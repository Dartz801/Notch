using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace NotchApp.Services;

/// <summary>
/// Membaca lagu yang sedang diputar lewat kontrol media Windows
/// (Spotify, YouTube di Chrome/Edge, VLC, dll) dan mengendalikannya.
/// Berbasis event, jadi tidak ada polling.
/// </summary>
internal sealed class MediaService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _lastKey = "";

    public event Action? Changed;

    public bool HasMedia { get; private set; }
    public bool IsPlaying { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public BitmapImage? Thumbnail { get; private set; }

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
        }

        _session = _manager?.GetCurrentSession();

        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnProperties;
            _session.PlaybackInfoChanged += OnPlayback;
        }

        _ = RefreshAsync(includeProperties: true);
    }

    private void OnProperties(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e)
        => _ = RefreshAsync(includeProperties: true);

    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e)
        => _ = RefreshAsync(includeProperties: false);

    private async Task RefreshAsync(bool includeProperties)
    {
        var s = _session;
        try
        {
            if (s == null)
            {
                HasMedia = false;
                IsPlaying = false;
                Title = Artist = "";
                Thumbnail = null;
                _lastKey = "";
            }
            else
            {
                HasMedia = true;
                IsPlaying = s.GetPlaybackInfo()?.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                if (includeProperties)
                {
                    var p = await s.TryGetMediaPropertiesAsync();
                    Title = string.IsNullOrWhiteSpace(p.Title) ? "Tanpa judul" : p.Title;
                    Artist = p.Artist ?? "";

                    string key = Title + "|" + Artist;
                    if (key != _lastKey || Thumbnail == null)
                    {
                        _lastKey = key;
                        Thumbnail = await LoadThumbnailAsync(p.Thumbnail);
                    }
                }
            }
        }
        catch
        {
            // Aplikasi pemutar bisa tertutup di tengah jalan; abaikan.
        }

        Changed?.Invoke();
    }

    private static async Task<BitmapImage?> LoadThumbnailAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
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
            bmp.DecodePixelWidth = 104; // cukup untuk kotak 52px, hemat RAM
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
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
