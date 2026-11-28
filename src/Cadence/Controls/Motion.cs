using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Cadence.Controls;

/// <summary>
/// <c>c:Motion.Stagger="True"</c> on a Panel: every time the panel enters the visual tree its
/// children fade and rise in one after another. Animations are one-shot and release the
/// properties when finished, so nothing keeps rendering afterwards.
/// </summary>
public static class Motion
{
    public static readonly DependencyProperty StaggerProperty = DependencyProperty.RegisterAttached(
        "Stagger", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnStaggerChanged));

    public static bool GetStagger(DependencyObject d) => (bool)d.GetValue(StaggerProperty);
    public static void SetStagger(DependencyObject d, bool value) => d.SetValue(StaggerProperty, value);

    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };

    private static void OnStaggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel) return;
        panel.Loaded -= OnLoaded;
        if (e.NewValue is true) panel.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var panel = (Panel)sender;
        int index = 0;
        foreach (UIElement child in panel.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            Play(child, TimeSpan.FromMilliseconds(Math.Min(index++, 10) * 45));
        }
    }

    /// <summary>Fade + rise for one element after <paramref name="delay"/>.</summary>
    public static void Play(UIElement element, TimeSpan delay)
    {
        // Reuse the element's TranslateTransform (cards hover-animate the same one) or give it one.
        // Style-supplied transforms are frozen, so take a local, animatable copy.
        TranslateTransform? offset = element.RenderTransform switch
        {
            TranslateTransform t when !t.IsFrozen => t,
            TranslateTransform t => t.Clone(),
            null => new TranslateTransform(),
            var other when other == Transform.Identity => new TranslateTransform(),
            _ => null, // some other transform we must not disturb: fade only
        };
        if (offset != null && !ReferenceEquals(offset, element.RenderTransform)) element.RenderTransform = offset;

        double baseOpacity = (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
        double opacity = baseOpacity > 0 ? baseOpacity : 1;
        var fade = new DoubleAnimation(0, opacity, TimeSpan.FromMilliseconds(360)) { BeginTime = delay, EasingFunction = Ease };
        var rise = new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(460)) { BeginTime = delay, EasingFunction = Ease };
        // Hand the properties back once finished so no animation clock lingers.
        fade.Completed += (_, _) => { element.BeginAnimation(UIElement.OpacityProperty, null); element.Opacity = opacity; };
        element.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        if (offset == null) return;
        rise.Completed += (_, _) => { offset.BeginAnimation(TranslateTransform.YProperty, null); offset.Y = 0; };
        offset.BeginAnimation(TranslateTransform.YProperty, rise, HandoffBehavior.SnapshotAndReplace);
    }
}
