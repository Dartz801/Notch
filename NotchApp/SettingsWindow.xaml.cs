using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using NotchApp.Services;

namespace NotchApp;

public partial class SettingsWindow : Window
{
    private static readonly string[] SwatchColors =
    {
        "#4ADE80", "#60A5FA", "#A78BFA", "#F472B6", "#F87171", "#FBBF24", "#2DD4BF", "#FFFFFF",
    };

    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Func<string> _notifStatus;
    private readonly Func<string> _calStatus;
    private readonly Action _reloadCalendar;
    private bool _loading = true;

    public SettingsWindow(Func<string> notifStatus, Func<string> calStatus, Action reloadCalendar)
    {
        _notifStatus = notifStatus;
        _calStatus = calStatus;
        _reloadCalendar = reloadCalendar;

        InitializeComponent();
        DataContext = AppSettings.Current;

        // Setiap binding yang berubah → terapkan langsung, simpan sebentar kemudian
        AddHandler(Binding.SourceUpdatedEvent, new EventHandler<DataTransferEventArgs>((_, _) => OnChanged()));

        var s = AppSettings.Current;
        PosLeft.IsChecked = s.Position == "Left";
        PosRight.IsChecked = s.Position == "Right";
        PosCenter.IsChecked = s.Position != "Left" && s.Position != "Right";
        AccentCover.IsChecked = s.AccentFromCover;
        AccentFixed.IsChecked = !s.AccentFromCover;
        BuildSwatches();

        _save.Tick += (_, _) => { _save.Stop(); AppSettings.Save(); };
        _status.Tick += (_, _) => RefreshStatus();
        _status.Start();
        RefreshStatus();

        Closed += (_, _) =>
        {
            _status.Stop();
            _save.Stop();
            AppSettings.Save();
        };
        _loading = false;
    }

    private void OnChanged()
    {
        if (_loading) return;
        AppSettings.RaiseChanged();
        _save.Stop();
        _save.Start();
    }

    private void RefreshStatus()
    {
        NotifStatus.Text = "Status: " + _notifStatus();
        CalStatus.Text = _calStatus();
    }

    private void BuildSwatches()
    {
        Swatches.Children.Clear();
        var template = (ControlTemplate)FindResource("SwatchTemplate");
        foreach (var hex in SwatchColors)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            bool selected = string.Equals(hex, AppSettings.Current.AccentColor, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 6),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(selected ? 2.5 : 0),
                Template = template,
                Tag = hex,
                ToolTip = hex,
            };
            btn.Click += (_, _) =>
            {
                AppSettings.Current.AccentColor = hex;
                AppSettings.Current.AccentFromCover = false;
                AccentFixed.IsChecked = true;
                BuildSwatches();
                OnChanged();
            };
            Swatches.Children.Add(btn);
        }
    }

    private void Pos_Checked(object sender, RoutedEventArgs e)
    {
        string pos = sender == PosLeft ? "Left" : sender == PosRight ? "Right" : "Center";
        if (AppSettings.Current.Position == pos) return;
        AppSettings.Current.Position = pos;
        OnChanged();
    }

    private void Accent_Checked(object sender, RoutedEventArgs e)
    {
        bool fromCover = sender == AccentCover;
        if (AppSettings.Current.AccentFromCover == fromCover) return;
        AppSettings.Current.AccentFromCover = fromCover;
        OnChanged();
    }

    private void ReloadCalendar_Click(object sender, RoutedEventArgs e)
    {
        // Pastikan isi kotak alamat tersimpan walau fokus belum pindah
        IcsBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        AppSettings.Save();
        _reloadCalendar();
        CalStatus.Text = "Memuat…";
    }

    private void OpenNotifPrivacy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:privacy-notifications") { UseShellExecute = true });
        }
        catch { }
    }
}
