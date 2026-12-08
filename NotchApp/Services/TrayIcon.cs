using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NotchApp.Services;

/// <summary>Ikon di system tray: Pengaturan, jalan otomatis saat Windows mulai, dan Keluar.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Notch";

    private readonly NotifyIcon _icon;

    public TrayIcon(Action onSettings, Action onExit)
    {
        var autoStart = new ToolStripMenuItem("Jalan otomatis saat Windows mulai")
        {
            CheckOnClick = true,
            Checked = IsAutoStart(),
        };
        autoStart.CheckedChanged += (_, _) => SetAutoStart(autoStart.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Pengaturan…", null, (_, _) => onSettings());
        menu.Items.Add(autoStart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, (_, _) => onExit());

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Notch",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => onSettings();
    }

    private static Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (path != null)
            {
                var icon = Icon.ExtractAssociatedIcon(path);
                if (icon != null) return icon;
            }
        }
        catch { }
        return SystemIcons.Application;
    }

    private static bool IsAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null;
    }

    private static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
