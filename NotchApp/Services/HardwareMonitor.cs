using System;
using System.Management;
using System.Runtime.InteropServices;

namespace NotchApp.Services;

internal enum PowerMode { Efficiency = 0, Balanced = 1, Performance = 2 }

/// <summary>
/// Suhu CPU (zona termal ACPI, tanpa admin), suhu GPU NVIDIA (NVML),
/// dan mode daya Windows (Hemat / Seimbang / Performa).
/// </summary>
internal sealed class HardwareMonitor : IDisposable
{
    // ------------------------------------------------------------------
    // Suhu CPU
    // ------------------------------------------------------------------
    private ManagementObjectSearcher? _thermal;
    private bool _thermalAvailable = true;
    private int _thermalFails;

    public double? ReadCpuTemp()
    {
        if (!_thermalAvailable) return null;
        try
        {
            _thermal ??= new ManagementObjectSearcher(@"root\cimv2",
                "SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");

            double best = double.MinValue;
            using var results = _thermal.Get();
            foreach (ManagementObject mo in results)
            {
                using (mo)
                {
                    double c = double.NaN;
                    var hp = mo["HighPrecisionTemperature"];
                    if (hp != null && Convert.ToDouble(hp) > 0)
                        c = Convert.ToDouble(hp) / 10.0 - 273.15; // persepuluh Kelvin
                    else
                    {
                        var t = mo["Temperature"];
                        if (t != null && Convert.ToDouble(t) > 0) c = Convert.ToDouble(t) - 273.15;
                    }
                    if (c > 0 && c < 125 && c > best) best = c;
                }
            }

            if (best == double.MinValue)
            {
                if (++_thermalFails >= 3) _thermalAvailable = false;
                return null;
            }
            _thermalFails = 0;
            return best;
        }
        catch
        {
            _thermalAvailable = false;
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Suhu GPU NVIDIA (nvml.dll ikut terpasang bersama driver NVIDIA)
    // ------------------------------------------------------------------
    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlGetHandle(uint index, out IntPtr device);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int NvmlGetTemperature(IntPtr device, int sensor, out uint temp);

    private bool _nvmlTried, _nvmlOk;
    private IntPtr _gpu;

    public int? ReadGpuTemp()
    {
        if (!_nvmlTried)
        {
            _nvmlTried = true;
            try { _nvmlOk = NvmlInit() == 0 && NvmlGetHandle(0, out _gpu) == 0; }
            catch { _nvmlOk = false; } // bukan NVIDIA / driver tanpa NVML
        }
        if (!_nvmlOk) return null;

        try
        {
            return NvmlGetTemperature(_gpu, 0, out uint t) == 0 ? (int)t : null;
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Mode daya Windows (sama dengan slider "Power mode" di Settings)
    // ------------------------------------------------------------------
    private static readonly Guid EfficiencyGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid PerformanceGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlay);

    public static PowerMode? GetPowerMode()
    {
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var g) != 0) return null;
            if (g == EfficiencyGuid) return PowerMode.Efficiency;
            if (g == PerformanceGuid) return PowerMode.Performance;
            return PowerMode.Balanced;
        }
        catch
        {
            return null;
        }
    }

    public static bool SetPowerMode(PowerMode mode)
    {
        try
        {
            var g = mode switch
            {
                PowerMode.Efficiency => EfficiencyGuid,
                PowerMode.Performance => PerformanceGuid,
                _ => Guid.Empty, // Seimbang
            };
            return PowerSetActiveOverlayScheme(g) == 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try { _thermal?.Dispose(); } catch { }
        if (_nvmlOk)
        {
            try { NvmlShutdown(); } catch { }
        }
    }
}
