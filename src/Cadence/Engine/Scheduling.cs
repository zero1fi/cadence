using System.Diagnostics;
using static Cadence.Native.NativeMethods;

namespace Cadence.Engine;

/// <summary>
/// Keeps the input path responsive while a game has the foreground. Windows 11 throttles
/// background processes (EcoQoS, efficiency cores, coarser timers), which shows up as a short
/// delay between pressing the hotkey and the first click. Opting out costs nothing while idle:
/// the engine and hook threads sleep on kernel objects.
/// </summary>
internal static unsafe class Scheduling
{
    private static bool _processDone;

    /// <summary>Exempts this process from execution-speed and timer-resolution throttling.</summary>
    public static void DisableProcessThrottling()
    {
        if (_processDone) return;
        _processDone = true;
        var state = new POWER_THROTTLING_STATE
        {
            Version = POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = 0, // controlled and off = never throttle
        };
        SetProcessInformation(Process.GetCurrentProcess().Handle, ProcessPowerThrottling, &state, (uint)sizeof(POWER_THROTTLING_STATE));
    }

    /// <summary>
    /// Registers the calling thread with MMCSS ("Games" task) so it is scheduled ahead of normal
    /// work when it wakes, and opts it out of EcoQoS. Returns the MMCSS handle (0 if unavailable).
    /// </summary>
    public static nint BoostCurrentThread()
    {
        var state = new POWER_THROTTLING_STATE { Version = POWER_THROTTLING_CURRENT_VERSION, ControlMask = THREAD_POWER_THROTTLING_EXECUTION_SPEED, StateMask = 0 };
        SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, &state, (uint)sizeof(POWER_THROTTLING_STATE));
        uint index = 0;
        try { return AvSetMmThreadCharacteristics("Games", ref index); }
        catch { return 0; } // avrt.dll missing (stripped Windows editions)
    }

    public static void Revert(nint mmcss)
    {
        if (mmcss != 0) AvRevertMmThreadCharacteristics(mmcss);
    }
}
