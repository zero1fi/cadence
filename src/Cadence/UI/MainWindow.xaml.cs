using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Cadence.Core;
using Cadence.Services;
using Cadence.Shell;
using Cadence.UI.Pages;
using static Cadence.Native.NativeMethods;

namespace Cadence.UI;

public partial class MainWindow : Window
{
    private readonly AppController _app;
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private string _currentPage = string.Empty;
    private Action? _dialogAction;


    public MainWindow(AppController app)
    {
        _app = app;
        DataContext = app;
        InitializeComponent();
        RestoreWindowBounds();

        IsVisibleChanged += (_, _) => UpdateVisibility();
        NavStrip.SizeChanged += (_, _) => MoveNavHighlight(animate: false);
        Loc.Changed += UpdatePageTitle;
        StateChanged += OnStateChanged;

        string page = _app.Settings.Window.Page;
        (page switch
        {
            "Performance" => NavPerformance,
            "Hud" => NavHud,
            "Settings" => NavSettings,
            _ => NavDashboard,
        }).IsChecked = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        // DWM paints its own min/max/close in the extended glass frame whenever the window has a
        // system menu; with a see-through title area they appeared next to ours (notably after
        // moving to a monitor with another DPI). Without WS_SYSMENU DWM draws none.
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)((long)GetWindowLongPtr(hwnd, GWL_STYLE) & ~WS_SYSMENU));
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        WindowEffects.UseDarkFrame(hwnd);
        if (WindowEffects.TryApplyAcrylic(hwnd))
        {
            // Let the backdrop show through the WPF surface.
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        }
        else
        {
            Tint.Background = (Brush)FindResource("Window.Solid");
        }
    }

    private static unsafe nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Keep WS_SYSMENU off when WPF rewrites the style (state, DPI and chrome changes).
        if (msg == WM_STYLECHANGING && (int)wParam == GWL_STYLE)
        {
            var style = (STYLESTRUCT*)lParam;
            style->styleNew &= ~(uint)WS_SYSMENU;
        }
        return 0;
    }

    // ───────────────────────────── Navigation ─────────────────────────────

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        MoveNavHighlight(animate: IsLoaded);
        string key = sender == NavPerformance ? "Performance" : sender == NavHud ? "Hud" : sender == NavSettings ? "Settings" : "Dashboard";
        ShowPage(key);
    }

    private void ShowPage(string key)
    {
        if (key == _currentPage) return;
        _currentPage = key;
        _app.Settings.Window.Page = key;

        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "Performance" => new PerformancePage(),
                "Hud" => new HudPage(),
                "Settings" => new SettingsPage(this),
                _ => new DashboardPage(),
            };
            _pages[key] = page;
        }

        UpdatePageTitle();

        PageHost.Content = page;
        UpdateVisibility();

        // Subtle enter transition.
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        var slide = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        PageHost.BeginAnimation(OpacityProperty, fade);
        ((TranslateTransform)PageHost.RenderTransform).BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// <summary>Slides the shared gradient pill under the checked tab.</summary>
    private void MoveNavHighlight(bool animate)
    {
        RadioButton? target = null;
        foreach (var child in NavStrip.Children)
            if (child is RadioButton { IsChecked: true } rb) target = rb;
        if (target == null || target.ActualWidth == 0) return;

        double x = target.TranslatePoint(new Point(0, 0), NavStrip).X;
        double w = target.ActualWidth;
        var move = (TranslateTransform)NavHighlight.RenderTransform;
        NavHighlight.Height = target.ActualHeight;
        if (!animate)
        {
            move.BeginAnimation(TranslateTransform.XProperty, null);
            NavHighlight.BeginAnimation(WidthProperty, null);
            move.X = x;
            NavHighlight.Width = w;
            return;
        }
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        var duration = TimeSpan.FromMilliseconds(420);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, duration) { EasingFunction = ease });
        NavHighlight.BeginAnimation(WidthProperty, new DoubleAnimation(w, duration) { EasingFunction = ease });
    }

    private void UpdatePageTitle()
    {
        PageTitle.Text = Loc.T($"C.Page.{_currentPage}");
        PageSubtitle.Text = Loc.T($"C.Page.{_currentPage}.Sub");
    }

    private void UpdateVisibility()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized;
        _app.MainWindowVisible = shown;
        _app.PerformanceVisible = shown && _currentPage == "Performance";
        SetAmbient(shown);
    }

    // ───────────────────────────── Ambient background ─────────────────────────────

    private Storyboard? _ambient;

    /// <summary>
    /// Slow drift of the colour blobs. Runs at a capped 30 fps and only while the window is on
    /// screen; when hidden or minimized the storyboard is paused so WPF stops rendering entirely.
    /// </summary>
    private void SetAmbient(bool run)
    {
        if (_ambient == null)
        {
            if (!run) return;
            _ambient = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
            Timeline.SetDesiredFrameRate(_ambient, 30);
            AddDrift(BlobA, -140, 90, 23);
            AddDrift(BlobB, 160, -80, 29);
            AddDrift(BlobC, 120, 110, 19);
            AddDrift(BlobD, -180, -120, 31);
            _ambient.Begin(this, isControllable: true);
            return;
        }
        if (run) _ambient.Resume(this); else _ambient.Pause(this);
    }

    private void AddDrift(FrameworkElement blob, double dx, double dy, double seconds)
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var duration = TimeSpan.FromSeconds(seconds);
        foreach (var (prop, to) in new[] { ("X", dx), ("Y", dy) })
        {
            var anim = new DoubleAnimation(0, to, duration) { EasingFunction = ease };
            Storyboard.SetTarget(anim, blob);
            Storyboard.SetTargetProperty(anim, new PropertyPath($"(UIElement.RenderTransform).(TranslateTransform.{prop})"));
            _ambient!.Children.Add(anim);
        }
        var breathe = new DoubleAnimation(blob.Opacity * 0.65, blob.Opacity, TimeSpan.FromSeconds(seconds * 0.55)) { EasingFunction = ease, AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(breathe, blob);
        Storyboard.SetTargetProperty(breathe, new PropertyPath(OpacityProperty));
        _ambient!.Children.Add(breathe);
    }

    // ───────────────────────────── Window chrome ─────────────────────────────

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // WindowChrome lets a maximized window overhang the screen by the frame size; compensate.
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        if (WindowState == WindowState.Minimized && _app.Settings.General.MinimizeToTray)
        {
            Hide();
            WindowState = WindowState.Normal;
        }
        UpdateVisibility();
    }

    private void RestoreWindowBounds()
    {
        var w = _app.Settings.Window;
        Width = Math.Max(MinWidth, w.Width);
        Height = Math.Max(MinHeight, w.Height);
        if (!double.IsNaN(w.Left) && !double.IsNaN(w.Top))
        {
            // Only restore if the title bar would be reachable on the current virtual desktop.
            var rect = new Rect(w.Left, w.Top, Width, 60);
            var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (desktop.IntersectsWith(rect))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = w.Left;
                Top = w.Top;
            }
        }
    }

    public void PersistBounds()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty || bounds.Width < MinWidth) return;
        var w = _app.Settings.Window;
        w.Left = bounds.Left;
        w.Top = bounds.Top;
        w.Width = bounds.Width;
        w.Height = bounds.Height;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        PersistBounds();
        base.OnClosing(e);
    }

    // ───────────────────────────── Toasts ─────────────────────────────

    public void ShowToast(string title, string message, ToastKind kind)
    {
        string glyph = kind switch { ToastKind.Success => "", ToastKind.Warning => "", _ => "" };
        Brush accent = (Brush)FindResource(kind switch { ToastKind.Success => "Positive", ToastKind.Warning => "Warning", _ => "Accent" });

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Font.Icons"),
            FontSize = 15,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = (Brush)FindResource("Text.Primary") });
        if (!string.IsNullOrEmpty(message))
            text.Children.Add(new TextBlock { Text = message, FontSize = 12, Foreground = (Brush)FindResource("Text.Secondary"), Margin = new Thickness(0, 1, 0, 0), MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(text);

        var toast = new Border
        {
            Background = (Brush)FindResource("Popup.Background"),
            BorderBrush = (Brush)FindResource("Stroke.2"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 20, 12),
            Margin = new Thickness(0, 8, 0, 0),
            Child = content,
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 12),
        };

        // Keep at most three toasts visible.
        while (ToastHost.Children.Count >= 3) ToastHost.Children.RemoveAt(0);
        ToastHost.Children.Add(toast);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
            fadeOut.Completed += (_, _) => ToastHost.Children.Remove(toast);
            toast.BeginAnimation(OpacityProperty, fadeOut);
        };
        timer.Start();
    }

    // ───────────────────────────── Confirm dialog ─────────────────────────────

    public void Confirm(string title, string message, string confirmText, Action onConfirm)
    {
        DialogTitle.Text = title;
        DialogMessage.Text = message;
        DialogConfirm.Content = confirmText;
        _dialogAction = onConfirm;
        DialogLayer.Opacity = 0;
        DialogLayer.Visibility = Visibility.Visible;
        DialogLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        DialogConfirm.Focus();
    }

    private void CloseDialog()
    {
        _dialogAction = null;
        DialogLayer.Visibility = Visibility.Collapsed;
    }

    private void OnDialogCancel(object sender, RoutedEventArgs e) => CloseDialog();

    private void OnDialogConfirm(object sender, RoutedEventArgs e)
    {
        var action = _dialogAction;
        CloseDialog();
        action?.Invoke();
    }
}
