using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cadence.Controls;

/// <summary>
/// Numeric text box: commits on Enter / focus loss, clamps to [Minimum, Maximum], and supports
/// arrow keys and the mouse wheel (Shift = ×10). Invalid input reverts to the last good value.
/// </summary>
public sealed class NumberBox : TextBox
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(NumberBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((NumberBox)d).ShowValue()));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(NumberBox), new PropertyMetadata(0.0));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(NumberBox), new PropertyMetadata(100.0));
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(nameof(Step), typeof(double), typeof(NumberBox), new PropertyMetadata(1.0));
    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(nameof(Decimals), typeof(int), typeof(NumberBox), new PropertyMetadata(0, (d, _) => ((NumberBox)d).ShowValue()));
    public static readonly DependencyProperty SuffixProperty = DependencyProperty.Register(nameof(Suffix), typeof(string), typeof(NumberBox), new PropertyMetadata(string.Empty));

    static NumberBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(NumberBox), new FrameworkPropertyMetadata(typeof(NumberBox)));
    }

    public NumberBox()
    {
        ShowValue();
    }

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    public string Suffix { get => (string)GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }

    private void ShowValue()
    {
        if (IsKeyboardFocusWithin) return; // don't fight the user while typing
        Text = Math.Round(Value, Decimals).ToString("0." + new string('#', Math.Max(0, Decimals)), CultureInfo.InvariantCulture).TrimEnd('.');
    }

    private void Commit()
    {
        string raw = Text.Trim().Replace(',', '.');
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v))
            SetCurrentValue(ValueProperty, Math.Round(Math.Clamp(v, Minimum, Maximum), Decimals));
        // Re-read through the binding: the source may clamp/round further.
        Text = Math.Round(Value, Decimals).ToString("0." + new string('#', Math.Max(0, Decimals)), CultureInfo.InvariantCulture).TrimEnd('.');
    }

    private void Nudge(int direction, bool large)
    {
        double step = Step * (large ? 10 : 1);
        Commit();
        SetCurrentValue(ValueProperty, Math.Round(Math.Clamp(Value + direction * step, Minimum, Maximum), Decimals));
        Text = Math.Round(Value, Decimals).ToString("0." + new string('#', Math.Max(0, Decimals)), CultureInfo.InvariantCulture).TrimEnd('.');
        CaretIndex = Text.Length;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool large = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Enter:
                Commit();
                SelectAll();
                e.Handled = true;
                break;
            case Key.Escape:
                ShowValueForce();
                e.Handled = true;
                break;
            case Key.Up:
                Nudge(1, large);
                e.Handled = true;
                break;
            case Key.Down:
                Nudge(-1, large);
                e.Handled = true;
                break;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        foreach (char ch in e.Text)
            if (!char.IsDigit(ch) && ch != '.' && ch != ',' && ch != '-') { e.Handled = true; break; }
        base.OnPreviewTextInput(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!IsKeyboardFocusWithin) { base.OnMouseWheel(e); return; } // let the page scroll
        Nudge(e.Delta > 0 ? 1 : -1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        Dispatcher.BeginInvoke(SelectAll);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Commit();
    }

    private void ShowValueForce()
    {
        Text = Math.Round(Value, Decimals).ToString("0." + new string('#', Math.Max(0, Decimals)), CultureInfo.InvariantCulture).TrimEnd('.');
        SelectAll();
    }
}
