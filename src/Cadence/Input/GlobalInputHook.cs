using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using static Cadence.Native.NativeMethods;

namespace Cadence.Input;

/// <summary>
/// System-wide hotkeys via low-level keyboard/mouse hooks running on their own thread with a
/// dedicated message loop, so hotkeys stay responsive even if the UI thread is busy, and support
/// both press and release (needed for hold-to-click). Keys are never swallowed (the game still
/// receives them) except while the user is recording a new shortcut.
/// The mouse hook is only installed while a binding actually uses a mouse button.
/// </summary>
public sealed class GlobalInputHook : IDisposable
{
    private const uint WmReconfigure = WM_APP + 1;

    private readonly record struct Binding(Hotkey Key, int Id);

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private readonly bool[] _down = new bool[256];
    private readonly HashSet<int> _fired = new(); // binding ids pressed and not yet released (hook thread only)

    private uint _threadId;
    private nint _keyboardHook;
    private nint _mouseHook;
    private volatile Binding[] _bindings = Array.Empty<Binding>();
    private volatile bool _capturing;
    private volatile bool _captureAllowsMouse;

    /// <summary>Raised on the hook thread. Handlers must return quickly.</summary>
    public event Action<int>? Pressed;
    /// <summary>Raised on the hook thread when the main key of a pressed binding is released.</summary>
    public event Action<int>? Released;
    /// <summary>Raised on the hook thread when capture completes. Null = cancelled, <see cref="Hotkey.None"/> = cleared.</summary>
    public event Action<Hotkey?>? Captured;

    public bool IsInstalled => _keyboardHook != 0;

    public GlobalInputHook()
    {
        _keyboardProc = KeyboardCallback;
        _mouseProc = MouseCallback;
        _thread = new Thread(Run) { IsBackground = true, Name = "Cadence input hook", Priority = ThreadPriority.Highest };
        _thread.Start();
        _ready.Wait(2000);
    }

    public void SetBindings(IEnumerable<(Hotkey key, int id)> bindings)
    {
        var list = new List<Binding>();
        foreach (var (key, id) in bindings)
            if (!key.IsEmpty) list.Add(new Binding(key, id));
        _bindings = list.ToArray();
        PostThreadMessage(_threadId, WmReconfigure, 0, 0);
    }

    public void BeginCapture(bool allowMouse)
    {
        _captureAllowsMouse = allowMouse;
        _capturing = true;
        PostThreadMessage(_threadId, WmReconfigure, 0, 0);
    }

    public void CancelCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        PostThreadMessage(_threadId, WmReconfigure, 0, 0);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        // Hotkeys must be handled the instant they arrive, even while a game saturates the CPU.
        Engine.Scheduling.BoostCurrentThread();
        // Force creation of the thread's message queue before anyone posts to it.
        PeekMessage(out _, 0, 0, 0, 0);
        nint module = GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        _ready.Set();

        while (GetMessage(out MSG msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message == WmReconfigure)
            {
                UpdateMouseHook(module);
                continue;
            }
            DispatchMessage(in msg);
        }

        if (_mouseHook != 0) UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != 0) UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = 0;
    }

    private void UpdateMouseHook(nint module)
    {
        bool needed = _capturing && _captureAllowsMouse;
        foreach (var b in _bindings)
            if (b.Key.IsMouse) { needed = true; break; }

        if (needed && _mouseHook == 0)
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        else if (!needed && _mouseHook != 0)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
    }

    private unsafe nint KeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var data = (KBDLLHOOKSTRUCT*)lParam;
            if ((data->flags & LLKHF_INJECTED) == 0 || data->dwExtraInfo != InjectionSignature)
            {
                int msg = (int)wParam;
                bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = msg is WM_KEYUP or WM_SYSKEYUP;
                if ((down || up) && OnInput((int)data->vkCode, down))
                    return 1; // swallowed (capture mode only)
            }
        }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private unsafe nint MouseCallback(int nCode, nint wParam, nint lParam)
    {
        int msg = (int)wParam;
        // Fast path: movement and wheel are by far the most frequent events.
        if (nCode >= 0 && msg != WM_MOUSEMOVE && msg != WM_MOUSEWHEEL && msg != WM_MOUSEHWHEEL)
        {
            var data = (MSLLHOOKSTRUCT*)lParam;
            if ((data->flags & LLMHF_INJECTED) == 0 || data->dwExtraInfo != InjectionSignature)
            {
                int vk = 0;
                bool down = false;
                switch (msg)
                {
                    case WM_LBUTTONDOWN: vk = Hotkey.VkLButton; down = true; break;
                    case WM_LBUTTONUP: vk = Hotkey.VkLButton; break;
                    case WM_RBUTTONDOWN: vk = Hotkey.VkRButton; down = true; break;
                    case WM_RBUTTONUP: vk = Hotkey.VkRButton; break;
                    case WM_MBUTTONDOWN: vk = Hotkey.VkMButton; down = true; break;
                    case WM_MBUTTONUP: vk = Hotkey.VkMButton; break;
                    case WM_XBUTTONDOWN: vk = (data->mouseData >> 16) == 1 ? Hotkey.VkXButton1 : Hotkey.VkXButton2; down = true; break;
                    case WM_XBUTTONUP: vk = (data->mouseData >> 16) == 1 ? Hotkey.VkXButton1 : Hotkey.VkXButton2; break;
                }

                if (vk != 0)
                {
                    bool captureEligible = vk is not (Hotkey.VkLButton or Hotkey.VkRButton);
                    if ((captureEligible || !_capturing) && OnInput(vk, down))
                        return 1;
                }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <returns>True if the event should be swallowed.</returns>
    private bool OnInput(int vk, bool down)
    {
        if ((uint)vk >= 256) return false;
        bool wasDown = _down[vk];
        _down[vk] = down;

        if (_capturing)
            return HandleCapture(vk, down, wasDown);

        if (down)
        {
            if (wasDown) return false; // auto-repeat
            HotkeyModifiers mods = CurrentModifiers();
            Binding[] bindings = _bindings;

            // Exact modifier match wins; a binding without modifiers also matches while modifiers are held
            // (e.g. holding Shift to sprint in-game must not break a plain "E" hold trigger).
            bool exact = false;
            foreach (var b in bindings)
                if (b.Key.Vk == vk && b.Key.Modifiers == mods) { exact = true; break; }

            foreach (var b in bindings)
            {
                if (b.Key.Vk != vk) continue;
                if (b.Key.Modifiers == mods || (!exact && b.Key.Modifiers == HotkeyModifiers.None))
                {
                    _fired.Add(b.Id);
                    Pressed?.Invoke(b.Id);
                }
            }
        }
        else if (_fired.Count > 0)
        {
            foreach (var b in _bindings)
            {
                if (b.Key.Vk == vk && _fired.Remove(b.Id))
                    Released?.Invoke(b.Id);
            }
        }
        return false;
    }

    private bool HandleCapture(int vk, bool down, bool wasDown)
    {
        if (Hotkey.IsModifierKey(vk)) return false; // let modifiers through; they're read on the main key press
        if (!down) return true;
        if (wasDown) return true;

        HotkeyModifiers mods = CurrentModifiers();
        Hotkey? result;
        if (vk == 0x1B && mods == HotkeyModifiers.None) result = null;                    // Esc → cancel
        else if (vk is 0x08 or 0x2E && mods == HotkeyModifiers.None) result = Hotkey.None; // Backspace/Delete → clear
        else if (Hotkey.IsMouseVk(vk) && !_captureAllowsMouse) return true;
        else result = new Hotkey(vk, mods);

        _capturing = false;
        PostThreadMessage(_threadId, WmReconfigure, 0, 0);
        Captured?.Invoke(result);
        return true;
    }

    private static HotkeyModifiers CurrentModifiers()
    {
        var mods = HotkeyModifiers.None;
        if (GetAsyncKeyState(0x11) < 0) mods |= HotkeyModifiers.Ctrl;
        if (GetAsyncKeyState(0x10) < 0) mods |= HotkeyModifiers.Shift;
        if (GetAsyncKeyState(0x12) < 0) mods |= HotkeyModifiers.Alt;
        if (GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) mods |= HotkeyModifiers.Win;
        return mods;
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, 0, 0);
        _thread.Join(1000);
        _ready.Dispose();
    }
}
