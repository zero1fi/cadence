using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cadence.Overlay;

namespace Cadence.Controls;

/// <summary>
/// Image that plays animated GIFs. Frames are decoded once at display resolution; playback is a
/// single timer that only runs while the control is visible on screen.
/// </summary>
public sealed class AnimatedImage : Image
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(AnimatedImage), new PropertyMetadata(null, (d, _) => ((AnimatedImage)d).ScheduleReload()));

    public static readonly DependencyProperty DisplaySizeProperty = DependencyProperty.Register(
        nameof(DisplaySize), typeof(double), typeof(AnimatedImage), new PropertyMetadata(72.0, (d, _) => ((AnimatedImage)d).ScheduleReload()));

    private readonly DispatcherTimer _frameTimer = new(DispatcherPriority.Render);
    private readonly DispatcherTimer _reloadDebounce = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private AnimatedImageData? _data;
    private int _frame;
    private int _loadVersion;

    public AnimatedImage()
    {
        Stretch = System.Windows.Media.Stretch.Uniform;
        _frameTimer.Tick += OnFrame;
        _reloadDebounce.Tick += (_, _) => { _reloadDebounce.Stop(); Reload(); };
        IsVisibleChanged += (_, _) => UpdatePlayback();
        Loaded += (_, _) => { if (_data == null) Reload(); else UpdatePlayback(); };
        Unloaded += (_, _) => _frameTimer.Stop();
    }

    public string? Path
    {
        get => (string?)GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    /// <summary>Largest side in DIPs; frames are decoded at this size × monitor DPI.</summary>
    public double DisplaySize
    {
        get => (double)GetValue(DisplaySizeProperty);
        set => SetValue(DisplaySizeProperty, value);
    }

    public event Action<bool>? HasImageChanged;

    private void ScheduleReload()
    {
        // First load is immediate; resizes are debounced so slider drags don't re-decode every step.
        if (_data == null) Reload();
        else { _reloadDebounce.Stop(); _reloadDebounce.Start(); }
    }

    private async void Reload()
    {
        if (!IsLoaded) return;
        int version = ++_loadVersion;
        string? path = Path;
        if (string.IsNullOrEmpty(path))
        {
            SetData(null);
            return;
        }

        double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pixels = (int)Math.Ceiling(Math.Max(16, DisplaySize) * dpi);
        var data = await AnimatedImageLoader.LoadAsync(path, pixels);
        if (version != _loadVersion) return; // superseded
        SetData(data);
    }

    private void SetData(AnimatedImageData? data)
    {
        _frameTimer.Stop();
        _data = data;
        _frame = 0;
        Source = data?.Frames[0];
        HasImageChanged?.Invoke(data != null);
        UpdatePlayback();
    }

    private void UpdatePlayback()
    {
        if (_data is { IsAnimated: true } && IsVisible && IsLoaded)
        {
            _frameTimer.Interval = TimeSpan.FromMilliseconds(_data.DelaysMs[_frame]);
            _frameTimer.Start();
        }
        else
        {
            _frameTimer.Stop();
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_data == null) { _frameTimer.Stop(); return; }
        _frame = (_frame + 1) % _data.Frames.Length;
        Source = _data.Frames[_frame];
        _frameTimer.Interval = TimeSpan.FromMilliseconds(_data.DelaysMs[_frame]);
    }
}
