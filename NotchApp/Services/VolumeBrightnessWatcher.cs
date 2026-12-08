using System;
using System.Management;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace NotchApp.Services;

/// <summary>
/// Memberi tahu saat volume atau kecerahan layar berubah.
/// Keduanya berbasis event dari Windows (tanpa polling).
/// </summary>
internal sealed class VolumeBrightnessWatcher : IDisposable
{
    public event Action<double, bool>? VolumeChanged;  // (level 0..1, bisu)
    public event Action<int>? BrightnessChanged;       // 0..100

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private DeviceNotifier? _notifier;
    private ManagementEventWatcher? _brightness;
    private SynchronizationContext? _ui;

    public void Start()
    {
        _ui = SynchronizationContext.Current;

        try
        {
            _enumerator = new MMDeviceEnumerator();
            _notifier = new DeviceNotifier(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
            AttachDefaultDevice();
        }
        catch
        {
            // Tidak ada perangkat audio
        }

        try
        {
            _brightness = new ManagementEventWatcher(
                new ManagementScope(@"root\WMI"),
                new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            _brightness.EventArrived += (_, e) =>
            {
                try { BrightnessChanged?.Invoke(Convert.ToInt32(e.NewEvent["Brightness"])); }
                catch { }
            };
            _brightness.Start();
        }
        catch
        {
            // Monitor eksternal biasanya tidak mendukung kecerahan via WMI
            _brightness = null;
        }
    }

    private void AttachDefaultDevice()
    {
        try
        {
            if (_device != null)
            {
                _device.AudioEndpointVolume.OnVolumeNotification -= OnVolume;
                _device.Dispose();
                _device = null;
            }
            if (_enumerator == null) return;
            _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _device.AudioEndpointVolume.OnVolumeNotification += OnVolume;
        }
        catch
        {
            _device = null;
        }
    }

    /// <summary>Naik/turunkan volume (dipakai saat scroll di atas notch).</summary>
    public void AdjustVolume(double delta)
    {
        try
        {
            var vol = _device?.AudioEndpointVolume;
            if (vol == null) return;
            if (delta > 0 && vol.Mute) vol.Mute = false;
            vol.MasterVolumeLevelScalar = (float)Math.Clamp(vol.MasterVolumeLevelScalar + delta, 0, 1);
        }
        catch { }
    }

    private void OnVolume(AudioVolumeNotificationData data)
        => VolumeChanged?.Invoke(data.MasterVolume, data.Muted);

    private void OnDefaultDeviceChanged()
    {
        // Pindah speaker ↔ headset: pasang ulang di thread UI
        if (_ui != null) _ui.Post(_ => AttachDefaultDevice(), null);
        else AttachDefaultDevice();
    }

    public void Dispose()
    {
        try { _brightness?.Stop(); _brightness?.Dispose(); } catch { }
        try
        {
            if (_device != null) _device.AudioEndpointVolume.OnVolumeNotification -= OnVolume;
            if (_notifier != null) _enumerator?.UnregisterEndpointNotificationCallback(_notifier);
            _device?.Dispose();
            _enumerator?.Dispose();
        }
        catch { }
    }

    private sealed class DeviceNotifier : IMMNotificationClient
    {
        private readonly VolumeBrightnessWatcher _owner;
        public DeviceNotifier(VolumeBrightnessWatcher owner) => _owner = owner;

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia) _owner.OnDefaultDeviceChanged();
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
