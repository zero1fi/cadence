using System;
using System.Collections.Generic;
using System.ComponentModel;
using Cadence.Core;
using Cadence.Overlay;
using Cadence.Settings;
using Cadence.Shell;
using static Cadence.Native.NativeMethods;

namespace Cadence.Services;

public enum HudAnchor
{
    TopLeft, TopCenter, TopRight,
    MiddleLeft, Center, MiddleRight,
    BottomLeft, BottomCenter, BottomRight,
}

/// <summary>
/// Owns the overlay window's lifecycle, placement (multi-monitor, DPI-aware, persisted per
/// monitor), interactivity (click-through vs. edit mode) and the always-on-top guarantee.
/// The window only exists while the HUD is enabled, so a disabled HUD costs nothing.
/// </summary>
public sealed class HudController : ObservableObject, IDisposable
{
    private readonly AppController _app;
    private readonly HudSettings _s;
    private readonly WinEventProc _foregroundProc;
    private HudWindow? _window;
    private nint _foregroundHook;
    private bool _editMode;
    private bool _fpsAcquired;
    private List<MonitorInfo> _monitors = new();
    private MonitorInfo? _selectedMonitor;

    public HudController(AppController app)
    {
        _app = app;
        _s = app.Settings.Hud;
        _s.PropertyChanged += OnSettingChanged;
        _foregroundProc = OnForegroundChanged;
        RefreshMonitors();
    }

    public bool IsShown => _window?.IsVisible == true;

    public bool EditMode
    {
        get => _editMode;
        set
        {
            if (value && !_s.Enabled) _s.Enabled = true; // editing implies visible
            if (!Set(ref _editMode, value)) return;
            ApplyInteractivity();
            if (!value) SavePosition();
        }
    }

    public IReadOnlyList<MonitorInfo> MonitorList => _monitors;

    /// <summary>Monitor the HUD lives on. Setting it moves the HUD, keeping its relative position.</summary>
    public MonitorInfo? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (value == null || Equals(value, _selectedMonitor)) return;
            var previous = CurrentMonitor();
            _selectedMonitor = value;
            OnPropertyChanged();
            if (_window != null && previous != null && previous.DeviceName != value.DeviceName)
            {
                _window.GetPhysicalRect(out RECT r);
                double fx = (r.Left - previous.Bounds.Left) / (double)Math.Max(1, previous.Bounds.Width - r.Width);
                double fy = (r.Top - previous.Bounds.Top) / (double)Math.Max(1, previous.Bounds.Height - r.Height);
                int x = value.Bounds.Left + (int)Math.Round(Math.Clamp(fx, 0, 1) * Math.Max(0, value.Bounds.Width - r.Width));
                int y = value.Bounds.Top + (int)Math.Round(Math.Clamp(fy, 0, 1) * Math.Max(0, value.Bounds.Height - r.Height));
                MoveTo(x, y);
            }
            else
            {
                _s.MonitorDevice = value.DeviceName;
            }
        }
    }

    public void Initialize()
    {
        if (_s.Enabled) Show();
    }

    public void RefreshMonitors()
    {
        _monitors = Monitors.GetAll();
        OnPropertyChanged(nameof(MonitorList));
        var current = Monitors.ByDevice(_s.MonitorDevice);
        _selectedMonitor = current != null ? _monitors.Find(m => m.DeviceName == current.DeviceName) : _monitors.Find(m => m.IsPrimary);
        OnPropertyChanged(nameof(SelectedMonitor));
    }

    // ───────────────────────────── Lifecycle ─────────────────────────────

    private void Show()
    {
        if (_window != null) return;
        _window = new HudWindow(_app);
        _window.SourceReady += OnWindowReady;
        _window.MoveFinished += SavePosition;
        _window.DisplaysChanged += OnDisplaysChanged;
        _window.IsVisibleChanged += (_, _) => { RefreshFpsMeter(); _app.UpdateSamplerState(); OnPropertyChanged(nameof(IsShown)); };
        _window.Show();

        if (_foregroundHook == 0)
            _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    private void Hide()
    {
        if (_window == null) return;
        if (_editMode) { _editMode = false; OnPropertyChanged(nameof(EditMode)); }
        SavePosition();
        var w = _window;
        _window = null;
        w.Close();
        if (_foregroundHook != 0) { UnhookWinEvent(_foregroundHook); _foregroundHook = 0; }
        RefreshFpsMeter();
        _app.UpdateSamplerState();
        OnPropertyChanged(nameof(IsShown));
    }

    private void OnWindowReady()
    {
        RestorePosition();
        ApplyInteractivity();
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HudSettings.Enabled):
                if (_s.Enabled) Show(); else Hide();
                break;
            case nameof(HudSettings.ClickThrough):
                ApplyInteractivity();
                break;
            case nameof(HudSettings.ShowFps):
                RefreshFpsMeter();
                break;
        }
    }

    /// <summary>The game FPS trace session only runs while an FPS readout is visible.</summary>
    public void RefreshFpsMeter()
    {
        bool want = (IsShown && _s.ShowFps) || _app.PerformanceVisible;
        if (want == _fpsAcquired) return;
        _fpsAcquired = want;
        if (want) _app.GameFps.Acquire(); else _app.GameFps.Release();
    }

    private void ApplyInteractivity()
    {
        if (_window == null) return;
        _window.SetInteractive(!_s.ClickThrough || _editMode);
        _window.SetEditMode(_editMode);
    }

    // Keeps the HUD above borderless-fullscreen games that grab the foreground. Event driven: no polling.
    private void OnForegroundChanged(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time)
        => _window?.EnsureTopmost();

    // ───────────────────────────── Placement ─────────────────────────────

    public void Snap(HudAnchor anchor)
    {
        if (_window == null) return;
        var monitor = _selectedMonitor ?? CurrentMonitor() ?? Monitors.Primary();
        _window.GetPhysicalRect(out RECT r);
        RECT work = monitor.WorkArea;
        int margin = (int)Math.Round(20 * monitor.Scale);
        int col = (int)anchor % 3, row = (int)anchor / 3;
        int x = col switch
        {
            0 => work.Left + margin,
            1 => work.Left + (work.Width - r.Width) / 2,
            _ => work.Right - r.Width - margin,
        };
        int y = row switch
        {
            0 => work.Top + margin,
            1 => work.Top + (work.Height - r.Height) / 2,
            _ => work.Bottom - r.Height - margin,
        };
        MoveTo(x, y);
    }

    public void ResetPosition()
    {
        _selectedMonitor = Monitors.Primary();
        OnPropertyChanged(nameof(SelectedMonitor));
        Snap(HudAnchor.MiddleLeft);
    }

    private void MoveTo(int x, int y)
    {
        if (_window == null) return;
        _window.SetPhysicalPosition(x, y);
        SavePosition();
    }

    private void RestorePosition()
    {
        if (_window == null) return;
        var monitor = Monitors.ByDevice(_s.MonitorDevice);
        if (monitor == null || _s.OffsetX < 0 || _s.OffsetY < 0)
        {
            ResetPosition();
            return;
        }

        _window.GetPhysicalRect(out RECT r);
        int x = monitor.Bounds.Left + _s.OffsetX;
        int y = monitor.Bounds.Top + _s.OffsetY;
        // Never restore off-screen (resolution or layout may have changed since last run).
        x = Math.Clamp(x, monitor.Bounds.Left, Math.Max(monitor.Bounds.Left, monitor.Bounds.Right - r.Width));
        y = Math.Clamp(y, monitor.Bounds.Top, Math.Max(monitor.Bounds.Top, monitor.Bounds.Bottom - r.Height));
        _window.SetPhysicalPosition(x, y);
        SyncSelectedMonitor();
    }

    private void SavePosition()
    {
        if (_window == null || !_window.HasHandle) return;
        _window.GetPhysicalRect(out RECT r);
        var monitor = Monitors.FromRect(r, nearest: true);
        if (monitor == null) return;
        _s.MonitorDevice = monitor.DeviceName;
        _s.OffsetX = Math.Max(0, r.Left - monitor.Bounds.Left);
        _s.OffsetY = Math.Max(0, r.Top - monitor.Bounds.Top);
        SyncSelectedMonitor();
    }

    private void SyncSelectedMonitor()
    {
        var current = CurrentMonitor();
        if (current == null) return;
        var match = _monitors.Find(m => m.DeviceName == current.DeviceName);
        if (match != null && !Equals(match, _selectedMonitor))
        {
            _selectedMonitor = match;
            OnPropertyChanged(nameof(SelectedMonitor));
        }
    }

    private MonitorInfo? CurrentMonitor() => _window is { HasHandle: true } ? Monitors.FromWindow(_window.Handle) : null;

    private void OnDisplaysChanged()
    {
        RefreshMonitors();
        // Re-validate against the new layout; RestorePosition clamps or falls back to primary.
        RestorePosition();
    }

    public void Dispose()
    {
        _s.PropertyChanged -= OnSettingChanged;
        SavePosition();
        if (_foregroundHook != 0) { UnhookWinEvent(_foregroundHook); _foregroundHook = 0; }
        _window?.Close();
        _window = null;
        if (_fpsAcquired) { _fpsAcquired = false; _app.GameFps.Release(); }
    }
}
