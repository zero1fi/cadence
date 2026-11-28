using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Cadence.Core;

namespace Cadence.Controls;

/// <summary>HSV colour picker with presets and hex entry. Bound value is a "#RRGGBB" string.</summary>
public partial class ColorPicker : UserControl
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(string), typeof(ColorPicker),
        new FrameworkPropertyMetadata("#7C8CFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorPicker)d).OnExternalChange()));

    private static readonly string[] PresetColors =
    {
        "#7C8CFF", "#A77BFF", "#FF5D8F", "#FF6B5A", "#FFB547", "#3DDC97", "#22D3EE", "#F3F5FA",
        "#4F7BFF", "#C084FC", "#F43F5E", "#FB923C", "#FACC15", "#10B981", "#38BDF8", "#94A3B8",
    };

    private double _h, _s, _v;
    private bool _internal;

    public ColorPicker()
    {
        InitializeComponent();
        Presets.ItemsSource = PresetColors;
        Loaded += (_, _) => { OnExternalChange(); };
        Popup.Opened += (_, _) => { UpdateThumbs(); HexBox.Text = Color; };
    }

    public string Color { get => (string)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private void OnExternalChange()
    {
        var c = ColorUtil.Parse(Color, Colors.White);
        if (!_internal) (_h, _s, _v) = ColorUtil.ToHsv(c);
        SwatchBrush.Color = c;
        HexLabel.Text = ColorUtil.ToHex(c);
        if (!HexBox.IsKeyboardFocusWithin) HexBox.Text = ColorUtil.ToHex(c);
        HueBrush.Color = ColorUtil.FromHsv(_h, 1, 1);
        UpdateThumbs();
    }

    private void Commit()
    {
        _internal = true;
        SetCurrentValue(ColorProperty, ColorUtil.ToHex(ColorUtil.FromHsv(_h, _s, _v)));
        _internal = false;
        HueBrush.Color = ColorUtil.FromHsv(_h, 1, 1);
        UpdateThumbs();
    }

    private void UpdateThumbs()
    {
        double w = SvArea.ActualWidth, h = SvArea.ActualHeight;
        if (w > 0)
        {
            Canvas.SetLeft(SvThumb, _s * w - SvThumb.Width / 2);
            Canvas.SetTop(SvThumb, (1 - _v) * h - SvThumb.Height / 2);
        }
        double hw = HueArea.ActualWidth;
        if (hw > 0) Canvas.SetLeft(HueThumb, _h / 360.0 * hw - HueThumb.Width / 2);
    }

    // ── Saturation/value plane ──
    private void OnSvDown(object sender, MouseButtonEventArgs e) { SvArea.CaptureMouse(); PickSv(e.GetPosition(SvArea)); }
    private void OnSvMove(object sender, MouseEventArgs e) { if (SvArea.IsMouseCaptured) PickSv(e.GetPosition(SvArea)); }
    private void OnSvUp(object sender, MouseButtonEventArgs e) => SvArea.ReleaseMouseCapture();

    private void PickSv(Point p)
    {
        _s = Math.Clamp(p.X / SvArea.ActualWidth, 0, 1);
        _v = Math.Clamp(1 - p.Y / SvArea.ActualHeight, 0, 1);
        Commit();
    }

    // ── Hue strip ──
    private void OnHueDown(object sender, MouseButtonEventArgs e) { HueArea.CaptureMouse(); PickHue(e.GetPosition(HueArea)); }
    private void OnHueMove(object sender, MouseEventArgs e) { if (HueArea.IsMouseCaptured) PickHue(e.GetPosition(HueArea)); }
    private void OnHueUp(object sender, MouseButtonEventArgs e) => HueArea.ReleaseMouseCapture();

    private void PickHue(Point p)
    {
        _h = Math.Clamp(p.X / HueArea.ActualWidth, 0, 0.9999) * 360;
        if (_s < 0.05 && _v > 0.9) { _s = 0.6; } // picking a hue on white should show colour
        Commit();
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hex })
        {
            SetCurrentValue(ColorProperty, hex);
            Toggle.IsChecked = false;
        }
    }

    private void OnHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyHex(); e.Handled = true; }
    }

    private void OnHexLostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyHex();

    private void ApplyHex()
    {
        if (ColorUtil.TryParse(HexBox.Text, out var c)) SetCurrentValue(ColorProperty, ColorUtil.ToHex(c));
        else HexBox.Text = Color;
    }
}
