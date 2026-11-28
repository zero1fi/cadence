using System;
using System.Diagnostics;
using System.Threading;

namespace Cadence.Stats;

/// <summary>Read-only snapshot of click statistics, computed on demand by the UI.</summary>
public readonly record struct ClickSnapshot(
    double LiveCps,
    double PeakCps,
    long TotalClicks,
    TimeSpan Session,
    TimeSpan Active,
    double MeanIntervalMs,
    double JitterMs,
    int SampleCount);

/// <summary>
/// Thread-safe click recorder. The click thread writes timestamps into a fixed ring buffer
/// (no allocations); readers compute live rates from it when they sample.
/// </summary>
public sealed class ClickStats
{
    private const int Capacity = 4096; // ≥4 s of history even at the 1000 CPS cap
    private const int Mask = Capacity - 1;
    private static readonly long Freq = Stopwatch.Frequency;

    private readonly long[] _ring = new long[Capacity];
    private readonly object _gate = new();
    private long _head;          // total writes into ring since reset
    private long _total;
    private long _sessionStart = Stopwatch.GetTimestamp();
    private long _activeAccumulated;
    private long _activeSince;   // 0 when not clicking
    private double _peak;

    public void RecordClick(long timestamp)
    {
        lock (_gate)
        {
            _ring[_head & Mask] = timestamp;
            _head++;
            _total++;
        }
    }

    public long TotalClicks => Interlocked.Read(ref _total);

    public void SetActive(bool active)
    {
        lock (_gate)
        {
            long now = Stopwatch.GetTimestamp();
            if (active && _activeSince == 0) _activeSince = now;
            else if (!active && _activeSince != 0)
            {
                _activeAccumulated += now - _activeSince;
                _activeSince = 0;
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            long now = Stopwatch.GetTimestamp();
            _head = 0;
            _total = 0;
            _peak = 0;
            _sessionStart = now;
            _activeAccumulated = 0;
            if (_activeSince != 0) _activeSince = now;
        }
    }

    /// <summary>Live clicks/s. Exposed separately so a cheap HUD tick doesn't compute interval statistics.</summary>
    public double LiveCps()
    {
        lock (_gate) return ComputeLiveCps(Stopwatch.GetTimestamp());
    }

    public ClickSnapshot Snapshot()
    {
        lock (_gate)
        {
            long now = Stopwatch.GetTimestamp();
            double cps = ComputeLiveCps(now);

            // Interval statistics over the last ≤2 s of clicks (max 400 intervals).
            long available = Math.Min(_head, Capacity);
            long horizon = now - 2 * Freq;
            int n = 0;
            double sum = 0, sumSq = 0;
            long newer = 0;
            for (long i = 0; i < available && n < 400; i++)
            {
                long ts = _ring[(_head - 1 - i) & Mask];
                if (ts < horizon) break;
                if (i > 0)
                {
                    double ms = (newer - ts) * 1000.0 / Freq;
                    sum += ms;
                    sumSq += ms * ms;
                    n++;
                }
                newer = ts;
            }

            // Stale samples (clicking stopped) are not meaningful for timing quality.
            bool fresh = available > 0 && now - _ring[(_head - 1) & Mask] < Freq;
            double mean = n > 0 && fresh ? sum / n : 0;
            double jitter = n > 1 && fresh ? Math.Sqrt(Math.Max(0, sumSq / n - mean * mean)) : 0;

            long active = _activeAccumulated + (_activeSince != 0 ? now - _activeSince : 0);
            return new ClickSnapshot(
                cps,
                _peak,
                _total,
                TimeSpan.FromSeconds((now - _sessionStart) / (double)Freq),
                TimeSpan.FromSeconds(active / (double)Freq),
                mean,
                jitter,
                fresh ? n : 0);
        }
    }

    // Caller holds _gate.
    private double ComputeLiveCps(long now)
    {
        long available = Math.Min(_head, Capacity);
        if (available == 0) return 0;

        long windowStart = now - Freq;
        long newest = _ring[(_head - 1) & Mask];
        if (newest < windowStart) return 0;

        int count = 0;
        long oldest = newest;
        for (long i = 0; i < available; i++)
        {
            long ts = _ring[(_head - 1 - i) & Mask];
            if (ts < windowStart) break;
            oldest = ts;
            count++;
        }

        double cps;
        if (count >= 3)
        {
            double span = (newest - oldest) / (double)Freq;
            double meanInterval = span / (count - 1);
            // While clicks keep arriving, measure the true rate from the intervals; once
            // they stop, fall back to the 1 s window count so the value decays honestly.
            double sinceLast = (now - newest) / (double)Freq;
            cps = sinceLast <= meanInterval * 2.5 ? (count - 1) / span : count;
        }
        else
        {
            cps = count;
        }

        if (cps > _peak) _peak = cps;
        return cps;
    }
}
