using System;
using System.Diagnostics;
using System.Threading;
using static Cadence.Native.NativeMethods;

namespace Cadence.Engine;

/// <summary>
/// Sleeps until an absolute Stopwatch timestamp using a high-resolution waitable timer
/// (sub-millisecond, no busy spinning, no global timeBeginPeriod). Wakes early when the
/// supplied event is signalled.
/// </summary>
internal sealed unsafe class PrecisionWaiter : IDisposable
{
    private readonly nint _timer;
    private readonly bool _highResolution;

    public PrecisionWaiter()
    {
        _timer = CreateWaitableTimerEx(0, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        _highResolution = _timer != 0;
        if (_timer == 0) // pre-1803 fallback: standard resolution timer
            _timer = CreateWaitableTimerEx(0, null, 0, TIMER_ALL_ACCESS);
    }

    public bool IsHighResolution => _highResolution;

    /// <summary>Returns true if the deadline was reached, false if woken by <paramref name="wake"/>.</summary>
    public bool WaitUntil(long deadlineTimestamp, WaitHandle wake)
    {
        long remaining = deadlineTimestamp - Stopwatch.GetTimestamp();
        if (remaining <= 0) return true;

        // Stopwatch ticks -> 100ns units, negative = relative.
        long due = -(long)(remaining * (10_000_000.0 / Stopwatch.Frequency));
        if (due == 0) return true;

        if (_timer == 0 || !SetWaitableTimer(_timer, in due, 0, 0, 0, false))
        {
            int ms = (int)Math.Ceiling(remaining * 1000.0 / Stopwatch.Frequency);
            return !wake.WaitOne(ms);
        }

        nint* handles = stackalloc nint[2];
        handles[0] = _timer;
        handles[1] = wake.SafeWaitHandle.DangerousGetHandle();
        uint result = WaitForMultipleObjects(2, handles, false, INFINITE);
        return result != WAIT_OBJECT_0 + 1;
    }

    public void Dispose()
    {
        if (_timer != 0) CloseHandle(_timer);
    }
}
