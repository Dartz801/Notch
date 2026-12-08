using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace NotchApp.Services;

internal sealed record NotifItem(string App, string Title, string Body, BitmapImage? Icon);

/// <summary>
/// Membaca notifikasi Windows (Discord, Telegram, WhatsApp, dll) yang baru masuk.
/// Butuh izin "Akses notifikasi" di Windows.
/// </summary>
internal sealed class NotificationService
{
    private static readonly string[] ChatApps =
    {
        "discord", "telegram", "whatsapp", "messenger", "line", "signal",
        "slack", "teams", "instagram", "zalo", "skype",
    };

    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<string, BitmapImage?> _iconCache = new();
    private UserNotificationListener? _listener;
    private HashSet<uint> _seen = new();
    private bool _busy, _active, _enabled = true;

    public event Action<NotifItem>? Arrived;
    public string Status { get; private set; } = "Memulai…";

    public async Task StartAsync()
    {
        try
        {
            _listener = UserNotificationListener.Current;
            var access = await _listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                Status = "Akses ditolak. Izinkan di Settings › Privacy & security › Notifications.";
                return;
            }

            foreach (var n in await _listener.GetNotificationsAsync(NotificationKinds.Toast))
                _seen.Add(n.Id);

            _poll.Tick += async (_, _) => await PollAsync();
            _active = true;
            if (_enabled) _poll.Start();
            Status = "Aktif";
        }
        catch (Exception ex)
        {
            Status = "Tidak tersedia di Windows ini: " + ex.Message;
        }
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (!_active) return;
        if (enabled) _poll.Start();
        else _poll.Stop();
    }

    private async Task PollAsync()
    {
        if (_busy || _listener == null) return;
        _busy = true;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var current = new HashSet<uint>();
            foreach (var n in list)
            {
                current.Add(n.Id);
                if (_seen.Contains(n.Id)) continue;
                var item = await ParseAsync(n);
                if (item != null) Arrived?.Invoke(item);
            }
            _seen = current;
        }
        catch
        {
            // abaikan, coba lagi di putaran berikutnya
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task<NotifItem?> ParseAsync(UserNotification n)
    {
        string app = "";
        try { app = n.AppInfo.DisplayInfo.DisplayName; } catch { }

        if (AppSettings.Current.NotifyChatOnly &&
            !ChatApps.Any(c => app.Contains(c, StringComparison.OrdinalIgnoreCase)))
            return null;

        var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
        if (binding == null) return null;

        var texts = binding.GetTextElements()
            .Select(t => t.Text)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        if (texts.Count == 0) return null;

        string title = texts[0];
        string body = texts.Count > 1 ? string.Join(" · ", texts.Skip(1)) : "";
        var icon = await GetIconAsync(n, app);
        return new NotifItem(string.IsNullOrEmpty(app) ? "Notifikasi" : app, title, body, icon);
    }

    private async Task<BitmapImage?> GetIconAsync(UserNotification n, string app)
    {
        if (_iconCache.TryGetValue(app, out var cached)) return cached;

        BitmapImage? bmp = null;
        try
        {
            var reference = n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));
            using var ras = await reference.OpenReadAsync();
            using Stream src = ras.AsStreamForRead();
            var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            ms.Position = 0;

            bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            ms.Dispose();
        }
        catch
        {
            bmp = null;
        }

        _iconCache[app] = bmp;
        return bmp;
    }
}
