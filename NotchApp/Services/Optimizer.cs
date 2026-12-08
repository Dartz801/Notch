using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace NotchApp.Services;

/// <summary>
/// Optimasi RAM.
/// - Mode lembut (otomatis): rapikan memori menganggur aplikasi milik pengguna,
///   lewati aplikasi yang sedang dipakai.
/// - Mode dalam (tombol ⚡): rapikan semua aplikasi. Jika Notch berjalan sebagai
///   administrator, juga mengosongkan working set SEMUA proses (termasuk sistem),
///   menulis halaman "modified" ke disk dan membuang cache standby berprioritas rendah
///   — cara yang sama dengan Advanced SystemCare / RAMMap.
/// Data tidak hilang: Windows memuat ulang halaman saat dibutuhkan.
/// </summary>
internal static class Optimizer
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_SET_QUOTA = 0x0100;

    // NtSetSystemInformation(SystemMemoryListInformation, …)
    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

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

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetSystemFileCacheSize(IntPtr min, IntPtr max, int flags);

    // ---- Hak istimewa (privilege) ----
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state,
        int length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    /// <summary>Proses yang tidak pernah ditutup.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "lsaiso", "svchost", "dwm", "fontdrvhost", "Memory Compression", "audiodg", "MsMpEng",
        "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "explorer", "sihost", "ctfmon",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
        "RuntimeBroker", "conhost", "spoolsv", "WmiPrvSE", "taskhostw", "Notch",
    };

    /// <summary>Tidak dirapikan sama sekali (agar suara & tampilan tidak tersendat).</summary>
    private static readonly HashSet<string> NeverTrim = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "audiodg", "dwm", "csrss",
    };

    /// <summary>Browser tidak dirapikan oleh optimasi otomatis (tab akan terasa lambat).</summary>
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "opera", "opera_gx", "chrome", "msedge", "firefox", "brave", "vivaldi", "msedgewebview2",
    };

    private static bool _privilegesEnabled;

    public static bool IsAdmin
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool CanKill(string name) => name.Length > 0 && !Protected.Contains(name);

    public readonly record struct Result(double FreedGb, double UsedGb, double TotalGb, int Count, bool Deep);

    /// <param name="deep">true = tombol manual (semua aplikasi, + pembersihan sistem jika admin).</param>
    public static Result TrimAll(SystemStats stats, bool deep)
    {
        var (beforeUsed, _) = stats.GetMemory();

        var thread = Thread.CurrentThread;
        var oldPriority = thread.Priority;
        try { thread.Priority = ThreadPriority.BelowNormal; } catch { }

        bool admin = IsAdmin;
        if (admin) EnablePrivileges();

        int self = Environment.ProcessId;
        // Mode lembut: lewati SEMUA proses milik aplikasi yang sedang dipakai
        // (mis. semua opera.exe: tiap tab punya proses sendiri) + semua browser.
        string foregroundName = "";
        if (!deep)
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out int fgPid);
                if (fgPid > 0)
                {
                    using var fg = Process.GetProcessById(fgPid);
                    foregroundName = fg.ProcessName;
                }
            }
            catch { }
        }

        // 1) Rapikan working set tiap proses yang bisa dibuka
        int count = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.Id == self || NeverTrim.Contains(p.ProcessName)) continue;
                if (!deep && (Protected.Contains(p.ProcessName) || Browsers.Contains(p.ProcessName) ||
                              string.Equals(p.ProcessName, foregroundName, StringComparison.OrdinalIgnoreCase))) continue;

                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, p.Id);
                if (h == IntPtr.Zero) continue; // proses sistem tanpa hak admin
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

        // 2) Mode dalam + admin: pembersihan tingkat sistem (seperti ASC / RAMMap)
        bool deepDone = false;
        if (deep && admin)
        {
            deepDone |= MemoryCommand(MemoryEmptyWorkingSets);
            deepDone |= MemoryCommand(MemoryFlushModifiedList);
            deepDone |= MemoryCommand(MemoryPurgeLowPriorityStandbyList);
            try { SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0); } catch { }
        }

        // 3) Notch sendiri
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        NativeMethods.TrimWorkingSet();

        Thread.Sleep(700); // beri waktu Windows memperbarui angka
        try { thread.Priority = oldPriority; } catch { }

        var (afterUsed, total) = stats.GetMemory();
        return new Result(Math.Max(0, beforeUsed - afterUsed), afterUsed, total, count, deepDone);
    }

    private static bool MemoryCommand(int command)
    {
        try
        {
            int cmd = command;
            return NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void EnablePrivileges()
    {
        if (_privilegesEnabled) return;
        _privilegesEnabled = true;
        foreach (var name in new[] { "SeDebugPrivilege", "SeProfileSingleProcessPrivilege", "SeIncreaseQuotaPrivilege" })
        {
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out var token)) continue; // ADJUST | QUERY
                try
                {
                    if (!LookupPrivilegeValue(null, name, out long luid)) continue;
                    var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 0x2 }; // ENABLED
                    AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            catch { }
        }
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

    /// <summary>Jalankan ulang Notch sebagai administrator (muncul dialog UAC).</summary>
    public static bool RelaunchAsAdmin()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (path == null) return false;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", Arguments = "--elevated" });
            return true;
        }
        catch
        {
            return false; // pengguna menekan "No" di UAC
        }
    }
}
