using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cadence.Core;
using Cadence.Services;
using Cadence.Settings;
using Cadence.Shell;
using Cadence.UI;

namespace Cadence;

public partial class App : Application
{
    private const string MutexName = @"Local\Cadence.SingleInstance.v1";
    private const string ActivateEventName = @"Local\Cadence.Activate.v1";

    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private AppController? _controller;
    private MainWindow? _main;
    private TrayIcon? _tray;
    private bool _exiting;

    private static bool WaitForPrevious(string[] args)
    {
        int i = Array.IndexOf(args, "--wait-for");
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out _);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // One instance only: a second launch just brings the running one to the front.
        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first && WaitForPrevious(e.Args))
        {
            // Restarted (e.g. elevated): the old instance is exiting, so wait for the lock.
            try { first = _mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ActivateEventName);
                signal.Set();
            }
            catch (Exception)
            {
                // Running instance is shutting down; nothing to activate.
            }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => ErrorLog.Write("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { ErrorLog.Write("Unobserved task exception", args.Exception); args.SetObserved(); };

        base.OnStartup(e);

        _controller = new AppController();
        Loc.Apply(_controller.Settings.General.Language);
        _controller.Notify += OnNotify;
        _controller.ShowMainWindowRequested += ShowMainWindow;
        _controller.TrayStateChanged += UpdateTray;

        _tray = new TrayIcon();
        _tray.Activated += ShowMainWindow;
        _tray.MenuRequested += ShowTrayMenu;

        _main = new MainWindow(_controller);
        _main.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            if (_controller.Settings.General.CloseToTray) _main.Hide();
            else RequestExit();
        };

        bool startHidden = e.Args.Contains(StartupManager.TrayArgument) || _controller.Settings.General.StartMinimized;
        if (!startHidden) _main.Show();

        _controller.Initialize();
        UpdateTray();

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowMainWindow), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private void ShowMainWindow()
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;  // reliably come to front even when another app is foreground
        _main.Topmost = false;
        _main.Focus();
    }

    private void UpdateTray()
    {
        if (_tray == null || _controller == null) return;
        string tip = $"Cadence — {_controller.StatusTitle} · {_controller.ActiveProfile.Name} · {_controller.ActiveProfile.Cps:0.#} CPS";
        _tray.SetState(_controller.StatusKind == StatusKind.Clicking, tip);
    }

    private void ShowTrayMenu()
    {
        if (_controller == null || _tray == null) return;
        var c = _controller;
        var menu = new ContextMenu();

        menu.Items.Add(Item(Loc.T("C.Tray.Open"), "", ShowMainWindow));
        string power = Loc.T(c.IsHoldMode ? (c.IsArmed ? "C.Tray.Disarm" : "C.Tray.Arm") : (c.IsRunning ? "C.Tray.Stop" : "C.Tray.Start"));
        menu.Items.Add(Item(power, c.PowerOn ? "" : "", c.TogglePower, c.ActiveProfile.Trigger.IsEmpty ? null : c.ActiveProfile.Trigger.ToString()));
        menu.Items.Add(Item(Loc.T("C.Tray.Emergency"), "", () => c.EmergencyStop(false), c.Settings.General.EmergencyStop.IsEmpty ? null : c.Settings.General.EmergencyStop.ToString()));
        menu.Items.Add(new Separator());

        var hud = Item(Loc.T("C.Tray.ShowHud"), "", () => c.Settings.Hud.Enabled = !c.Settings.Hud.Enabled);
        hud.IsChecked = c.Settings.Hud.Enabled;
        menu.Items.Add(hud);
        var edit = Item(Loc.T("C.Tray.EditHud"), "", () => c.Hud.EditMode = !c.Hud.EditMode);
        edit.IsChecked = c.Hud.EditMode;
        menu.Items.Add(edit);
        menu.Items.Add(new Separator());

        foreach (var profile in c.Settings.Profiles)
        {
            var p = profile;
            var item = Item(p.Name, "", () => c.ActiveProfile = p, $"{p.Cps:0.#} CPS");
            item.IsChecked = ReferenceEquals(p, c.ActiveProfile);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Loc.T("C.Tray.Exit"), "", RequestExit));

        _tray.ShowMenu(menu);
    }

    private static MenuItem Item(string header, string glyph, Action action, string? gesture = null)
    {
        var item = new MenuItem { Header = header, Tag = glyph, InputGestureText = gesture ?? string.Empty };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnNotify(string title, string message, ToastKind kind)
    {
        if (_main is { IsVisible: true } && _main.WindowState != WindowState.Minimized)
            _main.ShowToast(title, message, kind);
        else if (kind == ToastKind.Warning && _controller?.Settings.General.TrayNotifications == true)
            _tray?.ShowBalloon(title, message);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write("UI exception", e.Exception);
        e.Handled = true; // keep running; the log has the details
        try { _main?.ShowToast(Loc.T("C.Toast.Error"), e.Exception.Message, ToastKind.Warning); } catch { /* ignore */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        try
        {
            _activateWait?.Unregister(null);
            _activateEvent?.Dispose();
            if (_main != null && _controller != null) _main.PersistBounds();
            _controller?.Dispose();
            _tray?.Dispose();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Shutdown error", ex);
        }
        finally
        {
            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* not owned (second instance) */ }
                _mutex.Dispose();
            }
        }
        base.OnExit(e);
    }

    /// <summary>Real exit (as opposed to closing the window to the tray).</summary>
    public void RequestExit()
    {
        _exiting = true;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _exiting = true;
        base.OnSessionEnding(e);
    }
}
