using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NotchApp.Services;

/// <summary>Ikon di system tray: Pengaturan, jalan otomatis saat Windows mulai, dan Keluar.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Notch";
    private const string TaskName = "Notch (admin)";

    private readonly NotifyIcon _icon;

    public TrayIcon(Action onSettings, Action onExit)
    {
        // Selaraskan cara autostart dengan mode admin (Run key ↔ Task Scheduler)
        if (IsAutoStart()) SetAutoStart(true);

        var autoStart = new ToolStripMenuItem("Jalan otomatis saat Windows mulai")
        {
            CheckOnClick = true,
            Checked = IsAutoStart(),
        };
        autoStart.CheckedChanged += (_, _) => SetAutoStart(autoStart.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Pengaturan…", null, (_, _) => onSettings());
        menu.Items.Add(autoStart);
        menu.Items.Add(new ToolStripMenuItem(Optimizer.IsAdmin ? "Mode admin: aktif" : "Mode admin: tidak aktif") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, (_, _) => onExit());

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = Optimizer.IsAdmin ? "Notch (admin)" : "Notch",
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

    // ------------------------------------------------------------------
    // Autostart: Run key biasa, atau Task Scheduler "highest privileges"
    // saat mode admin (supaya tidak muncul dialog UAC setiap login).
    // ------------------------------------------------------------------
    private static bool UseTask => AppSettings.Current.RunAsAdmin && Optimizer.IsAdmin;

    private static bool IsAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null || TaskExists();
    }

    private static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && !UseTask) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { }

        if (enabled && UseTask) CreateTask();
        else if (Optimizer.IsAdmin && TaskExists()) RunSchtasks("/Delete", "/TN", TaskName, "/F");
    }

    private static bool TaskExists() => RunSchtasks("/Query", "/TN", TaskName) == 0;

    private static void CreateTask()
    {
        try
        {
            string user = WindowsIdentity.GetCurrent().Name;
            string exe = Environment.ProcessPath ?? "";
            string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT5S</Delay></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{SecurityElement.Escape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--elevated</Arguments></Exec>
  </Actions>
</Task>";
            string file = Path.Combine(Path.GetTempPath(), "notch-task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            RunSchtasks("/Create", "/TN", TaskName, "/XML", file, "/F");
            try { File.Delete(file); } catch { }
        }
        catch { }
    }

    private static int RunSchtasks(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
