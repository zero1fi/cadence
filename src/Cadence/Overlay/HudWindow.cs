using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Cadence.Services;
using Cadence.Settings;
using Cadence.Shell;
using static Cadence.Native.NativeMethods;
using Cadence.Core;

namespace Cadence.Overlay;

/// <summary>
/// The floating in-game overlay. A per-pixel transparent, topmost tool window that never takes
/// focus (WS_EX_NOACTIVATE), so the game keeps keyboard and mouse focus even while the HUD is
/// being dragged. Click-through is implemented with WS_EX_TRANSPARENT.
/// </summary>
public sealed class HudWindow : Window
{
    private readonly HudSettings _s;
    private readonly HudView _view;
    private readonly Grid _editLayer;
    private readonly Rectangle _editOutline;
    private readonly Thumb _resizeGrip;
    private nint _hwnd;
    private bool _interactive;
    private BlurBackdrop? _backdrop;

    public event Action? SourceReady;
    public event Action? MoveFinished;
    public event Action? DisplaysChanged;

    public HudWindow(AppController app)
    {
        _s = app.Settings.Hud;

        Title = "Cadence HUD";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000; // placed precisely once the HWND exists
        Top = -32000;

        _view = new HudView { DataContext = app };

        _editOutline = new Rectangle
        {
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false,
        };
        _resizeGrip = new Thumb
        {
            Width = 18,
            Height = 18,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Template = CreateGripTemplate(),
        };
        _resizeGrip.DragDelta += OnResizeDrag;
        _resizeGrip.DragCompleted += (_, _) => MoveFinished?.Invoke();

        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0),
            Padding = new Thickness(6, 1, 6, 2),
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = Loc.T("C.Hud.Edit"),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
            },
        };

        _editLayer = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        _editLayer.Children.Add(_editOutline);
        _editLayer.Children.Add(badge);
        _editLayer.Children.Add(_resizeGrip);
        _editLayer.Tag = badge;

        var root = new Grid();
        root.Children.Add(_view);
        root.Children.Add(_editLayer);
        Content = root;

        _s.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(HudSettings.Width) or nameof(HudSettings.Height) or nameof(HudSettings.AutoHeight))
                ApplySize();
            else if (e.PropertyName is nameof(HudSettings.Blur) or nameof(HudSettings.CornerRadius))
                ApplyBlur();
            else if (e.PropertyName is nameof(HudSettings.AccentColor))
                ApplyEditColors();
        };
        ApplySize();
        ApplyEditColors();

        MouseLeftButtonDown += OnMouseDown;
        SizeChanged += (_, _) => ApplyBlur();
    }

    public nint Handle => _hwnd;
    public bool HasHandle => _hwnd != 0;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (nint)ex);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        WindowEffects.SetCornerPreference(_hwnd, DWMWCP_DONOTROUND);
        WindowEffects.HideBorder(_hwnd);
        IsVisibleChanged += (_, _) => ApplyBlur();
        ApplyBlur();
        SourceReady?.Invoke();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return MA_NOACTIVATE;
            case WM_EXITSIZEMOVE:
                MoveFinished?.Invoke();
                break;
            case WM_DISPLAYCHANGE:
                Dispatcher.BeginInvoke(() => DisplaysChanged?.Invoke());
                break;
            case WM_DPICHANGED:
                Dispatcher.BeginInvoke(ApplyBlur);
                break;
            case WM_WINDOWPOSCHANGED:
                ApplyBlur();
                break;
        }
        return 0;
    }

    // ───────────────────────────── Interaction ─────────────────────────────

    public void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        if (_hwnd == 0) return;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        ex = interactive ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT | WS_EX_LAYERED;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (nint)ex);
        Cursor = interactive ? Cursors.SizeAll : null;
    }

    public void SetEditMode(bool editing)
    {
        _editLayer.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        _resizeGrip.Cursor = _s.AutoHeight ? Cursors.SizeWE : Cursors.SizeNWSE;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_interactive || e.OriginalSource is Thumb) return;
        try
        {
            DragMove(); // modal move loop; WM_EXITSIZEMOVE persists the result
        }
        catch (InvalidOperationException)
        {
            // Button released before the move loop started.
        }
    }

    private void OnResizeDrag(object sender, DragDeltaEventArgs e)
    {
        _s.Width = _s.Width + e.HorizontalChange;
        if (!_s.AutoHeight) _s.Height = _s.Height + e.VerticalChange;
    }

    // ───────────────────────────── Placement ─────────────────────────────

    public void SetPhysicalPosition(int x, int y)
    {
        if (_hwnd == 0) return;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public void GetPhysicalRect(out RECT rect)
    {
        if (_hwnd == 0 || !GetWindowRect(_hwnd, out rect)) rect = default;
    }

    public void EnsureTopmost()
    {
        if (_hwnd != 0)
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    private void ApplySize()
    {
        Width = _s.Width;
        if (_s.AutoHeight)
        {
            SizeToContent = SizeToContent.Height;
            ClearValue(HeightProperty);
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            Height = _s.Height;
        }
        _resizeGrip.Cursor = _s.AutoHeight ? Cursors.SizeWE : Cursors.SizeNWSE;
    }

    private void ApplyEditColors()
    {
        var accent = Core.ColorUtil.Parse(_s.AccentColor, Color.FromRgb(0x7C, 0x8C, 0xFF));
        var brush = new SolidColorBrush(accent);
        brush.Freeze();
        _editOutline.Stroke = brush;
        if (_editLayer.Tag is Border badge) badge.Background = brush;
        _editOutline.RadiusX = _editOutline.RadiusY = _s.CornerRadius;
    }

    /// <summary>
    /// Keeps the blur backdrop window exactly behind the HUD, clipped to the same corner radius.
    /// Called whenever the HUD moves, resizes, changes z-order or the relevant settings change.
    /// </summary>
    private void ApplyBlur()
    {
        _editOutline.RadiusX = _editOutline.RadiusY = _s.CornerRadius;
        if (_hwnd == 0) return;
        bool want = _s.Blur && IsVisible;
        if (want && _backdrop == null) _backdrop = new BlurBackdrop();
        if (_backdrop == null) return;
        GetWindowRect(_hwnd, out RECT r);
        double scale = GetDpiForWindow(_hwnd) / 96.0;
        _backdrop.Sync(_hwnd, r, (int)Math.Round(_s.CornerRadius * scale), scale, want);
    }

    protected override void OnClosed(EventArgs e)
    {
        _backdrop?.Dispose();
        _backdrop = null;
        base.OnClosed(e);
    }

    private static ControlTemplate CreateGripTemplate()
    {
        var template = new ControlTemplate(typeof(Thumb));
        var factory = new FrameworkElementFactory(typeof(Path));
        factory.SetValue(Path.DataProperty, Geometry.Parse("M 14,4 L 4,14 M 14,9 L 9,14"));
        factory.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
        factory.SetValue(Shape.StrokeThicknessProperty, 1.5);
        factory.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
        factory.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        grid.AppendChild(factory);
        template.VisualTree = grid;
        return template;
    }
}
