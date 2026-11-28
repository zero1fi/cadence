using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Cadence.Core;
using Cadence.Services;
using Cadence.Settings;

namespace Cadence.UI.Pages;

public partial class HudPage : UserControl
{
    private AppController? _app;

    public HudPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _app = DataContext as AppController;
            if (_app == null) return;
            _app.Settings.Hud.PropertyChanged += OnHudChanged;
            _app.Hud.PropertyChanged += OnControllerChanged;
            _app.Settings.General.PropertyChanged += OnGeneralChanged;
            Loc.Changed += UpdateEditState;
            _app.Hud.RefreshMonitors();
            ApplyPreviewSize();
            UpdateEditState();
        };
        Unloaded += (_, _) =>
        {
            if (_app == null) return;
            _app.Settings.Hud.PropertyChanged -= OnHudChanged;
            _app.Hud.PropertyChanged -= OnControllerChanged;
            _app.Settings.General.PropertyChanged -= OnGeneralChanged;
            Loc.Changed -= UpdateEditState;
        };
    }

    private void OnHudChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HudSettings.Width) or nameof(HudSettings.Height) or nameof(HudSettings.AutoHeight))
            ApplyPreviewSize();
        if (e.PropertyName is nameof(HudSettings.Enabled))
            UpdateEditState();
    }

    private void OnControllerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HudController.EditMode) or nameof(HudController.IsShown)) UpdateEditState();
    }

    private void OnGeneralChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GeneralSettings.EditHud)) UpdateEditState();
    }

    /// <summary>The preview is the real HUD view at its real size (scaled down only if it can't fit).</summary>
    private void ApplyPreviewSize()
    {
        if (_app == null) return;
        var s = _app.Settings.Hud;
        Preview.Width = s.Width;
        Preview.Height = s.AutoHeight ? double.NaN : s.Height;
    }

    private void UpdateEditState()
    {
        if (_app == null) return;
        bool editing = _app.Hud.EditMode;
        EditLabel.Text = Loc.T(editing ? "C.HudPage.Done" : "C.HudPage.Move");
        EditButton.Style = (Style)FindResource(editing ? "Button.Accent" : "Button.Base");
        string shortcut = _app.Settings.General.EditHud.IsEmpty ? Loc.T("C.HudPage.HintButton") : _app.Settings.General.EditHud.ToString();
        EditHint.Text = editing
            ? Loc.T("C.HudPage.Dragging")
            : Loc.F("C.HudPage.Hint", shortcut);
    }

    private void OnAnchor(object sender, RoutedEventArgs e)
    {
        if (_app == null || sender is not FrameworkElement { Tag: string tag }) return;
        if (!_app.Settings.Hud.Enabled) _app.Settings.Hud.Enabled = true;
        if (Enum.TryParse(tag, out HudAnchor anchor))
            Dispatcher.BeginInvoke(() => _app.Hud.Snap(anchor), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>One-click looks: accent, second colour, text, panel tint, border and glow.</summary>
    private void OnTheme(object sender, RoutedEventArgs e)
    {
        if (_app == null || sender is not FrameworkElement { Tag: string name }) return;
        var (accent, second, text, panel, border, glow) = name switch
        {
            "Neon" => ("#22D3EE", "#FF2BD6", "#FFFFFF", "#07060F", HudBorder.Animated, 0.9),
            "Sakura" => ("#FF8FB8", "#FFC6E0", "#FFF4F8", "#1A0E14", HudBorder.Accent, 0.6),
            "Ocean" => ("#38BDF8", "#34D399", "#EFFBFF", "#071722", HudBorder.Subtle, 0.55),
            "Sunset" => ("#FB923C", "#F43F5E", "#FFF7ED", "#1A0D0A", HudBorder.Accent, 0.65),
            "Mono" => ("#E5E7EB", "#9CA3AF", "#F9FAFB", "#0A0A0A", HudBorder.Subtle, 0.2),
            _ => ("#7C8CFF", "#B07CFF", "#F3F5FA", "#0C0E15", HudBorder.Subtle, 0.5),
        };
        var s = _app.Settings.Hud;
        s.AccentColor = accent;
        s.SecondaryColor = second;
        s.Gradient = true;
        s.TextColor = text;
        s.BackgroundColor = panel;
        s.Border = border;
        s.GlowStrength = glow;
    }

    private void OnResetPosition(object sender, RoutedEventArgs e)
    {
        if (_app == null) return;
        if (!_app.Settings.Hud.Enabled) _app.Settings.Hud.Enabled = true;
        Dispatcher.BeginInvoke(() => _app.Hud.ResetPosition(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
