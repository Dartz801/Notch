using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace NotchApp.Services;

/// <summary>
/// Mencari proses paling berat. Hanya dipanggil saat CPU/RAM sudah tinggi,
/// jadi tidak membebani di waktu normal. Proses dengan nama sama (mis. chrome) digabung.
/// </summary>
internal static class ProcessMonitor
{
    /// <summary>Proses dengan pemakaian CPU terbesar selama ±1 detik.</summary>
    public static (string Name, double Percent) TopCpu()
    {
        var first = Snapshot();
        var sw = Stopwatch.StartNew();
        Thread.Sleep(1000);
        var second = Snapshot();
        double elapsedMs = Math.Max(1, sw.Elapsed.TotalMilliseconds);

        var perName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, (name, cpu)) in second)
        {
            if (!first.TryGetValue(pid, out var before) || before.Name != name) continue;
            double delta = (cpu - before.Cpu).TotalMilliseconds;
            if (delta <= 0) continue;
            perName[name] = perName.TryGetValue(name, out var v) ? v + delta : delta;
        }

        if (perName.Count == 0) return ("", 0);
        var top = perName.OrderByDescending(kv => kv.Value).First();
        double pct = top.Value / elapsedMs / Environment.ProcessorCount * 100;
        return (top.Key, pct);
    }

    /// <summary>Proses dengan pemakaian RAM terbesar (digabung per nama).</summary>
    public static (string Name, double Gb) TopMemory()
    {
        var perName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == 0) continue;
                long ws = p.WorkingSet64;
                perName[p.ProcessName] = perName.TryGetValue(p.ProcessName, out var v) ? v + ws : ws;
            }
            catch { }
            finally { p.Dispose(); }
        }

        if (perName.Count == 0) return ("", 0);
        var top = perName.OrderByDescending(kv => kv.Value).First();
        return (top.Key, top.Value / 1024.0 / 1024 / 1024);
    }

    private static Dictionary<int, (string Name, TimeSpan Cpu)> Snapshot()
    {
        var map = new Dictionary<int, (string, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == 0) continue; // "Idle"
                map[p.Id] = (p.ProcessName, p.TotalProcessorTime);
            }
            catch
            {
                // proses sistem yang dilindungi
            }
            finally
            {
                p.Dispose();
            }
        }
        return map;
    }
}
