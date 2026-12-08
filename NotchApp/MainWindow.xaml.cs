using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

    // Ukuran pil per mode (DIP)
    private const double CompactW = 230, CompactH = 34;
    private const double OsdW = 320, OsdH = 40;
    private const double ExpandedW = 460, ExpandedH = 198;

    private static readonly CultureInfo Indo = new("id-ID");
    private static readonly Color DefaultAccent = Color.FromRgb(0x4A, 0xDE, 0x80);
    private static readonly Brush CpuNormal = Frozen(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly Brush CpuHot = Frozen(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush BatNormal = Frozen(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush BatLow = Frozen(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly int[] EqDurations = { 420, 330, 510, 380 };

    // Sudut bawah pil sebagai properti agar bisa dianimasikan mulus
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(MainWindow),
        new PropertyMetadata(17.0, (d, e) =>
        {
            var r = (double)e.NewValue;
            ((MainWindow)d).Pill.CornerRadius = new CornerRadius(0, 0, r, r);
        }));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    // Timer: hanya satu yang jalan terus (2 detik saat kecil, 1 detik saat lebar)
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _osdHide = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly DispatcherTimer _enterDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _leaveDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _trim = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(8) };

    private readonly SystemStats _stats = new();
    private readonly MediaService _media = new();
    private readonly VolumeBrightnessWatcher _vb = new();
    private readonly SolidColorBrush _accent = new(DefaultAccent);
    private TrayIcon? _tray;

    private Mode _mode = Mode.Compact;
    private bool _hover, _hidden, _eqRunning, _wasCharging, _firstTrimDone;
    private double _lastCpu;
    private DateTime _flashUntil, _lastTrim;
    private IntPtr _hwnd, _winHook;
    private NativeMethods.WinEventProc? _winEventProc; // disimpan agar tidak dibersihkan GC
    private System.Windows.Media.Imaging.BitmapImage? _thumbSource;
    private ImageBrush? _thumbBrush;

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
        foreach (var bar in Equalizer.Children.OfType<Border>()) bar.Background = _accent;
        ProgressFill.Background = _accent;

        _tick.Tick += (_, _) => OnTick();
        _osdHide.Tick += (_, _) => OnOsdTimeout();
        _enterDelay.Tick += (_, _) =>
        {
            _enterDelay.Stop();
            if (_hover) { _osdHide.Stop(); SetMode(Mode.Expanded); }
        };
        _leaveDelay.Tick += (_, _) =>
        {
            _leaveDelay.Stop();
            if (!_hover && _mode == Mode.Expanded) SetMode(Mode.Compact);
        };
        _trim.Tick += (_, _) => OnTrim();

        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(CenterOnTop);
        SystemEvents.PowerModeChanged += (_, ev) =>
        {
            if (ev.Mode == PowerModes.StatusChange) Dispatcher.BeginInvoke(OnPowerStatus);
        };
        _wasCharging = _stats.GetBattery().Charging;

        // Deteksi game/video layar penuh berbasis event: langsung sembunyi saat jendela aktif berganti
        _winEventProc = (_, _, _, _, _, _, _) => CheckFullscreen();
        _winHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, 0);

        _vb.VolumeChanged += (level, muted) => Dispatcher.BeginInvoke(() =>
        {
            int pct = (int)Math.Round(level * 100);
            ShowOsd(VolumeGlyph(level, muted), muted ? 0 : level,
                    muted ? "Bisu" : $"{pct}%", muted ? "Volume · bisu" : $"Volume · {pct}%", null);
        });
        _vb.BrightnessChanged += level => Dispatcher.BeginInvoke(() =>
            ShowOsd("", level / 100.0, $"{level}%", $"Kecerahan · {level}%", null));
        _vb.Start();

        _media.Changed += () => Dispatcher.BeginInvoke(UpdateMedia);

        _tray = new TrayIcon(ExitApp);

        _tick.Start();
        _trim.Start();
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
        CheckFullscreen();
        if (_hidden) return; // saat game layar penuh: tidak menghitung apa pun

        _lastCpu = _stats.SampleCpu();
        ClockText.Text = DateTime.Now.ToString("HH:mm");
        CpuCompact.Text = $"{Math.Round(_lastCpu * 100)}%";

        if (_mode == Mode.Expanded) RefreshExpanded();
    }

    private void RefreshExpanded()
    {
        var now = DateTime.Now;
        BigClock.Text = now.ToString("HH:mm");
        DayText.Text = now.ToString("dddd", Indo);
        if (now >= _flashUntil) DateText.Text = now.ToString("d MMMM yyyy", Indo);

        CpuLabel.Text = $"CPU  {Math.Round(_lastCpu * 100)}%";
        SetBar(CpuBar, _lastCpu);
        CpuBar.Background = _lastCpu >= 0.8 ? CpuHot : CpuNormal;

        var (usedGb, totalGb) = _stats.GetMemory();
        RamLabel.Text = $"RAM  {usedGb:0.0}/{totalGb:0} GB";
        SetBar(RamBar, totalGb > 0 ? usedGb / totalGb : 0);

        var bat = _stats.GetBattery();
        if (!bat.HasBattery)
        {
            BatLabel.Text = "Daya  AC";
            BatteryTop.Text = "AC";
            BatteryIcon.Text = "";
            SetBar(BatBar, 1);
        }
        else
        {
            BatLabel.Text = bat.Charging ? $"Baterai  {bat.Percent}% · mengisi" : $"Baterai  {bat.Percent}%";
            BatteryTop.Text = $"{bat.Percent}%";
            BatteryIcon.Text = BatteryGlyph(bat.Percent, bat.Charging);
            SetBar(BatBar, bat.Percent / 100.0);
            BatBar.Background = bat.Percent <= 20 && !bat.Charging ? BatLow : BatNormal;
        }

        UpdateProgress();
    }

    private void UpdateProgress()
    {
        if (!_media.HasMedia || !_media.HasTimeline)
        {
            ProgressRow.Visibility = Visibility.Hidden;
            return;
        }
        ProgressRow.Visibility = Visibility.Visible;
        var (pos, total) = _media.GetProgress();
        ElapsedText.Text = FormatTime(pos);
        TotalText.Text = FormatTime(total);
        SetBar(ProgressFill, total.TotalSeconds > 0 ? pos.TotalSeconds / total.TotalSeconds : 0);
    }

    private void UpdateMedia()
    {
        bool has = _media.HasMedia;
        bool playing = has && _media.IsPlaying;

        // Gambar cover: buat brush sekali per lagu
        if (!ReferenceEquals(_thumbSource, _media.Thumbnail))
        {
            _thumbSource = _media.Thumbnail;
            _thumbBrush = _thumbSource == null ? null : Freeze(new ImageBrush(_thumbSource) { Stretch = Stretch.UniformToFill });
        }

        ThumbBox.Background = _thumbBrush;
        ThumbFallback.Visibility = _thumbBrush == null ? Visibility.Visible : Visibility.Collapsed;
        MiniArt.Background = _thumbBrush;
        MiniArt.Visibility = playing && _thumbBrush != null ? Visibility.Visible : Visibility.Collapsed;

        Equalizer.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
        CpuCompactPanel.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;

        MediaTitle.Text = has ? _media.Title : "Tidak ada musik";
        MediaArtist.Text = has ? _media.Artist : "Putar lagu di Spotify, YouTube, dll.";
        PlayIcon.Text = playing ? "" : "";
        MediaButtons.IsEnabled = has;

        // Warna aksen mengikuti cover lagu
        var target = _media.Accent ?? DefaultAccent;
        if (_accent.Color != target)
            _accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, TimeSpan.FromMilliseconds(450)));

        if (_mode == Mode.Expanded) UpdateProgress();
        UpdateEqualizer();
    }

    private void UpdateEqualizer()
    {
        bool run = _mode == Mode.Compact && !_hidden && _media.HasMedia && _media.IsPlaying;
        if (run == _eqRunning) return;
        _eqRunning = run;

        int i = 0;
        foreach (var bar in Equalizer.Children.OfType<Border>())
        {
            var st = (ScaleTransform)bar.RenderTransform;
            if (run)
            {
                var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(EqDurations[i % EqDurations.Length]))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                Timeline.SetDesiredFrameRate(anim, 24); // cukup halus, hemat CPU
                st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            }
            else
            {
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleY = 0.4;
            }
            i++;
        }
    }

    private void CheckFullscreen()
    {
        bool fullscreen = NativeMethods.IsForegroundFullscreen(_hwnd);
        if (fullscreen == _hidden) return;

        _hidden = fullscreen;
        if (fullscreen)
        {
            Hide();
        }
        else
        {
            Show();
            Topmost = false; // paksa kembali ke paling atas
            Topmost = true;
            OnTick();
        }
        UpdateEqualizer();
    }

    private void OnPowerStatus()
    {
        var b = _stats.GetBattery();
        if (!b.HasBattery || b.Charging == _wasCharging) return;
        _wasCharging = b.Charging;
        if (b.Charging)
            ShowOsd("", b.Percent / 100.0, $"{b.Percent}%", $"Mengisi daya · {b.Percent}%", BatNormal);
        else
            ShowOsd(BatteryGlyph(b.Percent, false), b.Percent / 100.0, $"{b.Percent}%", $"Pakai baterai · {b.Percent}%", null);
    }

    private void OnTrim()
    {
        _trim.Stop();
        if (_mode != Mode.Compact) return;
        if (!_firstTrimDone)
        {
            // Sekali setelah start: buang sisa memori start-up
            _firstTrimDone = true;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        if ((DateTime.Now - _lastTrim).TotalSeconds < 60) return;
        _lastTrim = DateTime.Now;
        NativeMethods.TrimWorkingSet();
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
        _tick.Interval = TimeSpan.FromSeconds(m == Mode.Expanded ? 1 : 2);

        var (w, h, r) = m switch
        {
            Mode.Expanded => (ExpandedW, ExpandedH, 30.0),
            Mode.Osd => (OsdW, OsdH, 20.0),
            _ => (CompactW, CompactH, 17.0),
        };

        bool grow = m == Mode.Expanded;
        IEasingFunction sizeEase = grow
            ? new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(grow ? 360 : 240);

        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = sizeEase });
        Pill.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = sizeEase });
        BeginAnimation(RadiusProperty, new DoubleAnimation(r, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        Grid content = m switch { Mode.Expanded => Expanded, Mode.Osd => Osd, _ => Compact };
        var fadeDur = TimeSpan.FromMilliseconds(grow ? 260 : 180);
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, fadeDur));
        var scale = (ScaleTransform)content.RenderTransform;
        var pop = new DoubleAnimation(0.9, 1, fadeDur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        if (m == Mode.Expanded) RefreshExpanded();
        if (m == Mode.Compact) { _trim.Stop(); _trim.Start(); }
        UpdateEqualizer();
    }

    private void ShowOsd(string glyph, double level, string valueText, string flashText, Brush? fill)
    {
        if (_hidden) return;

        if (_mode == Mode.Expanded)
        {
            // Sedang dibuka: tampilkan sebentar di baris tanggal
            DateText.Text = flashText;
            _flashUntil = DateTime.Now.AddSeconds(1.5);
            return;
        }

        OsdIcon.Text = glyph;
        OsdValue.Text = valueText;
        OsdFill.Background = fill ?? Brushes.White;
        ((ScaleTransform)OsdFill.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(Math.Clamp(level, 0, 1), TimeSpan.FromMilliseconds(140))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        SetMode(Mode.Osd);
        _osdHide.Stop();
        _osdHide.Start();
    }

    private void OnOsdTimeout()
    {
        _osdHide.Stop();
        if (_mode == Mode.Osd) SetMode(_hover ? Mode.Expanded : Mode.Compact);
    }

    // ------------------------------------------------------------------
    // Event UI
    // ------------------------------------------------------------------
    private void Pill_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        _leaveDelay.Stop();
        if (_mode != Mode.Expanded) _enterDelay.Start(); // jeda kecil agar tidak terbuka tanpa sengaja
    }

    private void Pill_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        _enterDelay.Stop();
        _leaveDelay.Stop();
        _leaveDelay.Start();
    }

    private void Pill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == Mode.Expanded) return;
        _enterDelay.Stop();
        _osdHide.Stop();
        SetMode(Mode.Expanded);
    }

    private void Pill_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _vb.AdjustVolume(e.Delta > 0 ? 0.04 : -0.04);
        e.Handled = true;
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _media.Previous();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => _media.PlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => _media.Next();

    private void ExitApp()
    {
        _tick.Stop();
        if (_winHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_winHook);
        _vb.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------
    // Helper
    // ------------------------------------------------------------------
    private static void SetBar(Border bar, double fraction)
        => ((ScaleTransform)bar.RenderTransform).ScaleX = Math.Clamp(fraction, 0, 1);

    private static string FormatTime(TimeSpan t)
        => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static string VolumeGlyph(double level, bool muted)
    {
        if (muted || level < 0.005) return "";
        if (level < 0.34) return "";
        if (level < 0.67) return "";
        return "";
    }

    private static string BatteryGlyph(int percent, bool charging)
    {
        int i = Math.Clamp(percent / 10, 0, 10);
        if (charging) return i >= 9 ? "" : ((char)(0xE85A + i)).ToString();
        return i >= 10 ? "" : ((char)(0xE850 + i)).ToString();
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
