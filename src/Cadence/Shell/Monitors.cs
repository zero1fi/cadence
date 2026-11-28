using System;
using System.Collections.Generic;
using static Cadence.Native.NativeMethods;
using Cadence.Core;

namespace Cadence.Shell;

public sealed record MonitorInfo(nint Handle, string DeviceName, RECT Bounds, RECT WorkArea, bool IsPrimary, int Index, double Scale)
{
    public string DisplayName =>
        $"{Loc.F("C.Display", Index)}  ·  {Bounds.Width}×{Bounds.Height}{(IsPrimary ? "  ·  " + Loc.T("C.Primary") : string.Empty)}";

    public override string ToString() => DisplayName;
}

/// <summary>Enumerates monitors in physical pixels (the process is per-monitor DPI aware).</summary>
public static unsafe class Monitors
{
    public static List<MonitorInfo> GetAll()
    {
        var handles = new List<nint>();
        MonitorEnumProc proc = (h, _, _, _) => { handles.Add(h); return true; };
        EnumDisplayMonitors(0, 0, proc, 0);
        GC.KeepAlive(proc);

        var result = new List<MonitorInfo>(handles.Count);
        foreach (nint h in handles)
            if (TryGet(h, out var info)) result.Add(info);

        // Stable, human-friendly numbering: primary first, then left-to-right, top-to-bottom.
        result.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            int x = a.Bounds.Left.CompareTo(b.Bounds.Left);
            return x != 0 ? x : a.Bounds.Top.CompareTo(b.Bounds.Top);
        });
        for (int i = 0; i < result.Count; i++) result[i] = result[i] with { Index = i + 1 };
        return result;
    }

    public static MonitorInfo? FromWindow(nint hwnd)
    {
        nint h = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        return Find(h);
    }

    public static MonitorInfo? FromRect(RECT rect, bool nearest)
    {
        nint h = MonitorFromRect(in rect, nearest ? MONITOR_DEFAULTTONEAREST : MONITOR_DEFAULTTONULL);
        return h == 0 ? null : Find(h);
    }

    public static MonitorInfo Primary()
    {
        var all = GetAll();
        foreach (var m in all) if (m.IsPrimary) return m;
        return all[0];
    }

    public static MonitorInfo? ByDevice(string? device)
    {
        if (string.IsNullOrEmpty(device)) return null;
        foreach (var m in GetAll())
            if (string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase)) return m;
        return null;
    }

    private static MonitorInfo? Find(nint handle)
    {
        foreach (var m in GetAll()) if (m.Handle == handle) return m;
        return null;
    }

    private static bool TryGet(nint handle, out MonitorInfo info)
    {
        var mi = new MONITORINFOEX { cbSize = (uint)sizeof(MONITORINFOEX) };
        if (!GetMonitorInfo(handle, ref mi))
        {
            info = null!;
            return false;
        }
        double scale = 1.0;
        if (GetDpiForMonitor(handle, 0, out uint dpiX, out _) == 0 && dpiX > 0) scale = dpiX / 96.0;
        info = new MonitorInfo(handle, new string(mi.szDevice), mi.rcMonitor, mi.rcWork, (mi.dwFlags & MONITORINFOF_PRIMARY) != 0, 0, scale);
        return true;
    }
}
