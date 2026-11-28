using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Cadence.Controls;
using Cadence.Core;
using Cadence.Services;
using Cadence.Settings;

namespace Cadence.Overlay;

/// <summary>
/// HUD content, shared by the overlay window and the live preview on the HUD page. Appearance is
/// pushed into local brushes when settings change (rather than per-frame converters), and all
/// subscriptions are tied to Loaded/Unloaded so closed overlays never leak.
/// </summary>
public partial class HudView : UserControl
{
    private AppController? _app;
    private HudSettings? _s;
    private bool _attached;

    public HudView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        Gauge.SizeChanged += (_, _) => UpdateGauge(animate: false);
    }

    private void Attach()
    {
        if (_attached || DataContext is not AppController app) return;
        _attached = true;
        _app = app;
        _s = app.Settings.Hud;
        _s.PropertyChanged += OnHudChanged;
        _app.PropertyChanged += OnAppChanged;
        _app.Live.PropertyChanged += OnLiveChanged;
        Loc.Changed += ApplyStatus;
        ApplyAppearance();
        ApplyImage();
        ApplyStatus();
        UpdateGauge(animate: false);
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        if (_s != null) _s.PropertyChanged -= OnHudChanged;
        if (_app != null)
        {
            _app.PropertyChanged -= OnAppChanged;
            _app.Live.PropertyChanged -= OnLiveChanged;
        }
        Loc.Changed -= ApplyStatus;
        StopPulse();
        StopBorderSpin();
    }

    private void OnHudChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HudSettings.AccentColor):
            case nameof(HudSettings.SecondaryColor):
            case nameof(HudSettings.Gradient):
            case nameof(HudSettings.TextColor):
            case nameof(HudSettings.BackgroundColor):
            case nameof(HudSettings.BackgroundOpacity):
            case nameof(HudSettings.Blur):
            case nameof(HudSettings.Border):
            case nameof(HudSettings.GlowStrength):
            case nameof(HudSettings.Font):
            case nameof(HudSettings.TextScale):
            case nameof(HudSettings.ColoredValues):
            case nameof(HudSettings.TextShadow):
                ApplyAppearance();
                break;
            case nameof(HudSettings.ImagePath):
            case nameof(HudSettings.ShowImage):
            case nameof(HudSettings.ImageSize):
            case nameof(HudSettings.ImagePlacement):
            case nameof(HudSettings.ImageAlignment):
                ApplyImage();
                break;
            case nameof(HudSettings.AnimationIntensity):
                ApplyAppearance(); // also (re)starts or stops the animated border
                break;
        }
    }

    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppController.StatusKind)) ApplyStatus();
    }

    private void OnLiveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LiveStats.Ratio)) UpdateGauge(animate: true);
    }

    // ───────────────────────────── Appearance ─────────────────────────────

    private void ApplyAppearance()
    {
        if (_s == null) return;
        Color accent = ColorUtil.Parse(_s.AccentColor, Color.FromRgb(0x7C, 0x8C, 0xFF));
        Color second = _s.Gradient ? ColorUtil.Parse(_s.SecondaryColor, Shift(accent)) : accent;
        Color text = ColorUtil.Parse(_s.TextColor, Color.FromRgb(0xF3, 0xF5, 0xFA));
        Color panel = ColorUtil.Parse(_s.BackgroundColor, Color.FromRgb(0x0C, 0x0E, 0x15));

        Panel.Background = Frozen(new SolidColorBrush(ColorUtil.WithAlpha(panel, _s.BackgroundOpacity)));

        Resources["Hud.Text"] = Frozen(new SolidColorBrush(text));
        Resources["Hud.TextDim"] = Frozen(new SolidColorBrush(ColorUtil.WithAlpha(text, 0.55)));
        Resources["Hud.Track"] = Frozen(new SolidColorBrush(ColorUtil.WithAlpha(text, 0.12)));
        Resources["Hud.Accent"] = Frozen(new LinearGradientBrush(accent, second, 0));
        Resources["Hud.Value"] = _s.ColoredValues
            ? Frozen(new LinearGradientBrush(Blend(accent, text, 0.25), Blend(second, text, 0.25), 0))
            : Resources["Hud.Text"];

        // Typography
        (string valueFont, string labelFont) = _s.Font switch
        {
            HudFont.Gaming => ("Bahnschrift SemiBold, Bahnschrift, Segoe UI", "Bahnschrift, Segoe UI"),
            HudFont.Mono => ("Cascadia Mono SemiBold, Cascadia Mono, Consolas", "Cascadia Mono, Consolas"),
            HudFont.Classic => ("Segoe UI", "Segoe UI"),
            _ => ("Segoe UI Variable Display, Segoe UI", "Segoe UI Variable Small, Segoe UI"),
        };
        Resources["Hud.Font"] = new FontFamily(valueFont);
        Resources["Hud.LabelFont"] = new FontFamily(labelFont);
        double k = _s.TextScale;
        Resources["Hud.ValueSize"] = 21 * k;
        Resources["Hud.ValueSizeCompact"] = 14 * k;
        Resources["Hud.LabelSize"] = 10 * Math.Sqrt(k);
        Resources["Hud.LabelSizeCompact"] = 9.5 * Math.Sqrt(k);
        Stack.Effect = _s.TextShadow ? new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.75 } : null;

        ApplyBorder(accent, second);
        GlowStop.Color = ColorUtil.WithAlpha(accent, 0.38);
        EdgeStop.Color = ColorUtil.WithAlpha(accent, 0.85 * Math.Min(1, _s.GlowStrength * 2));
        ApplyStatus();
    }

    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // ───────────────────────────── Border ─────────────────────────────

    private RotateTransform? _borderSpin;

    private void ApplyBorder(Color accent, Color second)
    {
        StopBorderSpin();
        Panel.BorderThickness = new Thickness(_s!.Border == HudBorder.None ? 0 : _s.Border == HudBorder.Subtle ? 1 : 1.5);
        switch (_s.Border)
        {
            case HudBorder.None:
                Panel.BorderBrush = null;
                break;
            case HudBorder.Accent:
                Panel.BorderBrush = Frozen(new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(ColorUtil.WithAlpha(accent, 0.95), 0),
                        new(ColorUtil.WithAlpha(Blend(accent, second, 0.5), 0.35), 0.5),
                        new(ColorUtil.WithAlpha(second, 0.9), 1),
                    }, new Point(0, 0), new Point(1, 1)));
                break;
            case HudBorder.Animated:
                // A bright arc that travels around the edge. Runs at 30 fps and only while shown.
                var brush = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(ColorUtil.WithAlpha(accent, 1), 0),
                        new(ColorUtil.WithAlpha(accent, 0.08), 0.42),
                        new(ColorUtil.WithAlpha(second, 0.08), 0.58),
                        new(ColorUtil.WithAlpha(second, 1), 1),
                    }, new Point(0, 0), new Point(1, 1));
                _borderSpin = new RotateTransform(0, 0.5, 0.5);
                brush.RelativeTransform = _borderSpin;
                Panel.BorderBrush = brush;
                if (_s.AnimationIntensity > 0)
                {
                    var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(6 - 3 * _s.AnimationIntensity)) { RepeatBehavior = RepeatBehavior.Forever };
                    Timeline.SetDesiredFrameRate(spin, 30);
                    _borderSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
                }
                break;
            default:
                Panel.BorderBrush = Frozen(new LinearGradientBrush(
                    new GradientStopCollection { new(Color.FromArgb(0x40, 255, 255, 255), 0), new(Color.FromArgb(0x0D, 255, 255, 255), 1) },
                    new Point(0, 0), new Point(0.3, 1)));
                break;
        }
    }

    private void StopBorderSpin()
    {
        _borderSpin?.BeginAnimation(RotateTransform.AngleProperty, null);
        _borderSpin = null;
    }

    private static Color Shift(Color c)
    {
        var (h, s, v) = ColorUtil.ToHsv(c);
        return ColorUtil.FromHsv(h + 28, Math.Min(1, s * 1.05), v);
    }

    private void ApplyImage()
    {
        if (_s == null) return;
        bool show = _s.ShowImage && !string.IsNullOrEmpty(_s.ImagePath);
        AnimatedImage active = _s.ImagePlacement == HudImagePlacement.Top ? ImageTop : ImageBottom;
        AnimatedImage inactive = active == ImageTop ? ImageBottom : ImageTop;

        inactive.Path = null;
        inactive.Visibility = Visibility.Collapsed;

        active.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        active.Path = show ? _s.ImagePath : null;
        active.DisplaySize = _s.ImageSize;
        active.MaxWidth = _s.ImageSize;
        active.MaxHeight = _s.ImageSize;
        active.HorizontalAlignment = _s.ImageAlignment switch
        {
            HudAlignment.Left => HorizontalAlignment.Left,
            HudAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };
    }

    // ───────────────────────────── Status ─────────────────────────────

    private void ApplyStatus()
    {
        if (_app == null || _s == null) return;
        Color accent = ColorUtil.Parse(_s.AccentColor, Color.FromRgb(0x7C, 0x8C, 0xFF));
        Color text = ColorUtil.Parse(_s.TextColor, Colors.White);

        (string label, Color dot) = _app.StatusKind switch
        {
            StatusKind.Clicking => (Loc.T("C.Hud.Active"), accent),
            StatusKind.Paused => (Loc.T("C.Hud.Paused"), Color.FromRgb(0xFF, 0xB5, 0x47)),
            StatusKind.Disarmed => (Loc.T("C.Hud.Off"), Color.FromRgb(0xFF, 0x5D, 0x6C)),
            _ => (Loc.T("C.Hud.Ready"), ColorUtil.WithAlpha(text, 0.55)),
        };
        StatusText.Text = $"{label}  ·  {_app.ActiveProfile.Name.ToUpperInvariant()}";
        Dot.Fill = Frozen(new SolidColorBrush(dot));

        double intensity = _s.AnimationIntensity;
        bool clicking = _app.StatusKind == StatusKind.Clicking;
        if (clicking && intensity > 0) StartPulse(intensity); else StopPulse();

        // The accent light brightens while clicking.
        double strength = _s.GlowStrength;
        double glow = clicking && strength > 0 ? Math.Min(1, strength + 0.4 * Math.Max(intensity, 0.4)) : strength;
        if (intensity > 0)
            Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(glow, TimeSpan.FromMilliseconds(220 + 400 * intensity)));
        else
        {
            Glow.BeginAnimation(OpacityProperty, null);
            Glow.Opacity = glow;
        }
    }

    private void StartPulse(double intensity)
    {
        var duration = TimeSpan.FromMilliseconds(1400);
        var grow = new DoubleAnimation(0.8, 1.6 + intensity, duration) { RepeatBehavior = RepeatBehavior.Forever };
        var fade = new DoubleAnimation(0.5 * intensity + 0.15, 0, duration) { RepeatBehavior = RepeatBehavior.Forever };
        var scale = (ScaleTransform)DotHalo.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        DotHalo.BeginAnimation(OpacityProperty, fade);
    }

    private void StopPulse()
    {
        var scale = (ScaleTransform)DotHalo.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        DotHalo.BeginAnimation(OpacityProperty, null);
        DotHalo.Opacity = 0;
    }

    private void UpdateGauge(bool animate)
    {
        if (_app == null || _s == null) return;
        double width = Math.Clamp(_app.Live.Ratio, 0, 1) * Gauge.ActualWidth;
        double ms = 380 * _s.AnimationIntensity;
        if (!animate || ms <= 0 || !IsVisible)
        {
            GaugeFill.BeginAnimation(WidthProperty, null);
            GaugeFill.Width = width;
            return;
        }
        GaugeFill.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        }, HandoffBehavior.SnapshotAndReplace);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
