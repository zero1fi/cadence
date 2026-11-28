using System;
using System.Diagnostics;
using System.Threading;
using Cadence.Stats;

namespace Cadence.Engine;

/// <summary>
/// The clicking engine. Runs on one dedicated thread that sleeps on a kernel event while idle
/// (zero CPU) and on a high-resolution waitable timer while clicking. Clicks are scheduled on
/// an absolute timeline so timing errors never accumulate and the average rate is exact.
/// All public members are thread-safe and may be called from the hook thread or the UI thread.
/// </summary>
public sealed class ClickEngine : IDisposable
{
    private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

    private readonly ClickStats _stats;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly ForegroundGate _gate = new();
    private readonly Random _random = new();

    private volatile ClickConfig _config = ClickConfig.Default;
    private volatile bool _active;
    private volatile bool _disposed;
    private int _state = (int)EngineState.Idle;

    /// <summary>Raised on the click thread whenever <see cref="State"/> changes. Handlers must be quick.</summary>
    public event Action<EngineState>? StateChanged;

    public ClickEngine(ClickStats stats)
    {
        _stats = stats;
        Scheduling.DisableProcessThrottling();
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Cadence click engine",
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
    }

    public ClickConfig Config
    {
        get => _config;
        set => _config = value ?? throw new ArgumentNullException(nameof(value));
    }

    public bool IsActive => _active;
    public EngineState State => (EngineState)Volatile.Read(ref _state);

    public void Start()
    {
        if (_active) return;
        _active = true;
        _wake.Set();
    }

    public void Stop()
    {
        if (!_active) return;
        _active = false;
        _wake.Set();
    }

    public void Toggle()
    {
        if (_active) Stop(); else Start();
    }

    private void Run()
    {
        using var waiter = new PrecisionWaiter();
        nint mmcss = Scheduling.BoostCurrentThread();

        while (!_disposed)
        {
            if (!_active)
            {
                Publish(EngineState.Idle);
                _wake.WaitOne();
                continue;
            }

            long next = Stopwatch.GetTimestamp();
            while (_active && !_disposed)
            {
                ClickConfig cfg = _config;
                EngineState gate = _gate.Check(cfg);

                double intervalMs = NextIntervalMs(cfg);
                if (gate == EngineState.Clicking)
                {
                    // Input first, bookkeeping after: the first click of a burst goes out the moment the thread wakes.
                    double press = Math.Min(cfg.PressMs, intervalMs * 0.8);
                    long downAt = Stopwatch.GetTimestamp();
                    if (press < 0.5) InputSender.Click(cfg.Output, cfg.KeyVk);
                    else InputSender.Down(cfg.Output, cfg.KeyVk);
                    Publish(gate);
                    if (press >= 0.5) Release(cfg, downAt + (long)(press * TicksPerMs), waiter);
                    _stats.RecordClick(downAt);
                }
                else
                {
                    Publish(gate);
                }

                next += (long)(intervalMs * TicksPerMs);
                long now = Stopwatch.GetTimestamp();
                // If we fell behind (system stall, long press), resynchronise instead of bursting.
                if (next < now) next = now;

                // Woken early: either stopped (loop exits) or a config change (keep schedule).
                while (_active && !_disposed && !waiter.WaitUntil(next, _wake)) { }
            }
        }

        Publish(EngineState.Idle);
        Scheduling.Revert(mmcss);
    }

    private void Release(ClickConfig cfg, long releaseAt, PrecisionWaiter waiter)
    {
        // Release is guaranteed even if Stop() arrives mid-press.
        while (!waiter.WaitUntil(releaseAt, _wake) && Stopwatch.GetTimestamp() < releaseAt && _active) { }
        InputSender.Up(cfg.Output, cfg.KeyVk);
    }

    private double NextIntervalMs(ClickConfig cfg)
    {
        double cps = Math.Clamp(cfg.Cps, ClickConfig.MinCps, ClickConfig.MaxCps);
        double interval = 1000.0 / cps;
        if (cfg.Randomize && cfg.JitterPercent > 0)
        {
            // Approximately normal variation (Box–Muller), bounded to ±JitterPercent.
            double u1 = 1.0 - _random.NextDouble();
            double u2 = _random.NextDouble();
            double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            double offset = Math.Clamp(z * 0.4, -1.0, 1.0) * (cfg.JitterPercent / 100.0);
            interval *= 1.0 + offset;
        }
        return Math.Max(interval, 0.5);
    }

    private void Publish(EngineState state)
    {
        int previous = Interlocked.Exchange(ref _state, (int)state);
        if (previous == (int)state) return;
        _stats.SetActive(state == EngineState.Clicking);
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active = false;
        _wake.Set();
        _thread.Join(1000);
        _wake.Dispose();
    }
}
