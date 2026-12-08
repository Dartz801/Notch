using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NotchApp.Services;

namespace NotchApp;

public partial class MainWindow : Window
{
    private enum Mode { Mini, Lyric, Compact, Osd, Notify, Expanded }
    private enum Edge { Top, Left, Right }

    private sealed record Pending(string Glyph, BitmapImage? Icon, string App, string Title, string Body, bool Alert,
        string? ActionText = null, Action? OnAction = null, bool Confirm = false);

    // Ukuran dasar jendela & pil (DIP, sebelum dikali skala)
    // Ukuran mode mini mengikuti pengaturan
    private static double MiniW => Math.Clamp(AppSettings.Current.MiniLength, 40, 800);
    private static double MiniH => Math.Clamp(AppSettings.Current.MiniThickness, 3, 40);
    private static readonly Brush MiniIdleBrush = Frozen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
    private const double CompactW = 230, CompactH = 34;
    private const double OsdW = 320, OsdH = 40;
    private const double NotifyW = 400, NotifyH = 68;
    private static double ExpandedW => Math.Clamp(AppSettings.Current.ExpandedWidth, 380, 720);

    private static readonly CultureInfo Indo = new("id-ID");
    private static readonly Color DefaultAccent = Color.FromRgb(0x4A, 0xDE, 0x80);
    private static readonly Brush CpuNormal = Frozen(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly Brush AlertRed = Frozen(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush BatNormal = Frozen(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush BatLow = Frozen(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush DimBrush = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SegSelected = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly Brush NormalBorder = Frozen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush AlertBorder = Frozen(Color.FromArgb(0xCC, 0xF8, 0x71, 0x71));
    private static readonly Brush AlertIconBg = Frozen(Color.FromArgb(0x40, 0xF8, 0x71, 0x71));
    private static readonly Brush IconBg = Frozen(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly int[] EqDurations = { 420, 330, 510, 380 };

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(MainWindow),
        new PropertyMetadata(17.0, (d, e) =>
        {
            var r = (double)e.NewValue;
            ((MainWindow)d).ApplyCorner(r);
        }));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    // ---- Timer ----
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _osdHide = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly DispatcherTimer _notifyHide = new() { Interval = TimeSpan.FromMilliseconds(4500) };
    private readonly DispatcherTimer _enterDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _leaveDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _netDebounce = new() { Interval = TimeSpan.FromMilliseconds(2500) };
    private readonly DispatcherTimer _trim = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _lyricTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _ecoDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    // ---- Layanan ----
    private readonly SystemStats _stats = new();
    private readonly MediaService _media = new();
    private readonly VolumeBrightnessWatcher _vb = new();
    private readonly NotificationService _notif = new();
    private readonly HardwareMonitor _hw = new();
    private readonly NetworkMonitor _net = new();
    private readonly CalendarService _cal = new();
    private readonly LyricsService _lyrics = new();
    private readonly WeatherService _weather = new();
    private readonly EfficiencyService _eco = new();
    private readonly UpdateService _updates = new();
    private readonly DispatcherTimer _updateTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private Version? _notifiedVersion;
    private string _lyricKey = "";
    private int _lyricIndex = -2;
    private bool _ecoBusy;
    private int _lastFgPid;
    private readonly SolidColorBrush _accent = new(DefaultAccent);
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;

    // ---- Status ----
    private Mode _mode = Mode.Compact;
    private Edge _edge = Edge.Top;
    private bool _hover, _hidden, _eqRunning, _wasCharging, _firstTrimDone, _alertBusy, _tempBusy, _inSetMode;
    private bool _actionArmed, _optimizing;
    private DateTime _nextAutoOptimize = DateTime.Now.AddMinutes(10); // beri waktu setelah start
    // Di bawah 50% optimasi otomatis justru membuat laptop lag (aplikasi terus memuat ulang memori)
    private const int MinAutoThreshold = 50;
    private TimeSpan _autoBackoff = TimeSpan.FromMinutes(30);
    private Pending? _current;
    private double _lastCpu;
    private double? _cpuTemp;
    private int? _gpuTemp;
    private int _tickCount;
    private DateTime _flashUntil, _lastTrim, _lastCpuAlert, _lastMemAlert;
    private DateTime? _cpuHighSince, _memHighSince;
    private readonly Queue<Pending> _queue = new();
    private List<CalEvent> _calToday = new();
    private int _calStamp = -1;
    private readonly HashSet<string> _reminded = new();
    private IntPtr _hwnd, _winHook;
    private NativeMethods.WinEventProc? _winEventProc;
    private BitmapImage? _thumbSource;
    private ImageBrush? _thumbBrush;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.MakeNotchWindow(_hwnd);
            FitWindow(_fitW, _fitH, force: true);
        };
        Loaded += OnLoaded;
        ApplySettings();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        foreach (var bar in Equalizer.Children.OfType<Border>()) bar.Background = _accent;

        ProgressFill.Background = _accent;

        _tick.Tick += (_, _) => OnTick();
        _osdHide.Tick += (_, _) => OnOsdTimeout();
        _notifyHide.Tick += (_, _) => OnNotifyTimeout();
        _enterDelay.Tick += (_, _) =>
        {
            _enterDelay.Stop();
            if (_hover) { _osdHide.Stop(); _notifyHide.Stop(); SetMode(Mode.Expanded); }
        };
        _leaveDelay.Tick += (_, _) =>
        {
            _leaveDelay.Stop();
            if (!_hover && _mode == Mode.Expanded)
            {
                SetMode(IdleMode());
                ShowNextQueued();
            }
        };
        _netDebounce.Tick += (_, _) => OnNetworkSettled();
        _trim.Tick += (_, _) => OnTrim();

        AppSettings.Changed += () => Dispatcher.BeginInvoke(ApplySettings);
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(PositionWindow);
        SystemEvents.PowerModeChanged += (_, ev) =>
        {
            if (ev.Mode == PowerModes.StatusChange) Dispatcher.BeginInvoke(OnPowerStatus);
        };
        _wasCharging = _stats.GetBattery().Charging;

        // Jendela aktif berganti → cek layar penuh seketika
        _winEventProc = (_, _, _, _, _, _, _) =>
        {
            CheckFullscreen();
            _ecoDebounce.Stop();   // jendela aktif berganti → atur ulang efficiency mode
            _ecoDebounce.Start();
        };
        _ecoDebounce.Tick += (_, _) =>
        {
            _ecoDebounce.Stop();
            int pid = NativeMethods.ForegroundProcessId();
            if (pid == _lastFgPid) return; // aplikasi aktif tidak berganti: tidak perlu cek ulang
            _lastFgPid = pid;
            ApplyEco();
        };
        _lyricTimer.Tick += (_, _) => UpdateLyrics();
        _winHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, 0);

        _vb.VolumeChanged += (level, muted) => Dispatcher.BeginInvoke(() =>
        {
            if (!AppSettings.Current.ShowVolumeOsd) return;
            int pct = (int)Math.Round(level * 100);
            ShowOsd(VolumeGlyph(level, muted), muted ? 0 : level,
                    muted ? "Bisu" : $"{pct}%", muted ? "Volume · bisu" : $"Volume · {pct}%", null);
        });
        _vb.BrightnessChanged += level => Dispatcher.BeginInvoke(() =>
        {
            if (!AppSettings.Current.ShowVolumeOsd) return;
            ShowOsd("", level / 100.0, $"{level}%", $"Kecerahan · {level}%", null);
        });
        _vb.Start();

        _media.Changed += () => Dispatcher.BeginInvoke(UpdateMedia);

        _net.StatusMaybeChanged += () => Dispatcher.BeginInvoke(() => { _netDebounce.Stop(); _netDebounce.Start(); });
        _net.Start();

        _notif.Arrived += item =>
        {
            if (!AppSettings.Current.ShowNotifications) return;
            ShowNotify(new Pending("", item.Icon, item.App, item.Title, item.Body, false));
        };

        _tray = new TrayIcon(OpenSettings, ExitApp);
        Application.Current.Exit += (_, _) =>
        {
            // Pastikan ikon tray hilang juga saat Notch dibuka ulang sebagai admin
            try { _tray?.Dispose(); } catch { }
        };

        _tick.Start();
        _trim.Start();
        OnTick();
        UpdateMedia();
        if (IdleMode() == Mode.Mini) SetMode(Mode.Mini);

        await _media.InitAsync();
        await _notif.StartAsync();
        _notif.SetEnabled(AppSettings.Current.ShowNotifications);
        await RefreshCalendarAsync();
        await RefreshWeatherAsync();
        ApplyEco();

        // Cek update 30 detik setelah mulai, lalu tiap 6 jam
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            await CheckUpdatesAsync(manual: false);
        };
        _updateTimer.Start();
    }

    // ------------------------------------------------------------------
    // Pengaturan
    // ------------------------------------------------------------------
    private void ApplySettings()
    {
        var s = AppSettings.Current;

        double scale = Math.Clamp(s.Scale, 0.5, 2.0);
        var lt = (ScaleTransform)Root.LayoutTransform;
        lt.ScaleX = lt.ScaleY = scale;

        _edge = s.Position switch
        {
            "SideLeft" => Edge.Left,
            "SideRight" => Edge.Right,
            _ => Edge.Top,
        };

        switch (s.Position)
        {
            case "Left":
                Pill.HorizontalAlignment = HorizontalAlignment.Left;
                Pill.Margin = new Thickness(16, 0, 0, 0);
                break;
            case "Right":
                Pill.HorizontalAlignment = HorizontalAlignment.Right;
                Pill.Margin = new Thickness(0, 0, 16, 0);
                break;
            case "SideLeft":
                Pill.HorizontalAlignment = HorizontalAlignment.Left;
                Pill.Margin = new Thickness(0);
                break;
            case "SideRight":
                Pill.HorizontalAlignment = HorizontalAlignment.Right;
                Pill.Margin = new Thickness(0);
                break;
            default:
                Pill.HorizontalAlignment = HorizontalAlignment.Center;
                Pill.Margin = new Thickness(0);
                break;
        }

        // Tepi yang menempel layar tidak diberi garis tepi & sudut
        bool side = _edge != Edge.Top;
        Pill.VerticalAlignment = side ? VerticalAlignment.Center : VerticalAlignment.Top;
        Pill.BorderThickness = _edge switch
        {
            Edge.Left => new Thickness(0, 1, 1, 1),
            Edge.Right => new Thickness(1, 1, 0, 1),
            _ => new Thickness(1, 0, 1, 1),
        };
        ApplyCorner(Radius);

        // Garis mini: mendatar di atas, tegak di samping
        double lineT = Math.Max(2, Math.Round(MiniH * 0.35)); // strip terang di dalam garis
        double inset = Math.Round(MiniW * 0.15);
        MiniLine.Width = side ? lineT : double.NaN;
        MiniLine.Height = side ? double.NaN : lineT;
        MiniLine.CornerRadius = new CornerRadius(lineT / 2);
        MiniLine.Margin = side ? new Thickness(0, inset, 0, inset) : new Thickness(inset, 0, inset, 0);
        MiniLine.HorizontalAlignment = side ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        MiniLine.VerticalAlignment = side ? VerticalAlignment.Stretch : VerticalAlignment.Center;

        // Animasi "muncul" dari arah tepi yang menempel
        var origin = _edge switch
        {
            Edge.Left => new Point(0, 0.5),
            Edge.Right => new Point(1, 0.5),
            _ => new Point(0.5, 0),
        };
        foreach (var el in new UIElement[] { MiniContent, Compact, Osd, Notify, Expanded })
            el.RenderTransformOrigin = origin;

        PositionWindow();

        byte alpha = (byte)Math.Round(Math.Clamp(s.NotchOpacity, 0.5, 1.0) * 255);
        Pill.Background = Frozen(Color.FromArgb(alpha, 5, 5, 5));

        MediaSection.Visibility = s.ShowMedia ? Visibility.Visible : Visibility.Collapsed;
        _notif.SetEnabled(s.ShowNotifications);
        if (s.ShowCalendar) _ = RefreshCalendarAsync(); // dibatasi otomatis; unduh ulang hanya jika alamat berubah
        if (s.ShowWeather && IsLoaded) _ = RefreshWeatherAsync(); // dibatasi 20 menit, kecuali kota berubah
        if (IsLoaded) ApplyEco();

        ClockText.Visibility = s.ClockCenter ? Visibility.Collapsed : Visibility.Visible;
        ClockCenterText.Visibility = s.ClockCenter ? Visibility.Visible : Visibility.Collapsed;

        UpdateMedia();
        if (IsIdle && _mode != IdleMode() && IsLoaded) SetMode(IdleMode());
        else if (_mode == Mode.Mini && IsLoaded)
        {
            // Ukuran/posisi mini berubah: animasikan ke ukuran baru
            bool sideNow = _edge != Edge.Top;
            var d = TimeSpan.FromMilliseconds(200);
            AnimatePill(sideNow ? MiniH : MiniW, sideNow ? MiniW : MiniH, d, null);
            BeginAnimation(RadiusProperty, new DoubleAnimation(MiniH / 2, d));
        }
        if (_mode == Mode.Expanded)
        {
            RefreshExpanded();
            AnimateExpandedHeight();
        }
    }

    private void PositionWindow() => FitWindow(_fitW, _fitH, force: true);

    // ------------------------------------------------------------------
    // Jendela selalu dibuat sekecil pil (bukan area besar transparan).
    // Semakin kecil jendela transparan, semakin ringan Windows menggambarnya.
    // ------------------------------------------------------------------
    private double _fitW = 230, _fitH = 34;
    private int _animToken;

    private void FitWindow(double pillW, double pillH, bool force = false)
    {
        if (!force && Math.Abs(pillW - _fitW) < 0.5 && Math.Abs(pillH - _fitH) < 0.5) return;
        _fitW = pillW;
        _fitH = pillH;

        var s = AppSettings.Current;
        double scale = Math.Clamp(s.Scale, 0.5, 2.0);
        bool side = _edge != Edge.Top;
        double padX = side ? 2 : (s.Position is "Left" or "Right" ? 18 : 2);
        double padY = side ? 2 : 2;

        double w = Math.Ceiling((pillW + padX * 2) * scale);
        double h = Math.Ceiling((pillH + padY * 2) * scale);

        double screenW = SystemParameters.PrimaryScreenWidth;
        double left = s.Position switch
        {
            "Left" or "SideLeft" => 0,
            "Right" or "SideRight" => screenW - w,
            _ => Math.Round((screenW - w) / 2),
        };
        double top;
        if (!side)
        {
            top = 0;
        }
        else
        {
            // Di samping: posisi naik/turun mengikuti pengaturan (0 = atas, 1 = bawah)
            var work = SystemParameters.WorkArea;
            top = Math.Round(work.Top + (work.Height - h) * Math.Clamp(s.SideOffset, 0, 1));
        }

        if (_hwnd != IntPtr.Zero)
        {
            // Satu panggilan SetWindowPos (pindah + ubah ukuran sekaligus) supaya tidak berkedip
            var src = PresentationSource.FromVisual(this);
            double dx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            double dy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
            NativeMethods.MoveWindow(_hwnd, left * dx, top * dy, w * dx, h * dy);
        }
        else
        {
            Width = w;
            Height = h;
            Left = left;
            Top = top;
        }
    }

    /// <summary>Animasikan ukuran pil; jendela diperbesar dulu, lalu dikecilkan setelah selesai.</summary>
    private void AnimatePill(double w, double h, TimeSpan dur, IEasingFunction? ease)
    {
        int token = ++_animToken;
        double curW = double.IsNaN(Pill.Width) ? w : Pill.Width;
        double curH = double.IsNaN(Pill.Height) ? h : Pill.Height;
        double headroom = ease is BackEase ? 1.12 : 1.0; // ruang untuk efek "memantul"

        // Mode lirik: jendela tetap selebar lirik terpanjang supaya tidak diubah ukurannya
        // setiap baris berganti (mengubah ukuran jendela transparan itu mahal).
        bool lyric = _mode == Mode.Lyric;
        double fitW = Math.Max(w * headroom, curW);
        if (lyric) fitW = Math.Max(fitW, LyricMaxW);
        FitWindow(fitW, Math.Max(h * headroom, curH));

        var aw = new DoubleAnimation(w, dur) { EasingFunction = ease };
        var ah = new DoubleAnimation(h, dur) { EasingFunction = ease };
        ah.Completed += (_, _) =>
        {
            if (token == _animToken && !(lyric && _mode == Mode.Lyric)) FitWindow(w, h);
        };
        Pill.BeginAnimation(WidthProperty, aw);
        Pill.BeginAnimation(HeightProperty, ah);
    }

    private void ApplyCorner(double r)
    {
        Pill.CornerRadius = _edge switch
        {
            Edge.Left => new CornerRadius(0, r, r, 0),
            Edge.Right => new CornerRadius(r, 0, 0, r),
            _ => new CornerRadius(0, 0, r, r),
        };
    }

    private void OpenSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(() => _notif.Status, () => _cal.Status, () => _weather.Status, ReloadCalendar,
            () => _updates.Status, () => _updates.UpdateAvailable,
            () => CheckUpdatesAsync(manual: true), InstallUpdateAsync);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ReloadCalendar()
    {
        _cal.Invalidate();
        _ = RefreshCalendarAsync();
    }

    // ------------------------------------------------------------------
    // Pembaruan berkala
    // ------------------------------------------------------------------
    private void OnTick()
    {
        _tickCount++;
        CheckFullscreen();
        if (_hidden) return; // saat game layar penuh: tidak menghitung apa pun

        var s = AppSettings.Current;
        _lastCpu = _stats.SampleCpu();
        ClockText.Text = DateTime.Now.ToString("HH:mm");
        ClockCenterText.Text = ClockText.Text;
        if (_tickCount % 60 == 0)
        {
            if (s.ShowWeather) _ = RefreshWeatherAsync();
            ApplyEco(); // tangkap proses baru
        }
        CpuCompact.Text = $"{Math.Round(_lastCpu * 100)}%";

        if (s.ShowAlerts || s.AutoOptimizeRam) CheckResourceAlerts();

        if (s.ShowCalendar && _cal.HasCalendar)
        {
            if (_tickCount % 60 == 0) _ = RefreshCalendarAsync(); // layanan sendiri membatasi 15 menit
            CheckCalendarReminders();
        }

        if (_mode == Mode.Expanded) RefreshExpanded();
    }

    private void RefreshExpanded()
    {
        var s = AppSettings.Current;
        var now = DateTime.Now;
        bool layoutChanged = false;

        BigClock.Text = now.ToString("HH:mm");
        DayText.Text = now.ToString("dddd", Indo);
        if (now >= _flashUntil) DateText.Text = now.ToString("d MMMM yyyy", Indo);

        // ---- Baterai ----
        var bat = _stats.GetBattery();
        bool onAc = !bat.HasBattery || bat.Charging;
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

        // ---- Suhu (dibaca di thread lain tiap 2 detik) ----
        if (s.ShowTemps)
        {
            if (!_tempBusy && (_tickCount % 8 == 0 || _cpuTemp == null)) // WMI cukup tiap ±8 detik
                _ = UpdateTempsAsync(gpu: !s.GpuTempOnlyOnAc || onAc);
        }
        else
        {
            _cpuTemp = null;
            _gpuTemp = null;
        }

        // ---- CPU / RAM ----
        string temp = s.ShowTemps && _cpuTemp is double t ? $" · {t:0}°C" : "";
        CpuLabel.Text = $"CPU  {Math.Round(_lastCpu * 100)}%{temp}";
        SetBar(CpuBar, _lastCpu);
        CpuBar.Background = _lastCpu >= 0.8 ? AlertRed : CpuNormal;

        var (usedGb, totalGb) = _stats.GetMemory();
        RamLabel.Text = $"RAM  {usedGb:0.0}/{totalGb:0} GB";
        SetBar(RamBar, totalGb > 0 ? usedGb / totalGb : 0);

        // ---- Baris info: jaringan, GPU, mode daya ----
        layoutChanged |= SetVisible(NetPanel, s.ShowNetwork);
        if (s.ShowNetwork)
        {
            var (down, up) = _net.SampleSpeed();
            NetDown.Text = down < 0 ? "–" : FormatSpeed(down);
            NetUp.Text = up < 0 ? "–" : FormatSpeed(up);
        }

        bool showGpu = s.ShowTemps && _gpuTemp != null;
        layoutChanged |= SetVisible(GpuTempText, showGpu);
        if (showGpu) GpuTempText.Text = $"GPU {_gpuTemp}°C";

        PowerMode? pm = s.ShowPowerMode ? HardwareMonitor.GetPowerMode() : null;
        layoutChanged |= SetVisible(PowerPanel, pm != null);
        if (pm != null) UpdatePowerButtons(pm.Value);

        layoutChanged |= SetVisible(InfoRow, s.ShowNetwork || showGpu || pm != null);

        // ---- Kalender ----
        // ---- Cuaca ----
        if (SetVisible(WeatherBox, s.ShowWeather && _weather.HasData)) { /* lebar header tetap */ }
        if (_weather.HasData)
        {
            WeatherSymbol.Text = _weather.Symbol;
            WeatherTemp.Text = $"{_weather.Temperature:0}°";
            WeatherBox.ToolTip = $"{_weather.Place}: {_weather.Description}, {_weather.Temperature:0.0}°C";
        }

        // ---- Profil & efficiency ----
        UpdateProfileButtons();
        int eco = _eco.EcoCount;
        EcoInfo.Text = eco > 0 ? $"· {eco} proses hemat" : "";

        layoutChanged |= SetVisible(CalendarRow, s.ShowCalendar && _cal.HasCalendar);
        if (CalendarRow.Visibility == Visibility.Visible) UpdateCalendarRow(now);

        // ---- Musik ----
        layoutChanged |= UpdateProgress();

        if (layoutChanged && !_inSetMode && _mode == Mode.Expanded) AnimateExpandedHeight();
    }

    private async Task UpdateTempsAsync(bool gpu)
    {
        _tempBusy = true;
        try
        {
            var (cpu, g) = await Task.Run(() => (_hw.ReadCpuTemp(), gpu ? _hw.ReadGpuTemp() : null));
            _cpuTemp = cpu;
            _gpuTemp = g;
        }
        catch
        {
            // abaikan
        }
        finally
        {
            _tempBusy = false;
        }
    }

    private bool UpdateProgress()
    {
        bool show = AppSettings.Current.ShowMedia && _media.HasMedia && _media.HasTimeline;
        bool changed = SetVisible(ProgressRow, show);
        if (!show) return changed;

        var (pos, total) = _media.GetProgress();
        ElapsedText.Text = FormatTime(pos);
        TotalText.Text = FormatTime(total);
        SetBar(ProgressFill, total.TotalSeconds > 0 ? pos.TotalSeconds / total.TotalSeconds : 0);
        return changed;
    }

    private void UpdatePowerButtons(PowerMode mode)
    {
        foreach (var (btn, m) in new[] { (PwrEff, PowerMode.Efficiency), (PwrBal, PowerMode.Balanced), (PwrPerf, PowerMode.Performance) })
        {
            bool sel = m == mode;
            btn.Background = sel ? SegSelected : Brushes.Transparent;
            btn.Foreground = sel ? Brushes.White : DimBrush;
        }
    }

    private void UpdateMedia()
    {
        var s = AppSettings.Current;
        bool has = s.ShowMedia && _media.HasMedia;
        bool playing = has && _media.IsPlaying;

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
        // Strip selalu terlihat; warna aksen saat lagu diputar
        MiniLine.Background = playing ? _accent : MiniIdleBrush;
        CpuCompactPanel.Visibility = !playing && s.ShowCpuCompact ? Visibility.Visible : Visibility.Collapsed;

        MediaTitle.Text = has ? _media.Title : "Tidak ada musik";
        MediaArtist.Text = has ? _media.Artist : "Putar lagu di Spotify, YouTube, dll.";
        PlayIcon.Text = playing ? "" : "";
        MediaButtons.IsEnabled = has;

        // Warna aksen: ikut cover lagu atau warna tetap dari pengaturan
        Color target = s.AccentFromCover
            ? _media.Accent ?? DefaultAccent
            : ParseColor(s.AccentColor) ?? DefaultAccent;
        if (_accent.Color != target)
            _accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, TimeSpan.FromMilliseconds(450)));

        // ---- Lirik: muat saat lagu berganti ----
        string key = has ? _media.Title + "|" + _media.Artist : "";
        if (key != _lyricKey)
        {
            _lyricKey = key;
            _lyricIndex = -2;
            LyricText.Text = "";
            LyricIdleText.Text = "";
            _lyrics.Clear();
            if (has && s.ShowLyrics) _ = LoadLyricsAsync(_media.Title, _media.Artist);
        }
        bool lyricsVisible = has && s.ShowLyrics && _lyrics.HasLyrics;
        bool lyricLayout = SetVisible(LyricText, lyricsVisible);

        bool progressLayout = _mode == Mode.Expanded && UpdateProgress();
        if (_mode == Mode.Expanded && (progressLayout || lyricLayout) && !_inSetMode) AnimateExpandedHeight();
        UpdateEqualizer();
        RefreshIdle();
        EnsureLyricTimer();
    }

    // ------------------------------------------------------------------
    // Lirik (subtitle)
    // ------------------------------------------------------------------
    private async Task LoadLyricsAsync(string title, string artist)
    {
        var duration = _media.GetProgress().Duration;
        var st = AppSettings.Current;
        bool same = await _lyrics.LoadAsync(title, artist, duration, st.LyricsRomaji, st.LyricsApprox);
        if (!same) return;
        if (AppSettings.Current.LyricsRomaji)
        {
            try { _lyrics.ApplyRomaji(); } catch { }
        }
        _lyricIndex = -2;
        UpdateMedia();   // tampilkan baris lirik / mode lirik
        UpdateLyrics();
    }

    private bool LyricsActive =>
        !_hidden && AppSettings.Current.ShowLyrics && AppSettings.Current.ShowMedia &&
        _media.HasMedia && _media.IsPlaying && _lyrics.HasLyrics &&
        (_mode == Mode.Lyric || _mode == Mode.Expanded);

    private void EnsureLyricTimer()
    {
        if (LyricsActive) { if (!_lyricTimer.IsEnabled) _lyricTimer.Start(); }
        else _lyricTimer.Stop();
    }

    private void UpdateLyrics()
    {
        if (!LyricsActive)
        {
            _lyricTimer.Stop();
            return;
        }

        var (pos, _) = _media.GetProgress();
        int i = _lyrics.IndexAt(pos + TimeSpan.FromMilliseconds(200));
        if (i == _lyricIndex) return;
        _lyricIndex = i;

        var lines = _lyrics.Current!;
        string text = i < 0 ? "♪" : (lines[i].Text.Length > 0 ? lines[i].Text : "♪");
        LyricText.Text = text;
        LyricIdleText.Text = text;
        LyricText.Foreground = _accent;

        if (_mode == Mode.Lyric)
        {
            LyricBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(220)));
            AnimatePill(LyricWidth(), 32, TimeSpan.FromMilliseconds(260),
                new CubicEase { EasingMode = EasingMode.EaseOut });
        }
    }

    private const double LyricMaxW = 480;

    private double LyricWidth()
    {
        LyricIdleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Clamp(LyricIdleText.DesiredSize.Width + 40, 160, LyricMaxW);
    }

    /// <summary>Saat diam, pindah ke mode diam yang benar (mini / pil / lirik).</summary>
    private void RefreshIdle()
    {
        if (!IsLoaded || _hover || !IsIdle) return;
        var target = IdleMode();
        if (_mode != target) SetMode(target);
    }

    // ------------------------------------------------------------------
    // Cuaca
    // ------------------------------------------------------------------
    private async Task RefreshWeatherAsync()
    {
        if (!AppSettings.Current.ShowWeather) return;
        if (await _weather.RefreshIfNeededAsync() && _mode == Mode.Expanded) RefreshExpanded();
    }

    // ------------------------------------------------------------------
    // Efficiency mode & profil
    // ------------------------------------------------------------------
    private async void ApplyEco()
    {
        if (_ecoBusy) return;
        _ecoBusy = true;
        try
        {
            var s = AppSettings.Current;
            var names = s.EcoAuto
                ? EfficiencyService.ParseList(s.EcoApps)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (s.ActiveProfile == "Game") names.UnionWith(EfficiencyService.ParseList(s.GameEcoApps));
            await Task.Run(() => _eco.Apply(names));
        }
        catch { }
        finally
        {
            _ecoBusy = false;
        }
    }

    private void UpdateProfileButtons()
    {
        string active = AppSettings.Current.ActiveProfile;
        foreach (var btn in new[] { ProfNormal, ProfWork, ProfGame })
        {
            bool sel = string.Equals(btn.Tag as string, active, StringComparison.OrdinalIgnoreCase);
            btn.Background = sel ? SegSelected : Brushes.Transparent;
            btn.Foreground = sel ? Brushes.White : DimBrush;
        }
    }

    private async void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string profile) return;
        var s = AppSettings.Current;
        s.ActiveProfile = profile;
        AppSettings.Save();
        UpdateProfileButtons();

        switch (profile)
        {
            case "Kerja":
            {
                var apps = EfficiencyService.ParseList(s.NonWorkApps);
                int closed = await Task.Run(() => apps.Sum(n => Optimizer.Kill(n)));
                HardwareMonitor.SetPowerMode(PowerMode.Balanced);
                ApplyEco();
                ShowStatus("\uE821", "Profil", "Mode Kerja aktif",
                    closed > 0 ? $"{closed} proses non-kerja ditutup · mode daya Seimbang" : "Mode daya Seimbang");
                await Task.Delay(1500);
                await RunOptimizeAsync();
                break;
            }
            case "Game":
                HardwareMonitor.SetPowerMode(PowerMode.Performance);
                ApplyEco();
                ShowStatus("\uE7FC", "Profil", "Mode Game aktif", "Aplikasi kerja dihemat · mode daya Performa");
                await Task.Delay(1500);
                await RunOptimizeAsync();
                break;
            default:
                HardwareMonitor.SetPowerMode(PowerMode.Balanced);
                ApplyEco();
                ShowStatus("\uE80F", "Profil", "Mode Normal", "Semua aplikasi berjalan normal");
                break;
        }
        if (_mode == Mode.Expanded) RefreshExpanded();
    }

    private void UpdateEqualizer()
    {
        bool run = _mode == Mode.Compact && !_hidden && AppSettings.Current.ShowMedia &&
                   _media.HasMedia && _media.IsPlaying;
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

    // ------------------------------------------------------------------
    // Peringatan CPU / RAM tinggi
    // ------------------------------------------------------------------
    private void CheckResourceAlerts()
    {
        var now = DateTime.Now;
        bool alerts = AppSettings.Current.ShowAlerts;

        if (alerts && _lastCpu >= 0.8)
        {
            _cpuHighSince ??= now;
            if ((now - _cpuHighSince.Value).TotalSeconds >= 10 &&
                (now - _lastCpuAlert).TotalMinutes >= 2 && !_alertBusy)
            {
                _lastCpuAlert = now;
                _ = CpuAlertAsync();
            }
        }
        else
        {
            _cpuHighSince = null;
        }

        var (used, total) = _stats.GetMemory();
        double memLoad = total > 0 ? used / total : 0;

        // Optimasi RAM otomatis di atas batas yang diatur, dengan jeda pengaman
        var st = AppSettings.Current;
        if (st.AutoOptimizeRam && memLoad * 100 >= Math.Clamp(st.AutoOptimizeThreshold, MinAutoThreshold, 95) &&
            !_optimizing && now >= _nextAutoOptimize)
        {
            _ = AutoOptimizeAsync();
        }
        if (alerts && memLoad >= 0.9)
        {
            _memHighSince ??= now;
            if ((now - _memHighSince.Value).TotalSeconds >= 10 &&
                (now - _lastMemAlert).TotalMinutes >= 3 && !_alertBusy)
            {
                _lastMemAlert = now;
                _ = MemAlertAsync(memLoad);
            }
        }
        else
        {
            _memHighSince = null;
        }
    }

    private async Task CpuAlertAsync()
    {
        _alertBusy = true;
        try
        {
            var (name, pct) = await Task.Run(() => ProcessMonitor.TopCpu());
            string body = name.Length > 0 ? $"Paling berat: {name} ({pct:0}%)" : "Lebih dari 10 detik";
            bool canKill = Optimizer.CanKill(name);
            ShowNotify(new Pending("\uE7BA", null, "Peringatan", $"CPU tinggi · {Math.Round(_lastCpu * 100)}%", body, true,
                canKill ? $"Tutup {name}" : null,
                canKill ? () => KillProcess(name) : null,
                Confirm: true));
        }
        catch { }
        finally { _alertBusy = false; }
    }

    private async Task MemAlertAsync(double load)
    {
        _alertBusy = true;
        try
        {
            var (name, gb) = await Task.Run(() => ProcessMonitor.TopMemory());
            string body = name.Length > 0 ? $"Paling besar: {name} ({gb:0.0} GB)" : "Lebih dari 10 detik";
            ShowNotify(new Pending("\uE7BA", null, "Peringatan", $"RAM hampir penuh · {Math.Round(load * 100)}%", body, true,
                "Optimasi", () => _ = RunOptimizeAsync()));
        }
        catch { }
        finally { _alertBusy = false; }
    }

    // ------------------------------------------------------------------
    // Kalender
    // ------------------------------------------------------------------
    private async Task RefreshCalendarAsync()
    {
        await _cal.RefreshIfNeededAsync();
        _calStamp = -1; // hitung ulang daftar hari ini
    }

    private List<CalEvent> CalendarToday()
    {
        var now = DateTime.Now;
        int stamp = now.DayOfYear * 10000 + now.Hour * 60 + now.Minute;
        if (stamp != _calStamp)
        {
            _calToday = _cal.Today();
            _calStamp = stamp;
        }
        return _calToday;
    }

    private void CheckCalendarReminders()
    {
        var now = DateTime.Now;
        foreach (var e in CalendarToday())
        {
            if (e.AllDay) continue;
            double mins = (e.Start - now).TotalMinutes;
            if (mins <= 0 || mins > 10) continue;
            if (!_reminded.Add(e.Uid + "|" + e.Start.Ticks)) continue;
            ShowNotify(new Pending("", null, "Kalender", e.Title,
                $"Mulai {e.Start:HH:mm} · {Math.Ceiling(mins)} menit lagi", false));
        }
    }

    private void UpdateCalendarRow(DateTime now)
    {
        var today = CalendarToday();
        var next = today.FirstOrDefault(e => !e.AllDay && e.End > now)
                   ?? today.FirstOrDefault(e => e.AllDay);

        if (next == null)
        {
            CalTime.Text = "";
            CalTitle.Text = "Tidak ada acara lagi hari ini";
            return;
        }

        if (next.AllDay)
        {
            CalTime.Text = "Seharian";
            CalTitle.Text = next.Title;
            return;
        }

        CalTime.Text = next.Start.ToString("HH:mm");
        double mins = (next.Start - now).TotalMinutes;
        string when = mins <= 0 ? " · sedang berlangsung"
                    : mins < 60 ? $" · {Math.Ceiling(mins)} mnt lagi"
                    : "";
        CalTitle.Text = next.Title + when;
    }

    // ------------------------------------------------------------------
    // Jaringan, baterai, layar penuh, memori
    // ------------------------------------------------------------------
    private void OnNetworkSettled()
    {
        _netDebounce.Stop();
        var change = _net.CheckChange();
        if (change == null || !AppSettings.Current.NotifyNetwork) return;

        var (connected, name, wifi) = change.Value;
        if (connected)
            ShowNotify(new Pending(wifi ? "" : "", null, wifi ? "Wi-Fi" : "Jaringan",
                name.Length > 0 ? $"Tersambung ke {name}" : "Tersambung", "Internet tersedia", false));
        else
            ShowNotify(new Pending("", null, "Jaringan", "Internet terputus",
                "Periksa Wi-Fi atau kabel", true));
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

    private void OnTrim()
    {
        _trim.Stop();
        if (!IsIdle) return;
        if (!_firstTrimDone)
        {
            _firstTrimDone = true;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        // Tidak lagi merapikan memori Notch sendiri berulang-ulang:
        // itu membuat notch patah-patah setiap kali dibuka.
        if (_lastTrim != DateTime.MinValue) return;
        _lastTrim = DateTime.Now;
        NativeMethods.TrimWorkingSet();
    }

    // ------------------------------------------------------------------
    // Perpindahan mode + animasi
    // ------------------------------------------------------------------
    private void SetMode(Mode m)
    {
        if (_mode == m) return;
        _inSetMode = true;
        _mode = m;

        MiniContent.Visibility = m == Mode.Mini ? Visibility.Visible : Visibility.Collapsed;
        LyricBar.Visibility = m == Mode.Lyric ? Visibility.Visible : Visibility.Collapsed;
        Compact.Visibility = m == Mode.Compact ? Visibility.Visible : Visibility.Collapsed;
        Osd.Visibility = m == Mode.Osd ? Visibility.Visible : Visibility.Collapsed;
        Notify.Visibility = m == Mode.Notify ? Visibility.Visible : Visibility.Collapsed;
        Expanded.Visibility = m == Mode.Expanded ? Visibility.Visible : Visibility.Collapsed;
        _tick.Interval = TimeSpan.FromSeconds(m == Mode.Expanded ? 1 : 2);
        if (m != Mode.Notify) Pill.BorderBrush = NormalBorder;

        if (m == Mode.Expanded)
        {
            _net.ResetSpeed();
            RefreshExpanded();
        }

        var (w, h, r) = m switch
        {
            Mode.Expanded => (ExpandedW, MeasureExpanded(), 30.0),
            Mode.Notify => (NotifyW, NotifyH, 26.0),
            Mode.Osd => (OsdW, OsdH, 20.0),
            Mode.Lyric => (LyricWidth(), 32.0, 16.0),
            Mode.Mini when _edge != Edge.Top => (MiniH, MiniW, MiniH / 2), // garis tegak di samping
            Mode.Mini => (MiniW, MiniH, MiniH / 2),
            _ => (CompactW, CompactH, 17.0),
        };

        bool grow = m is Mode.Expanded or Mode.Notify;
        IEasingFunction sizeEase = grow
            ? new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(grow ? 360 : 240);

        AnimatePill(w, h, dur, sizeEase);
        BeginAnimation(RadiusProperty, new DoubleAnimation(r, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        FrameworkElement content = m switch
        {
            Mode.Expanded => Expanded,
            Mode.Notify => Notify,
            Mode.Osd => Osd,
            Mode.Mini => MiniContent,
            Mode.Lyric => LyricBar,
            _ => Compact,
        };
        var fadeDur = TimeSpan.FromMilliseconds(grow ? 260 : 180);
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, fadeDur));
        var scale = (ScaleTransform)content.RenderTransform;
        var pop = new DoubleAnimation(0.9, 1, fadeDur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        if (m is Mode.Compact or Mode.Mini or Mode.Lyric) { _trim.Stop(); _trim.Start(); }
        _enterDelay.Interval = TimeSpan.FromMilliseconds(m is Mode.Mini or Mode.Lyric ? 350 : 140);
        UpdateEqualizer();
        EnsureLyricTimer();
        _inSetMode = false;
    }

    private double MeasureExpanded()
    {
        Expanded.Measure(new Size(ExpandedW - 2, double.PositiveInfinity));
        return Math.Ceiling(Expanded.DesiredSize.Height) + 1;
    }

    private void AnimateExpandedHeight()
    {
        AnimatePill(ExpandedW, MeasureExpanded(), TimeSpan.FromMilliseconds(220),
            new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private void ShowOsd(string glyph, double level, string valueText, string flashText, Brush? fill)
    {
        if (_hidden) return;

        if (_mode == Mode.Expanded)
        {
            DateText.Text = flashText;
            _flashUntil = DateTime.Now.AddSeconds(1.5);
            return;
        }
        if (_mode == Mode.Notify) return; // jangan potong notifikasi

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
        if (_mode != Mode.Osd) return;
        if (_hover) SetMode(Mode.Expanded);
        else { SetMode(IdleMode()); ShowNextQueued(); }
    }

    private void ShowNotify(Pending p)
    {
        if (_hidden) return; // sedang main game: jangan ganggu
        if (_mode is Mode.Expanded or Mode.Notify || _hover)
        {
            if (_queue.Count < 5) _queue.Enqueue(p);
            return;
        }
        Present(p);
    }

    private void Present(Pending p)
    {
        NotifyApp.Text = p.App;
        NotifyTitle.Text = p.Title;
        NotifyBody.Text = p.Body;
        NotifyBody.Visibility = p.Body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifyGlyph.Text = p.Glyph;
        NotifyGlyph.Foreground = p.Alert ? AlertRed : Brushes.White;
        NotifyIconBox.Background = p.Alert ? AlertIconBg : IconBg;
        NotifyImage.Background = p.Icon == null ? null : Freeze(new ImageBrush(p.Icon) { Stretch = Stretch.UniformToFill });

        _current = p;
        _actionArmed = false;
        NotifyAction.Visibility = p.OnAction != null ? Visibility.Visible : Visibility.Collapsed;
        NotifyAction.Content = p.ActionText ?? "";
        NotifyAction.Background = SegSelected;

        _osdHide.Stop();
        if (_mode == Mode.Notify)
        {
            // Ganti isi tanpa animasi ukuran ulang
            Notify.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(200)));
        }
        else
        {
            SetMode(Mode.Notify);
        }
        Pill.BorderBrush = p.Alert ? AlertBorder : NormalBorder;
        _notifyHide.Stop();
        _notifyHide.Start();
    }

    private void OnNotifyTimeout()
    {
        _notifyHide.Stop();
        if (_mode != Mode.Notify) return;
        if (_queue.Count > 0) { Present(_queue.Dequeue()); return; }
        SetMode(_hover ? Mode.Expanded : IdleMode());
    }

    private void ShowNextQueued()
    {
        if (IsIdle && !_hover && _queue.Count > 0) Present(_queue.Dequeue());
    }

    // ------------------------------------------------------------------
    // Event UI
    // ------------------------------------------------------------------
    private void Pill_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        _leaveDelay.Stop();
        if (_mode == Mode.Notify && _current?.OnAction != null)
        {
            // Ada tombol aksi: tahan notifikasi agar tombolnya bisa diklik
            _notifyHide.Stop();
            return;
        }
        if (_mode != Mode.Expanded) _enterDelay.Start();
    }

    private void Pill_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        _enterDelay.Stop();
        _leaveDelay.Stop();
        _leaveDelay.Start();
        if (_mode == Mode.Notify)
        {
            _notifyHide.Stop();
            _notifyHide.Start();
        }
    }

    private void Pill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == Mode.Expanded) return;
        _enterDelay.Stop();
        _osdHide.Stop();
        _notifyHide.Stop();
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
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void Power_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag || !int.TryParse(tag, out int v)) return;
        var mode = (PowerMode)v;
        if (HardwareMonitor.SetPowerMode(mode))
        {
            UpdatePowerButtons(mode);
            DateText.Text = mode switch
            {
                PowerMode.Efficiency => "Mode daya · Hemat",
                PowerMode.Performance => "Mode daya · Performa",
                _ => "Mode daya · Seimbang",
            };
            _flashUntil = DateTime.Now.AddSeconds(1.5);
        }
    }

    // ------------------------------------------------------------------
    // Update otomatis (GitHub Releases)
    // ------------------------------------------------------------------
    private async Task CheckUpdatesAsync(bool manual)
    {
        bool available = await _updates.CheckAsync();
        if (!available)
        {
            if (manual) ShowStatus("\uE895", "Update", "Notch sudah versi terbaru", $"Versi {_updates.CurrentVersion}");
            return;
        }

        var v = _updates.LatestVersion!;
        if (AppSettings.Current.AutoUpdate && !manual)
        {
            // Jangan ganggu saat main game layar penuh; dicoba lagi di pengecekan berikutnya
            if (_hidden) return;
            ShowStatus("\uE895", "Update otomatis", $"Memperbarui ke Notch {v}…", "Notch akan terbuka lagi sendiri");
            await Task.Delay(4000);
            await InstallUpdateAsync();
            return;
        }

        if (!manual && _notifiedVersion == v) return; // sudah diberi tahu
        _notifiedVersion = v;
        ShowNotify(new Pending("\uE895", null, "Update tersedia", $"Notch {v} sudah rilis",
            $"Versi kamu {_updates.CurrentVersion} · klik Update untuk memasang", false,
            "Update", () => _ = InstallUpdateAsync()));
    }

    private async Task InstallUpdateAsync()
    {
        if (!_updates.UpdateAvailable) return;
        ShowStatus("\uE896", "Update", $"Mengunduh Notch {_updates.LatestVersion}…", "Tunggu sebentar");
        bool started = await _updates.DownloadAndRunAsync();
        if (started)
        {
            ExitApp(); // installer memasang lalu membuka Notch lagi
            return;
        }
        ShowStatus("\uE7BA", "Update", "Update gagal", _updates.Status);
    }

    // ------------------------------------------------------------------
    // Optimasi RAM & tutup proses
    // ------------------------------------------------------------------
    private void Optimize_Click(object sender, RoutedEventArgs e) => _ = RunOptimizeAsync();

    private void NotifyAction_Click(object sender, RoutedEventArgs e)
    {
        var p = _current;
        if (p?.OnAction == null) return;

        if (p.Confirm && !_actionArmed)
        {
            _actionArmed = true;
            NotifyAction.Content = "Yakin? Klik lagi";
            NotifyAction.Background = AlertIconBg;
            _notifyHide.Stop();
            _notifyHide.Start();
            return;
        }

        _notifyHide.Stop();
        NotifyAction.Visibility = Visibility.Collapsed;
        p.OnAction();
    }

    private async Task RunOptimizeAsync()
    {
        if (_optimizing) return;
        _optimizing = true;
        OptimizeButton.IsEnabled = false;
        try
        {
            ShowStatus("\uE945", "Optimasi RAM", "Mengoptimasi RAM…",
                Optimizer.IsAdmin ? "Mode dalam (admin): semua proses + cache sistem" : "Merapikan memori semua aplikasi");
            var r = await Task.Run(() => Optimizer.TrimAll(_stats, deep: true));
            string title = r.FreedGb >= 0.05 ? $"{r.FreedGb:0.0} GB RAM dilepas" : "RAM sudah optimal";
            string body = $"Sekarang {r.UsedGb:0.0}/{r.TotalGb:0} GB · {r.Count} proses dirapikan";
            if (!Optimizer.IsAdmin) body += " · nyalakan mode admin untuk hasil maksimal";
            ShowStatus("\uE73E", "Optimasi RAM", title, body);
        }
        catch
        {
            ShowStatus("\uE7BA", "Optimasi RAM", "Gagal mengoptimasi", "Coba lagi nanti");
        }
        finally
        {
            _optimizing = false;
            OptimizeButton.IsEnabled = true;
        }
    }

    private async Task AutoOptimizeAsync()
    {
        _optimizing = true;
        try
        {
            int threshold = Math.Clamp(AppSettings.Current.AutoOptimizeThreshold, MinAutoThreshold, 95);
            var r = await Task.Run(() => Optimizer.TrimAll(_stats, deep: false));
            double after = r.TotalGb > 0 ? r.UsedGb / r.TotalGb * 100 : 0;

            if (after < threshold)
            {
                // Berhasil turun: boleh coba lagi 5 menit lagi
                _autoBackoff = TimeSpan.FromMinutes(30);
                _nextAutoOptimize = DateTime.Now.AddMinutes(30);
            }
            else
            {
                // Memang dipakai aplikasi: jangan dipaksa terus (10 → 20 → 40 → 60 menit)
                _nextAutoOptimize = DateTime.Now + _autoBackoff;
                _autoBackoff = TimeSpan.FromMinutes(Math.Min(120, _autoBackoff.TotalMinutes * 2));
            }

            if (r.FreedGb >= 0.3)
                ShowStatus("\uE945", "Optimasi otomatis", $"{r.FreedGb:0.0} GB RAM dilepas",
                    $"RAM sekarang {after:0}% · batas {threshold}%");
        }
        catch
        {
            _nextAutoOptimize = DateTime.Now.AddMinutes(10);
        }
        finally
        {
            _optimizing = false;
        }
    }

    private async void KillProcess(string name)
    {
        ShowStatus("\uE7BA", "Proses", $"Menutup {name}…", "");
        int killed = await Task.Run(() => Optimizer.Kill(name));
        if (killed > 0)
            ShowStatus("\uE73E", "Proses", $"{name} ditutup", $"{killed} proses dihentikan");
        else
            ShowStatus("\uE7BA", "Proses", $"Gagal menutup {name}", "Mungkin butuh hak administrator");
    }

    /// <summary>Tampilkan status singkat: di baris tanggal saat terbuka, atau sebagai notifikasi.</summary>
    private void ShowStatus(string glyph, string app, string title, string body)
    {
        if (_hidden) return;
        if (_mode == Mode.Expanded)
        {
            DateText.Text = title;
            _flashUntil = DateTime.Now.AddSeconds(3);
            return;
        }
        var p = new Pending(glyph, null, app, title, body, false);
        if (_mode == Mode.Notify) Present(p);
        else ShowNotify(p);
    }

    private void ExitApp()
    {
        _tick.Stop();
        if (_winHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_winHook);
        _vb.Dispose();
        _hw.Dispose();
        try { _eco.RestoreAll(); } catch { }
        _tray?.Dispose();
        AppSettings.Save();
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------
    // Helper
    // ------------------------------------------------------------------
    /// <summary>Mode diam: garis tipis (auto-hide) atau pil kecil.</summary>
    private Mode IdleMode()
    {
        var s = AppSettings.Current;
        if (s.ShowMedia && s.ShowLyrics && s.LyricsInIdle &&
            _media.HasMedia && _media.IsPlaying && _lyrics.HasLyrics)
            return Mode.Lyric;
        return s.AutoHide ? Mode.Mini : Mode.Compact;
    }

    private bool IsIdle => _mode is Mode.Mini or Mode.Compact or Mode.Lyric;

    /// <summary>Atur visibilitas; true jika berubah.</summary>
    private static bool SetVisible(UIElement el, bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        if (el.Visibility == v) return false;
        el.Visibility = v;
        return true;
    }

    private static void SetBar(Border bar, double fraction)
        => ((ScaleTransform)bar.RenderTransform).ScaleX = Math.Clamp(fraction, 0, 1);

    private static string FormatTime(TimeSpan t)
        => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec >= 1024 * 1024) return $"{bytesPerSec / 1024 / 1024:0.0} MB/s";
        if (bytesPerSec >= 1024) return $"{bytesPerSec / 1024:0} KB/s";
        return $"{bytesPerSec:0} B/s";
    }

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

    private static Color? ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return null; }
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
