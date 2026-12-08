using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace NotchApp.Services;

/// <summary>
/// "Efficiency mode" Windows 11 otomatis: aplikasi yang dipilih dijalankan hemat
/// (EcoQoS + prioritas rendah) selama tidak sedang dipakai, dan kembali normal
/// begitu jendelanya aktif. Sama seperti klik kanan › Efficiency mode di Task Manager.
/// </summary>
internal sealed class EfficiencyService
{
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint IDLE_PRIORITY_CLASS = 0x40;
    private const uint NORMAL_PRIORITY_CLASS = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass,
        ref PROCESS_POWER_THROTTLING_STATE info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

    /// <summary>pid → sedang dalam mode hemat.</summary>
    private readonly Dictionary<int, bool> _state = new();

    public int EcoCount => _state.Count(kv => kv.Value);

    public static HashSet<string> ParseList(string? list)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(list)) return set;
        foreach (var part in list.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length > 0) set.Add(name);
        }
        return set;
    }

    /// <summary>
    /// Terapkan: proses bernama di <paramref name="names"/> → hemat, kecuali aplikasi yang
    /// sedang aktif. Proses yang sebelumnya hemat tapi kini tidak termasuk → dinormalkan.
    /// </summary>
    public void Apply(HashSet<string> names)
    {
        string foregroundName = "";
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

        var alive = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                alive.Add(p.Id);
                bool listed = names.Contains(p.ProcessName);
                bool wasEco = _state.TryGetValue(p.Id, out var e) && e;
                if (!listed && !wasEco) continue;

                bool wantEco = listed && !string.Equals(p.ProcessName, foregroundName, StringComparison.OrdinalIgnoreCase);
                if (wantEco == wasEco && _state.ContainsKey(p.Id)) continue;

                if (SetEco(p.Id, wantEco)) _state[p.Id] = wantEco;
                else _state.Remove(p.Id);
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }

        // Lupakan proses yang sudah tertutup
        foreach (var pid in _state.Keys.Where(pid => !alive.Contains(pid)).ToList())
            _state.Remove(pid);
    }

    /// <summary>Kembalikan semua proses yang dibuat hemat ke normal (saat Notch ditutup).</summary>
    public void RestoreAll()
    {
        foreach (var pid in _state.Where(kv => kv.Value).Select(kv => kv.Key).ToList())
            SetEco(pid, false);
        _state.Clear();
    }

    private static bool SetEco(int pid, bool eco)
    {
        IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = eco ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
            };
            bool ok = SetProcessInformation(h, ProcessPowerThrottling, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            SetPriorityClass(h, eco ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);
            return ok;
        }
        finally
        {
            CloseHandle(h);
        }
    }
}
