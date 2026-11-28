using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cadence.Input;
using Cadence.Services;
using Cadence.Core;

namespace Cadence.Controls;

/// <summary>
/// Shortcut recorder. Click it, then press a key combination (or a side/middle mouse button when
/// allowed). Esc cancels, Backspace/Delete clears. Recording goes through the global hook so
/// system keys (F10, Alt combos, mouse buttons) are captured reliably and swallowed meanwhile.
/// </summary>
public sealed class HotkeyBox : Button
{
    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(Hotkey), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(Hotkey.None, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).Refresh()));

    public static readonly DependencyProperty AllowMouseProperty = DependencyProperty.Register(nameof(AllowMouse), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(true));
    public static readonly DependencyProperty AllowModifiersProperty = DependencyProperty.Register(nameof(AllowModifiers), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(true));
    public static readonly DependencyProperty AllowEmptyProperty = DependencyProperty.Register(nameof(AllowEmpty), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(true));

    private static readonly DependencyPropertyKey IsRecordingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsRecording), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(false));
    public static readonly DependencyProperty IsRecordingProperty = IsRecordingKey.DependencyProperty;

    private static HotkeyBox? _active;

    static HotkeyBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HotkeyBox), new FrameworkPropertyMetadata(typeof(HotkeyBox)));
    }

    public HotkeyBox()
    {
        Refresh();
        Unloaded += (_, _) => StopRecording(null);
        LostKeyboardFocus += (_, _) => StopRecording(null);
    }

    public Hotkey Hotkey { get => (Hotkey)GetValue(HotkeyProperty); set => SetValue(HotkeyProperty, value); }
    public bool AllowMouse { get => (bool)GetValue(AllowMouseProperty); set => SetValue(AllowMouseProperty, value); }
    public bool AllowModifiers { get => (bool)GetValue(AllowModifiersProperty); set => SetValue(AllowModifiersProperty, value); }
    public bool AllowEmpty { get => (bool)GetValue(AllowEmptyProperty); set => SetValue(AllowEmptyProperty, value); }
    public bool IsRecording => (bool)GetValue(IsRecordingProperty);

    protected override void OnClick()
    {
        base.OnClick();
        if (IsRecording) { StopRecording(null); return; }
        _active?.StopRecording(null);
        _active = this;
        SetValue(IsRecordingKey, true);
        Content = Loc.T("C.PressKey");
        Focus();
        var input = AppController.Current.Input;
        input.Captured += OnCaptured;
        input.BeginCapture(AllowMouse);
    }

    // Keyboard navigation inside the window must not trigger while recording.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (IsRecording) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    private void OnCaptured(Hotkey? result)
    {
        // Hook thread → UI thread.
        Dispatcher.BeginInvoke(() => StopRecording(result));
    }

    private void StopRecording(Hotkey? result)
    {
        if (!IsRecording) return;
        var input = AppController.Current.Input;
        input.Captured -= OnCaptured;
        input.CancelCapture();
        SetValue(IsRecordingKey, false);
        if (_active == this) _active = null;

        if (result is { } key)
        {
            if (key.IsEmpty && !AllowEmpty) { Refresh(); return; }
            if (!AllowModifiers) key = key with { Modifiers = HotkeyModifiers.None };
            SetCurrentValue(HotkeyProperty, key);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (!IsRecording) Content = Hotkey.ToString();
    }
}
