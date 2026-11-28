using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Cadence.Core;
using static Cadence.Native.NativeMethods;

namespace Cadence.Shell;

/// <summary>
/// Notification-area icon built directly on Shell_NotifyIcon with a message-only window
/// (no WinForms dependency). Recreates itself when Explorer restarts.
/// </summary>
public sealed unsafe class TrayIcon : IDisposable
{
    private const uint CallbackMessage = WM_APP + 42;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly nint _idleIcon;
    private readonly nint _activeIcon;
    private bool _active;
    private string _tooltip = "Cadence";
    private bool _added;

    public event Action? Activated;
    public event Action? MenuRequested;

    public TrayIcon()
    {
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        int size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        _idleIcon = LoadIcon("Cadence.ico", size);
        _activeIcon = LoadIcon("CadenceActive.ico", size);

        // HWND_MESSAGE windows don't receive the broadcast TaskbarCreated message, so use a hidden top-level window.
        var p = new HwndSourceParameters("CadenceTray") { Width = 0, Height = 0, WindowStyle = 0 };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        Add();
    }

    public void SetState(bool active, string tooltip)
    {
        if (_active == active && _tooltip == tooltip) return;
        _active = active;
        _tooltip = tooltip;
        var data = CreateData(NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void ShowBalloon(string title, string message)
    {
        var data = CreateData(NIF_INFO);
        CopyToFixed(title, data.szInfoTitle, 64);
        CopyToFixed(message, data.szInfo, 256);
        data.dwInfoFlags = NIIF_NONE | NIIF_NOSOUND;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>Opens a WPF context menu at the cursor, with the focus dance that makes it close correctly.</summary>
    public void ShowMenu(ContextMenu menu)
    {
        SetForegroundWindow(_source.Handle);
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void Add()
    {
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATAW CreateData(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _source.Handle,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = _active ? _activeIcon : _idleIcon,
        };
        CopyToFixed(_tooltip, data.szTip, 128);
        return data;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)lParam)
            {
                case WmLButtonUp:
                case WmLButtonDblClk:
                    Activated?.Invoke();
                    break;
                case WmRButtonUp:
                case WmContextMenu:
                    MenuRequested?.Invoke();
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            Add();
        }
        return 0;
    }

    private static nint LoadIcon(string name, int size)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Cadence;component/Assets/{name}"));
            if (info == null) return 0;
            using var ms = new MemoryStream();
            info.Stream.CopyTo(ms);
            byte[] ico = ms.ToArray();

            // Pick the ICO entry closest to (but not smaller than) the requested size.
            int count = BitConverter.ToUInt16(ico, 4);
            int best = -1, bestSize = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                int dim = ico[6 + i * 16];
                if (dim == 0) dim = 256;
                if (dim >= size && dim < bestSize) { best = i; bestSize = dim; }
            }
            if (best < 0) best = count - 1;
            int length = BitConverter.ToInt32(ico, 6 + best * 16 + 8);
            int offset = BitConverter.ToInt32(ico, 6 + best * 16 + 12);
            fixed (byte* p = &ico[offset])
                return CreateIconFromResourceEx(p, (uint)length, true, 0x00030000, size, size, 0);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Tray icon load failed", ex);
            return 0;
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = CreateData(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        _source.RemoveHook(WndProc);
        _source.Dispose();
        if (_idleIcon != 0) DestroyIcon(_idleIcon);
        if (_activeIcon != 0) DestroyIcon(_activeIcon);
    }
}
