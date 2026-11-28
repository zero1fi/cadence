using System;
using Cadence.Core;
using Cadence.Stats;

namespace Cadence.Services;

/// <summary>
/// UI-facing statistics. Values are pushed in by <see cref="AppController"/>'s sampler; property
/// change notifications only fire when a value actually changes, keeping binding work minimal.
/// </summary>
public sealed class LiveStats : ObservableObject
{
    public const int HistoryLength = 240; // 60 s at 4 samples/s

    private double _liveCps;
    private double _peakCps;
    private double _totalClicks;
    private string _sessionText = "0:00";
    private string _activeText = "0:00";
    private double _meanIntervalMs;
    private double _jitterMs;
    private double _accuracy = double.NaN;
    private double _cpuPercent;
    private double _memoryMb;
    private double _gameFps;
    private bool _gameFpsAvailable;
    private bool _gameFpsNeedsAdmin;
    private double _ratio;

    private readonly double[] _history = new double[HistoryLength];
    private int _historyHead;

    public event Action? HistoryChanged;

    public double LiveCps { get => _liveCps; set => Set(ref _liveCps, value); }
    public double PeakCps { get => _peakCps; set => Set(ref _peakCps, value); }
    /// <summary>Double so it can drive animated counters directly.</summary>
    public double TotalClicks { get => _totalClicks; set => Set(ref _totalClicks, value); }
    public string SessionText { get => _sessionText; set => Set(ref _sessionText, value); }
    public string ActiveText { get => _activeText; set => Set(ref _activeText, value); }
    public double MeanIntervalMs { get => _meanIntervalMs; set => Set(ref _meanIntervalMs, value); }
    public double JitterMs { get => _jitterMs; set => Set(ref _jitterMs, value); }
    /// <summary>Measured vs. configured average interval, in percent. NaN while not clicking.</summary>
    public double Accuracy { get => _accuracy; set => Set(ref _accuracy, value); }
    public double CpuPercent { get => _cpuPercent; set => Set(ref _cpuPercent, value); }
    public double MemoryMb { get => _memoryMb; set => Set(ref _memoryMb, value); }
    /// <summary>Frames per second of the focused game, measured from its DXGI presents.</summary>
    public double GameFps { get => _gameFps; set => Set(ref _gameFps, value); }
    public bool GameFpsAvailable { get => _gameFpsAvailable; set => Set(ref _gameFpsAvailable, value); }
    /// <summary>The measurement needs administrator rights that Cadence doesn't have.</summary>
    public bool GameFpsNeedsAdmin { get => _gameFpsNeedsAdmin; set => Set(ref _gameFpsNeedsAdmin, value); }
    /// <summary>Live CPS / target CPS, clamped to [0, 1.25] — drives gauges.</summary>
    public double Ratio { get => _ratio; set => Set(ref _ratio, value); }

    public void ApplySnapshot(in ClickSnapshot s, double targetCps)
    {
        LiveCps = Math.Round(s.LiveCps, 1);
        PeakCps = Math.Round(s.PeakCps, 1);
        TotalClicks = s.TotalClicks;
        SessionText = FormatDuration(s.Session);
        ActiveText = FormatDuration(s.Active);
        MeanIntervalMs = Math.Round(s.MeanIntervalMs, 2);
        JitterMs = Math.Round(s.JitterMs, 2);
        Ratio = targetCps > 0 ? Math.Clamp(s.LiveCps / targetCps, 0, 1.25) : 0;

        if (s.SampleCount >= 5 && targetCps > 0)
        {
            double expected = 1000.0 / targetCps;
            Accuracy = Math.Round(Math.Max(0, 100.0 - Math.Abs(s.MeanIntervalMs - expected) / expected * 100.0), 1);
        }
        else
        {
            Accuracy = double.NaN;
        }
    }

    public void PushHistory(double cps)
    {
        _history[_historyHead] = cps;
        _historyHead = (_historyHead + 1) % HistoryLength;
        HistoryChanged?.Invoke();
    }

    /// <summary>Copies history oldest → newest into <paramref name="destination"/> (length ≥ <see cref="HistoryLength"/>).</summary>
    public void CopyHistory(double[] destination)
    {
        for (int i = 0; i < HistoryLength; i++)
            destination[i] = _history[(_historyHead + i) % HistoryLength];
    }

    public void ClearHistory()
    {
        Array.Clear(_history);
        _historyHead = 0;
        HistoryChanged?.Invoke();
    }

    public static string FormatDuration(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{t.Minutes}:{t.Seconds:00}";
    }
}
