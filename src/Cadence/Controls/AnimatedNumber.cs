using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Cadence.Controls;

/// <summary>
/// TextBlock that eases between numeric values instead of jumping. With a zero
/// <see cref="Duration"/> it behaves like a plain formatted TextBlock (no animation cost at all).
/// </summary>
public sealed class AnimatedNumber : TextBlock
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(AnimatedNumber), new PropertyMetadata(0.0, OnValueChanged));

    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(
        nameof(Format), typeof(string), typeof(AnimatedNumber), new PropertyMetadata("0", (d, _) => ((AnimatedNumber)d).Render()));

    public static readonly DependencyProperty DurationProperty = DependencyProperty.Register(
        nameof(Duration), typeof(double), typeof(AnimatedNumber), new PropertyMetadata(260.0));

    private static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(
        "Current", typeof(double), typeof(AnimatedNumber), new PropertyMetadata(0.0, (d, _) => ((AnimatedNumber)d).Render()));

    private static readonly IEasingFunction Ease = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    public AnimatedNumber()
    {
        Render();
    }

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    /// <summary>Transition length in milliseconds. 0 disables animation.</summary>
    public double Duration { get => (double)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (AnimatedNumber)d;
        double target = (double)e.NewValue;
        if (double.IsNaN(target) || double.IsNaN((double)self.GetValue(CurrentProperty)) || self.Duration <= 0 || !self.IsVisible)
        {
            self.BeginAnimation(CurrentProperty, null);
            self.SetValue(CurrentProperty, target);
            return;
        }
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(self.Duration)) { EasingFunction = Ease };
        anim.Freeze();
        self.BeginAnimation(CurrentProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private void Render()
    {
        double v = (double)GetValue(CurrentProperty);
        string format = Format;
        // Integers ("N0"/"0") must not show intermediate fractions rounding up early.
        Text = double.IsNaN(v) ? "—" : v.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IEasingFunction Freeze(CubicEase e)
    {
        e.Freeze();
        return e;
    }
}
