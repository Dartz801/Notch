using System;
using System.Runtime.InteropServices;

namespace NotchApp.Services;

/// <summary>
/// Membaca CPU, RAM dan baterai langsung dari Windows API.
/// Tidak memakai PerformanceCounter/WMI supaya sangat ringan.
/// </summary>
internal sealed class SystemStats
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public readonly record struct BatteryInfo(bool HasBattery, int Percent, bool Charging);

    private long _prevIdle, _prevTotal;

    public SystemStats() => SampleCpu();

    /// <summary>Pemakaian CPU (0..1) sejak pemanggilan sebelumnya.</summary>
    public double SampleCpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long total = kernel + user; // waktu kernel sudah termasuk idle
        long dIdle = idle - _prevIdle;
        long dTotal = total - _prevTotal;
        _prevIdle = idle;
        _prevTotal = total;
        if (dTotal <= 0) return 0;
        return Math.Clamp(1.0 - (double)dIdle / dTotal, 0, 1);
    }

    public (double UsedGb, double TotalGb) GetMemory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
        const double gb = 1024.0 * 1024 * 1024;
        return ((m.ullTotalPhys - m.ullAvailPhys) / gb, m.ullTotalPhys / gb);
    }

    public BatteryInfo GetBattery()
    {
        if (!GetSystemPowerStatus(out var s)) return new BatteryInfo(false, 0, false);
        bool noBattery = (s.BatteryFlag & 128) != 0 || s.BatteryLifePercent == 255;
        if (noBattery) return new BatteryInfo(false, 0, false);
        bool charging = s.ACLineStatus == 1;
        return new BatteryInfo(true, s.BatteryLifePercent, charging);
    }
}
