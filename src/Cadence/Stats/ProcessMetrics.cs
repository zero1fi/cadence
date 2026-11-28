using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Cadence.Native.NativeMethods;

namespace Cadence.Stats;

/// <summary>CPU and memory usage of this process, sampled allocation-free straight from the kernel.</summary>
public sealed class ProcessMetrics
{
    private readonly nint _process = GetCurrentProcess();
    private readonly int _cores = Environment.ProcessorCount;
    private long _lastCpu;
    private long _lastWall;

    public double CpuPercent { get; private set; }
    public double WorkingSetMb { get; private set; }
    public double PrivateMb { get; private set; }

    public ProcessMetrics() => Sample();

    /// <summary>Updates all values. CPU % is averaged since the previous call, normalised to all cores (Task Manager style).</summary>
    public void Sample()
    {
        long wall = Stopwatch.GetTimestamp();
        if (GetProcessTimes(_process, out _, out _, out long kernel, out long user))
        {
            long cpu = kernel + user; // 100 ns units
            if (_lastWall != 0)
            {
                double wallSeconds = (wall - _lastWall) / (double)Stopwatch.Frequency;
                double cpuSeconds = (cpu - _lastCpu) / 1e7;
                if (wallSeconds > 0) CpuPercent = Math.Clamp(cpuSeconds / wallSeconds / _cores * 100.0, 0, 100);
            }
            _lastCpu = cpu;
            _lastWall = wall;
        }

        if (GetProcessMemoryInfo(_process, out var counters, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>()))
        {
            WorkingSetMb = counters.WorkingSetSize / (1024.0 * 1024.0);
            PrivateMb = counters.PrivateUsage / (1024.0 * 1024.0);
        }
    }
}
