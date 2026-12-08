using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using NotchApp.Services;

namespace NotchApp;

public partial class MainWindow : Window
{
    private enum Mode { Compact, Osd, Expanded }

    // Ukuran pil untuk tiap mode (dalam DIP)
    private const double CompactW = 210, CompactH = 34;
    private const double OsdW = 300, OsdH = 40;
    private const double ExpandedW = 440, ExpandedH = 178;
    private const double StatBarW = 110, OsdBarW = 170;

    private static readonly CultureInfo Indo = new("id-ID");
    private static readonly Brush CpuNormal = Frozen("#FF60A5FA");
    private static readonly Brush CpuHot = Frozen("#FFF87171");
    private static readonly Brush BatNormal = Frozen("#FF4ADE80");
    private static readonly Brush BatLow = Frozen("#FFFBBF24");

    // Satu timer 1 detik untuk semua pembaruan, supaya CPU tetap hampir 0%
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _osdHide = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly DispatcherTimer _leaveDelay = new() { Interval = TimeSpan.FromMilliseconds(280) };

    private readonly SystemStats _stats = new();
    private readonly MediaService _media = new();
    private readonly VolumeBrightnessWatcher _vb = new();
    private TrayIcon? _tray;

    private Mode _mode = Mode.Compact;
    private bool _hover;
    private bool _hiddenForFullscreen;
    private double _lastCpu;
    private int _tickCount;
    private IntPtr _hwnd;

    public MainWindow()
    {
        InitializeComponent();
        CenterOnTop();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.MakeNotchWindow(_hwnd);
        };
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        _osdHide.Tick += (_, _) =>
        {
            _osdHide.Stop();
            if (_mode == Mode.Osd) SetMode(_hover ? Mode.Expanded : Mode.Compact);
        };
        _leaveDelay.Tick += (_, _) =>
        {
            _leaveDelay.Stop();
            if (!_hover && _mode == Mode.Expanded) SetMode(Mode.Compact);
        };

        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(CenterOnTop);

        _vb.VolumeChanged += (level, muted) => Dispatcher.BeginInvoke(() =>
            ShowOsd(muted || level <= 0.001 ? "" : "", muted ? 0 : level,
                    muted ? "Bisu" : $"{Math.Round(level * 100)}%"));
        _vb.BrightnessChanged += level => Dispatcher.BeginInvoke(() =>
            ShowOsd("", level / 100.0, $"{level}%"));
        _vb.Start();

        _media.Changed += () => Dispatcher.BeginInvoke(UpdateMedia);

        _tray = new TrayIcon(ExitApp);

        OnTick();
        UpdateMedia();
        await _media.InitAsync();
    }

    private void CenterOnTop()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
    }

    // ------------------------------------------------------------------
    // Pembaruan berkala
    // ------------------------------------------------------------------
    private void OnTick()
    {
        _tickCount++;

        // Cek game / video layar penuh setiap 2 detik
        if (_tickCount % 2 == 0) CheckFullscreen();
        if (_hiddenForFullscreen) return; // tidak perlu menghitung apa pun saat tersembunyi

        _lastCpu = _stats.SampleCpu();
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        CpuCompact.Text = $"{Math.Round(_lastCpu * 100)}%";

        if (_mode == Mode.Expanded) RefreshExpanded(now);
    }

    private void RefreshExpanded(DateTime now)
    {
        BigClock.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("dddd, d MMMM yyyy", Indo);

        CpuLabel.Text = $"CPU  {Math.Round(_lastCpu * 100)}%";
        SetBar(CpuBar, _lastCpu, StatBarW);
        CpuBar.Background = _lastCpu >= 0.8 ? CpuHot : CpuNormal;

        var (usedGb, totalGb) = _stats.GetMemory();
        RamLabel.Text = $"RAM  {usedGb:0.0} / {totalGb:0} GB";
        SetBar(RamBar, totalGb > 0 ? usedGb / totalGb : 0, StatBarW);

        var bat = _stats.GetBattery();
        if (!bat.HasBattery)
        {
            BatLabel.Text = "Baterai  –";
            BatteryTop.Text = "";
            BatteryIcon.Text = ""; // ikon steker
            SetBar(BatBar, 0, StatBarW);
        }
        else
        {
            string charge = bat.Charging ? " · mengisi" : "";
            BatLabel.Text = $"Baterai  {bat.Percent}%{charge}";
            BatteryTop.Text = $"{bat.Percent}%";
            BatteryIcon.Text = bat.Charging ? "" : "";
            SetBar(BatBar, bat.Percent / 100.0, StatBarW);
            BatBar.Background = bat.Percent <= 20 && !bat.Charging ? BatLow : BatNormal;
        }
    }

    private void UpdateMedia()
    {
        bool has = _media.HasMedia;
        MediaNote.Visibility = has && _media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        MediaTitle.Text = has ? _media.Title : "Tidak ada musik";
        MediaArtist.Text = has ? _media.Artist : "Putar lagu di Spotify, YouTube, dll.";
        PlayIcon.Text = _media.IsPlaying ? "" : "";
        ThumbBox.Background = _media.Thumbnail == null
            ? null
            : new ImageBrush(_media.Thumbnail) { Stretch = Stretch.UniformToFill };
        ThumbFallback.Visibility = _media.Thumbnail == null ? Visibility.Visible : Visibility.Collapsed;
        MediaButtons.IsEnabled = has;
    }

    private void CheckFullscreen()
    {
        bool fullscreen = NativeMethods.IsForegroundFullscreen(_hwnd);
        if (fullscreen && !_hiddenForFullscreen)
        {
            _hiddenForFullscreen = true;
            Hide();
        }
        else if (!fullscreen && _hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            Show();
            Topmost = false; // paksa kembali ke paling atas
            Topmost = true;
        }
    }

    // ------------------------------------------------------------------
    // Perpindahan mode + animasi
    // ------------------------------------------------------------------
    private void SetMode(Mode m)
    {
        if (_mode == m) return;
        _mode = m;

        Compact.Visibility = m == Mode.Compact ? Visibility.Visible : Visibility.Collapsed;
        Osd.Visibility = m == Mode.Osd ? Visibility.Visible : Visibility.Collapsed;
        Expanded.Visibility = m == Mode.Expanded ? Visibility.Visible : Visibility.Collapsed;

        var (w, h, r) = m switch
        {
            Mode.Expanded => (ExpandedW, ExpandedH, 28.0),
            Mode.Osd => (OsdW, OsdH, 20.0),
            _ => (CompactW, CompactH, 17.0),
        };
        Pill.CornerRadius = new CornerRadius(0, 0, r, r);

        IEasingFunction ease = m == Mode.Expanded
            ? new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(m == Mode.Expanded ? 320 : 220);
        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
        Pill.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });

        UIElement content = m switch { Mode.Expanded => Expanded, Mode.Osd => Osd, _ => Compact };
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            BeginTime = TimeSpan.FromMilliseconds(m == Mode.Expanded ? 100 : 40)
        });

        if (m == Mode.Expanded) RefreshExpanded(DateTime.Now);
    }

    private void ShowOsd(string glyph, double level, string text)
    {
        if (_hiddenForFullscreen || _mode == Mode.Expanded) return;
        OsdIcon.Text = glyph;
        OsdValue.Text = text;
        OsdFill.BeginAnimation(WidthProperty,
            new DoubleAnimation(Math.Clamp(level, 0, 1) * OsdBarW, TimeSpan.FromMilliseconds(120)));
        SetMode(Mode.Osd);
        _osdHide.Stop();
        _osdHide.Start();
    }

    private static void SetBar(FrameworkElement bar, double fraction, double fullWidth)
        => bar.Width = Math.Clamp(fraction, 0, 1) * fullWidth;

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------------
    // Event UI
    // ------------------------------------------------------------------
    private void Pill_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        _leaveDelay.Stop();
        _osdHide.Stop();
        SetMode(Mode.Expanded);
    }

    private void Pill_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        _leaveDelay.Stop();
        _leaveDelay.Start();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _media.Previous();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => _media.PlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => _media.Next();

    private void ExitApp()
    {
        _tick.Stop();
        _vb.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
