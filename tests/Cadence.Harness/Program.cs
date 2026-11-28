using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cadence.Engine;
using Cadence.Overlay;
using Cadence.Services;
using Cadence.Stats;
using Cadence.UI;

namespace Cadence.Harness;

/// <summary>
/// Developer checks that never touch the user's input or focus:
///   timing  — scheduler accuracy (same waiter + absolute timeline as the engine, without SendInput)
///   stats   — live-CPS estimator against synthetic click streams
///   gif     — GIF decode (frames, delays, disposal)
///   snap    — renders every page and the HUD off-screen to PNG
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "all";
        string outDir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "cadence-harness");
        Directory.CreateDirectory(outDir);
        int failures = 0;
        if (mode is "timing" or "all") failures += Timing();
        if (mode is "stats" or "all") failures += StatsCheck();
        if (mode is "gif" or "all") failures += GifCheck(outDir);
        if (mode is "snap" or "all") failures += Snapshots(outDir);
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
        return failures;
    }

    private static int Check(bool ok, string what)
    {
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {what}");
        return ok ? 0 : 1;
    }

    // ───────────────────────────── Timing ─────────────────────────────

    private static int Timing()
    {
        Console.WriteLine("Timing accuracy (high-resolution waitable timer, absolute schedule):");
        int failures = 0;
        using var waiter = new PrecisionWaiter();
        using var wake = new AutoResetEvent(false);
        failures += Check(waiter.IsHighResolution, "high-resolution timer available");
        // Same scheduling as the real click thread (MMCSS + no power throttling).
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        Scheduling.DisableProcessThrottling();
        nint mmcss = Scheduling.BoostCurrentThread();

        foreach (double cps in new[] { 10.0, 20.0, 50.0, 100.0, 500.0, 1000.0 })
        {
            double interval = 1000.0 / cps;
            int n = (int)Math.Min(3000, cps * 3);
            var stamps = new long[n];
            long next = Stopwatch.GetTimestamp();
            long tick = (long)(interval * Stopwatch.Frequency / 1000.0);
            Process.GetCurrentProcess().Refresh();
            var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
            for (int i = 0; i < n; i++)
            {
                stamps[i] = Stopwatch.GetTimestamp();
                next += tick;
                if (next < Stopwatch.GetTimestamp()) next = Stopwatch.GetTimestamp();
                waiter.WaitUntil(next, wake);
            }
            var cpu = Process.GetCurrentProcess().TotalProcessorTime - cpu0;
            double total = (stamps[^1] - stamps[0]) * 1000.0 / Stopwatch.Frequency;
            double mean = total / (n - 1);
            var deltas = Enumerable.Range(1, n - 1).Select(i => (stamps[i] - stamps[i - 1]) * 1000.0 / Stopwatch.Frequency).ToArray();
            double sd = Math.Sqrt(deltas.Select(d => (d - mean) * (d - mean)).Average());
            double achieved = 1000.0 / mean;
            double err = Math.Abs(achieved - cps) / cps * 100;
            Console.WriteLine($"    target {cps,5:0} CPS → achieved {achieved,7:0.000} CPS  (error {err:0.000}%, σ {sd:0.000} ms, max {deltas.Max():0.00} ms, cpu {cpu.TotalMilliseconds / total * 100:0.00}% of one core)");
            failures += Check(err < 0.5, $"{cps} CPS average within 0.5%");
        }
        Scheduling.Revert(mmcss);
        return failures;
    }

    // ───────────────────────────── Live CPS estimator ─────────────────────────────

    private static int StatsCheck()
    {
        Console.WriteLine("Live CPS estimator:");
        int failures = 0;
        var stats = new ClickStats();
        long f = Stopwatch.Frequency;
        long now = Stopwatch.GetTimestamp();
        // 16 CPS for the last 3 seconds, last click just now.
        for (int i = 48; i >= 0; i--) stats.RecordClick(now - (long)(i * f / 16.0));
        var s = stats.Snapshot();
        failures += Check(Math.Abs(s.LiveCps - 16) < 0.3, $"steady 16 CPS reads {s.LiveCps:0.00}");
        failures += Check(Math.Abs(s.MeanIntervalMs - 62.5) < 0.5, $"mean interval {s.MeanIntervalMs:0.00} ms (expect 62.5)");
        failures += Check(s.TotalClicks == 49, $"total clicks {s.TotalClicks}");

        var stopped = new ClickStats();
        long past = Stopwatch.GetTimestamp() - 2 * f;
        for (int i = 0; i < 20; i++) stopped.RecordClick(past + i * f / 20);
        failures += Check(stopped.LiveCps() == 0, $"clicks stopped >1 s ago reads {stopped.LiveCps():0.00}");

        stats.Reset();
        failures += Check(stats.Snapshot().TotalClicks == 0 && stats.LiveCps() == 0, "reset clears counters");
        return failures;
    }

    // ───────────────────────────── GIF ─────────────────────────────

    private static string MakeTestGif(string dir)
    {
        string path = Path.Combine(dir, "test.gif");
        var encoder = new GifBitmapEncoder();
        for (int i = 0; i < 12; i++)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(20, 22, 40)), null, new Rect(0, 0, 120, 120));
                double a = i / 12.0 * Math.PI * 2;
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(124, 140, 255)), null, new Point(60 + 36 * Math.Cos(a), 60 + 36 * Math.Sin(a)), 16, 16);
            }
            var rtb = new RenderTargetBitmap(120, 120, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            encoder.Frames.Add(BitmapFrame.Create(rtb));
        }
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static int GifCheck(string dir)
    {
        Console.WriteLine("GIF decoding:");
        string path = MakeTestGif(dir);
        var data = AnimatedImageLoader.LoadAsync(path, 72).GetAwaiter().GetResult();
        int failures = 0;
        failures += Check(data != null, "decoded");
        if (data == null) return failures;
        failures += Check(data.Frames.Length == 12, $"{data.Frames.Length} frames");
        failures += Check(data.Frames[0].PixelWidth == 72, $"scaled to {data.Frames[0].PixelWidth}px");
        failures += Check(data.DelaysMs.All(d => d >= 20), $"delays {string.Join(",", data.DelaysMs.Distinct())} ms");
        failures += Check(data.Frames.All(fr => fr.IsFrozen), "frames frozen (thread-safe)");
        return failures;
    }

    // ───────────────────────────── Snapshots ─────────────────────────────

    private static int Snapshots(string dir)
    {
        Console.WriteLine($"Snapshots → {dir}");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Cadence;component/Themes/Theme.xaml") });

        // Isolated settings so snapshots never touch the user's real configuration.
        Environment.SetEnvironmentVariable("CADENCE_DATA_DIR", Path.Combine(dir, "data"));
        var controller = new AppController();
        Cadence.Core.Loc.Apply("en");
        controller.Settings.Hud.ImagePath = MakeTestGif(dir);

        // Synthetic history so the stats views show real rendering paths.
        long now = Stopwatch.GetTimestamp();
        for (int i = 200; i >= 0; i--) controller.Stats.RecordClick(now - (long)(i * Stopwatch.Frequency / 15.6));

        var window = new MainWindow(controller)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        window.Show();
        Pump(600);

        int failures = 0;

        // No system menu = DWM never paints its own caption buttons behind ours, even when WPF rewrites the style.
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        const long SysMenu = 0x00080000;
        bool clean = (Native.NativeMethods.GetWindowLongPtr(hwnd, -16) & SysMenu) == 0;
        Native.NativeMethods.SetWindowLongPtr(hwnd, -16, (nint)((long)Native.NativeMethods.GetWindowLongPtr(hwnd, -16) | SysMenu));
        bool stillClean = (Native.NativeMethods.GetWindowLongPtr(hwnd, -16) & SysMenu) == 0;
        failures += Check(clean && stillClean, "main window has no WS_SYSMENU (no duplicate caption buttons)");

        foreach (var (nav, name) in new[] { ("NavDashboard", "dashboard"), ("NavPerformance", "performance"), ("NavHud", "hud"), ("NavSettings", "settings") })
        {
            ((ToggleButton)window.FindName(nav)).IsChecked = true;
            Pump(900);
            failures += Save((FrameworkElement)window.Content, Path.Combine(dir, $"page_{name}.png"));
        }

        // The overlay itself, rendered on its own.
        var hud = new HudView { DataContext = controller, Width = controller.Settings.Hud.Width };
        var host = new Window
        {
            Content = new Border { Padding = new Thickness(24), Background = new SolidColorBrush(Color.FromRgb(60, 70, 110)), Child = hud },
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -20000,
            Top = -20000,
            WindowStyle = WindowStyle.None,
        };
        host.Show();
        Pump(1200);
        failures += Save((FrameworkElement)host.Content, Path.Combine(dir, "hud.png"));
        controller.Settings.Hud.Layout = Cadence.Settings.HudLayout.Compact;
        Pump(700);
        failures += Save((FrameworkElement)host.Content, Path.Combine(dir, "hud_compact.png"));

        // A styled variant exercising the theme options.
        var h = controller.Settings.Hud;
        h.Layout = Cadence.Settings.HudLayout.Expanded;
        h.AccentColor = "#22D3EE";
        h.SecondaryColor = "#FF2BD6";
        h.BackgroundColor = "#07060F";
        h.Border = Cadence.Settings.HudBorder.Accent;
        h.GlowStrength = 0.9;
        h.ColoredValues = true;
        h.Font = Cadence.Settings.HudFont.Gaming;
        h.TextShadow = true;
        Pump(700);
        failures += Save((FrameworkElement)host.Content, Path.Combine(dir, "hud_neon.png"));

        // French UI: switching language relabels the open window live.
        Cadence.Core.Loc.Apply("fr");
        foreach (var (nav, name) in new[] { ("NavDashboard", "dashboard"), ("NavSettings", "settings") })
        {
            ((ToggleButton)window.FindName(nav)).IsChecked = true;
            Pump(900);
            failures += Save((FrameworkElement)window.Content, Path.Combine(dir, $"fr_{name}.png"));
        }
        failures += Check(controller.StatusTitle == "Prêt", $"status in French: {controller.StatusTitle}");
        Cadence.Core.Loc.Apply("en");
        failures += Check(controller.StatusTitle == "Ready", $"status back in English: {controller.StatusTitle}");

        // Game FPS trace session: starts when elevated, reports NeedsAdmin otherwise, never throws.
        controller.GameFps.Acquire();
        var state = controller.GameFps.State;
        controller.GameFps.Release();
        failures += Check(state is GameFpsState.Running or GameFpsState.NeedsAdmin && controller.GameFps.State == GameFpsState.Off,
            $"game FPS session: {state}, released cleanly");

        host.Close();
        window.PersistBounds();
        controller.Dispose();
        return failures;
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static int Save(FrameworkElement element, string path)
    {
        int w = (int)Math.Ceiling(element.ActualWidth), h = (int)Math.Ceiling(element.ActualHeight);
        if (w == 0 || h == 0) return Check(false, $"{Path.GetFileName(path)} has zero size");
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 18, 26)), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
        return Check(true, Path.GetFileName(path));
    }
}
