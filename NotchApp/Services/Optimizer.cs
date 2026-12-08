using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace NotchApp.Services;

/// <summary>
/// "Optimasi RAM": meminta Windows mengambil kembali memori yang sedang tidak dipakai
/// dari tiap aplikasi (EmptyWorkingSet). Aman: data tidak hilang, hanya dipindah ke
/// cadangan dan dimuat lagi saat dibutuhkan. Paling terasa saat RAM hampir penuh.
/// Juga menyediakan "tutup proses" untuk proses berat (kecuali proses sistem).
/// </summary>
internal static class Optimizer
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_SET_QUOTA = 0x0100;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

    /// <summary>Proses yang tidak boleh disentuh (dirapikan atau ditutup).</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "lsaiso", "svchost", "dwm", "fontdrvhost", "Memory Compression", "audiodg", "MsMpEng",
        "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "explorer", "sihost", "ctfmon",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
        "RuntimeBroker", "conhost", "spoolsv", "WmiPrvSE", "taskhostw", "Notch",
    };

    public static bool CanKill(string name) => name.Length > 0 && !Protected.Contains(name);

    public readonly record struct Result(double FreedGb, double UsedGb, double TotalGb, int Count);

    public static Result TrimAll(SystemStats stats)
    {
        var (beforeUsed, _) = stats.GetMemory();

        // Jalan dengan prioritas rendah supaya tidak membuat CPU melonjak
        var thread = Thread.CurrentThread;
        var oldPriority = thread.Priority;
        try { thread.Priority = ThreadPriority.BelowNormal; } catch { }

        int self = Environment.ProcessId;
        int foreground = 0;
        try { GetWindowThreadProcessId(GetForegroundWindow(), out foreground); } catch { }

        int count = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                // Lewati proses sistem, audio (agar suara tidak putus) dan aplikasi yang sedang dipakai
                if (p.Id <= 4 || p.Id == self || p.Id == foreground || Protected.Contains(p.ProcessName)) continue;

                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, p.Id);
                if (h == IntPtr.Zero) continue; // tidak punya izin (proses admin/sistem)
                try
                {
                    if (EmptyWorkingSet(h)) count++;
                }
                finally
                {
                    CloseHandle(h);
                }
            }
            catch
            {
                // proses sudah tertutup
            }
            finally
            {
                p.Dispose();
            }
        }

        // Rapikan Notch sendiri juga
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        NativeMethods.TrimWorkingSet();

        Thread.Sleep(700); // beri waktu Windows memperbarui angka
        try { thread.Priority = oldPriority; } catch { }
        var (afterUsed, total) = stats.GetMemory();
        return new Result(Math.Max(0, beforeUsed - afterUsed), afterUsed, total, count);
    }

    /// <summary>Tutup semua proses dengan nama ini. Kembalikan jumlah yang tertutup.</summary>
    public static int Kill(string name)
    {
        if (!CanKill(name)) return 0;
        int killed = 0;
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                p.Kill(entireProcessTree: true);
                killed++;
            }
            catch
            {
                // butuh admin atau sudah tertutup
            }
            finally
            {
                p.Dispose();
            }
        }
        return killed;
    }
}
