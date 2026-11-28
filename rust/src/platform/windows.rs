//! Windows: SendInput, high-resolution waitable timers, MMCSS, Raw Input shortcuts.

use super::{key_from_vk, vk_from_key, ProcessMetrics, RawEvent, Sink, INJECT_MARK};
use crate::hotkey::{Modifier, MouseButton};
use std::cell::RefCell;
use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::*;
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
use windows_sys::Win32::System::Threading::*;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::*;
use windows_sys::Win32::UI::Input::*;
use windows_sys::Win32::UI::WindowsAndMessaging::*;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

// ── Signal: wake event + high-resolution waitable timer ─────────────────────

pub struct Signal {
    event: HANDLE,
    timer: HANDLE,
    flag: AtomicBool,
}

unsafe impl Send for Signal {}
unsafe impl Sync for Signal {}

const CREATE_WAITABLE_TIMER_HIGH_RESOLUTION: u32 = 0x0000_0002;

impl Signal {
    pub fn new() -> Signal {
        unsafe {
            let event = CreateEventW(std::ptr::null(), 0, 0, std::ptr::null());
            let mut timer = CreateWaitableTimerExW(
                std::ptr::null(),
                std::ptr::null(),
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                TIMER_ALL_ACCESS,
            );
            if timer.is_null() {
                // Pre-1803 Windows: a normal timer plus 1 ms system resolution.
                windows_sys::Win32::Media::timeBeginPeriod(1);
                timer = CreateWaitableTimerExW(std::ptr::null(), std::ptr::null(), 0, TIMER_ALL_ACCESS);
            }
            Signal { event, timer, flag: AtomicBool::new(false) }
        }
    }

    pub fn set(&self) {
        self.flag.store(true, Ordering::Release);
        unsafe { SetEvent(self.event) };
    }

    fn consume(&self) -> bool {
        if self.flag.swap(false, Ordering::AcqRel) {
            unsafe { WaitForSingleObject(self.event, 0) };
            true
        } else {
            false
        }
    }

    /// Waits for `set()` or `deadline`. The last `spin` of the wait is a busy-wait for
    /// microsecond precision. Returns true if woken by `set()`.
    pub fn wait(&self, deadline: Option<Instant>, spin: Duration) -> bool {
        let Some(deadline) = deadline else {
            unsafe { WaitForSingleObject(self.event, INFINITE) };
            self.flag.store(false, Ordering::Release);
            return true;
        };
        loop {
            if self.consume() {
                return true;
            }
            let now = Instant::now();
            if now >= deadline {
                return false;
            }
            let remaining = deadline - now;
            if remaining <= spin {
                while Instant::now() < deadline {
                    if self.flag.load(Ordering::Acquire) {
                        return self.consume();
                    }
                    std::hint::spin_loop();
                }
                return false;
            }
            let sleep = remaining - spin;
            let due: i64 = -((sleep.as_nanos() / 100) as i64).max(1);
            unsafe {
                SetWaitableTimer(self.timer, &due, 0, None, std::ptr::null(), 0);
                let handles = [self.event, self.timer];
                let r = WaitForMultipleObjects(2, handles.as_ptr(), 0, INFINITE);
                if r == WAIT_OBJECT_0 {
                    self.flag.store(false, Ordering::Release);
                    return true;
                }
            }
        }
    }
}

impl Drop for Signal {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.event);
            CloseHandle(self.timer);
        }
    }
}

// ── Synthetic input ─────────────────────────────────────────────────────────

pub struct Injector;

fn mouse_input(flags: u32, data: i32) -> INPUT {
    INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT { dx: 0, dy: 0, mouseData: data as _, dwFlags: flags, time: 0, dwExtraInfo: INJECT_MARK },
        },
    }
}

fn button_flags(b: MouseButton, down: bool) -> (u32, i32) {
    match (b, down) {
        (MouseButton::Left, true) => (MOUSEEVENTF_LEFTDOWN, 0),
        (MouseButton::Left, false) => (MOUSEEVENTF_LEFTUP, 0),
        (MouseButton::Right, true) => (MOUSEEVENTF_RIGHTDOWN, 0),
        (MouseButton::Right, false) => (MOUSEEVENTF_RIGHTUP, 0),
        (MouseButton::Middle, true) => (MOUSEEVENTF_MIDDLEDOWN, 0),
        (MouseButton::Middle, false) => (MOUSEEVENTF_MIDDLEUP, 0),
        (MouseButton::X1, true) => (MOUSEEVENTF_XDOWN, XBUTTON1 as i32),
        (MouseButton::X1, false) => (MOUSEEVENTF_XUP, XBUTTON1 as i32),
        (MouseButton::X2, true) => (MOUSEEVENTF_XDOWN, XBUTTON2 as i32),
        (MouseButton::X2, false) => (MOUSEEVENTF_XUP, XBUTTON2 as i32),
    }
}

fn key_input(vk: u32, down: bool) -> INPUT {
    // Scan codes reach DirectInput / raw-input games too; the extended bit matters for arrows etc.
    let sc = unsafe { MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX) };
    let mut flags = KEYEVENTF_SCANCODE;
    if sc & 0xE000 == 0xE000 {
        flags |= KEYEVENTF_EXTENDEDKEY;
    }
    if !down {
        flags |= KEYEVENTF_KEYUP;
    }
    INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT { wVk: 0, wScan: (sc & 0xFF) as u16, dwFlags: flags, time: 0, dwExtraInfo: INJECT_MARK },
        },
    }
}

fn send(inputs: &[INPUT]) {
    unsafe { SendInput(inputs.len() as u32, inputs.as_ptr(), std::mem::size_of::<INPUT>() as i32) };
}

impl Injector {
    pub fn new() -> Injector {
        Injector
    }
    /// Down + up in one SendInput call: inserted into the input stream atomically.
    pub fn click(&mut self, b: MouseButton) {
        let (f1, d1) = button_flags(b, true);
        let (f2, d2) = button_flags(b, false);
        send(&[mouse_input(f1, d1), mouse_input(f2, d2)]);
    }
    pub fn button(&mut self, b: MouseButton, down: bool) {
        let (f, d) = button_flags(b, down);
        send(&[mouse_input(f, d)]);
    }
    pub fn key_click(&mut self, vk: u32) {
        send(&[key_input(vk, true), key_input(vk, false)]);
    }
    pub fn key(&mut self, vk: u32, down: bool) {
        send(&[key_input(vk, down)]);
    }
}

/// Platform key code for the "keyboard key" output (a virtual-key code on Windows).
pub fn key_code(key: egui::Key) -> Option<u32> {
    vk_from_key(key)
}

// ── Focused window → process ────────────────────────────────────────────────

pub struct ForegroundProbe {
    names: HashMap<u32, String>,
    last: (HWND, u32, String),
}

unsafe impl Send for ForegroundProbe {}

impl ForegroundProbe {
    pub fn new() -> Self {
        Self { names: HashMap::new(), last: (std::ptr::null_mut(), 0, String::new()) }
    }

    /// (process id, lower-case "exe-name window-class") of the foreground window.
    pub fn query(&mut self) -> (u32, String) {
        unsafe {
            let hwnd = GetForegroundWindow();
            if hwnd.is_null() {
                return (0, String::new());
            }
            if hwnd == self.last.0 {
                return (self.last.1, self.last.2.clone());
            }
            let mut pid = 0u32;
            GetWindowThreadProcessId(hwnd, &mut pid);
            let exe = self.names.entry(pid).or_insert_with(|| process_name(pid)).clone();
            let mut class = [0u16; 128];
            let n = GetClassNameW(hwnd, class.as_mut_ptr(), class.len() as i32);
            let class = String::from_utf16_lossy(&class[..n.max(0) as usize]);
            let identity = format!("{exe} {class}").to_lowercase();
            self.last = (hwnd, pid, identity.clone());
            (pid, identity)
        }
    }
}

fn process_name(pid: u32) -> String {
    unsafe {
        let h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if h.is_null() {
            return String::new();
        }
        let mut buf = [0u16; 512];
        let mut len = buf.len() as u32;
        let ok = QueryFullProcessImageNameW(h, PROCESS_NAME_WIN32, buf.as_mut_ptr(), &mut len);
        CloseHandle(h);
        if ok == 0 {
            return String::new();
        }
        let path = String::from_utf16_lossy(&buf[..len as usize]);
        path.rsplit('\\').next().unwrap_or("").to_string()
    }
}

// ── Scheduling ──────────────────────────────────────────────────────────────

#[link(name = "avrt")]
unsafe extern "system" {
    fn AvSetMmThreadCharacteristicsW(task: *const u16, index: *mut u32) -> HANDLE;
    fn AvSetMmThreadPriority(handle: HANDLE, priority: i32) -> i32;
}

const AVRT_PRIORITY_HIGH: i32 = 1;
const AVRT_PRIORITY_CRITICAL: i32 = 2;

/// Raises the calling thread for low-latency work: MMCSS "Games" (the scheduler class games use),
/// no power throttling, TIME_CRITICAL in competition mode.
pub struct ThreadBoost {
    mmcss: HANDLE,
    compete: Option<bool>,
}

impl ThreadBoost {
    pub fn new() -> ThreadBoost {
        unsafe {
            let mut index = 0u32;
            let task = wide("Games");
            let mmcss = AvSetMmThreadCharacteristicsW(task.as_ptr(), &mut index);
            let state = THREAD_POWER_THROTTLING_STATE {
                Version: THREAD_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask: THREAD_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask: 0,
            };
            SetThreadInformation(
                GetCurrentThread(),
                ThreadPowerThrottling,
                &state as *const _ as *const c_void,
                std::mem::size_of::<THREAD_POWER_THROTTLING_STATE>() as u32,
            );
            ThreadBoost { mmcss, compete: None }
        }
    }

    pub fn apply(&mut self, compete: bool) {
        if self.compete == Some(compete) {
            return;
        }
        self.compete = Some(compete);
        unsafe {
            SetThreadPriority(GetCurrentThread(), if compete { THREAD_PRIORITY_TIME_CRITICAL } else { THREAD_PRIORITY_HIGHEST });
            if !self.mmcss.is_null() {
                AvSetMmThreadPriority(self.mmcss, if compete { AVRT_PRIORITY_CRITICAL } else { AVRT_PRIORITY_HIGH });
            }
        }
    }

    pub fn relax(&mut self) {
        self.apply(false);
    }
}

pub fn set_process_priority(high: bool) {
    unsafe {
        SetPriorityClass(GetCurrentProcess(), if high { ABOVE_NORMAL_PRIORITY_CLASS } else { NORMAL_PRIORITY_CLASS });
        let state = PROCESS_POWER_THROTTLING_STATE {
            Version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask: PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask: 0,
        };
        SetProcessInformation(
            GetCurrentProcess(),
            ProcessPowerThrottling,
            &state as *const _ as *const c_void,
            std::mem::size_of::<PROCESS_POWER_THROTTLING_STATE>() as u32,
        );
    }
}

pub fn timer_description() -> &'static str {
    "High-resolution waitable timer + MMCSS"
}

// ── Raw Input listener (shortcuts + delivered-click counter) ────────────────

thread_local! {
    static SINK: RefCell<Option<(Sink, Box<dyn Fn()>)>> = RefCell::new(None);
}

static SHOW_MSG: AtomicIsize = AtomicIsize::new(0);

fn show_message() -> u32 {
    let v = SHOW_MSG.load(Ordering::Relaxed);
    if v != 0 {
        return v as u32;
    }
    let m = unsafe { RegisterWindowMessageW(wide("CadenceRs.ShowInstance").as_ptr()) };
    SHOW_MSG.store(m as isize, Ordering::Relaxed);
    m
}

fn modifier_of(vk: u32) -> Option<Modifier> {
    match vk as u16 {
        VK_CONTROL | VK_LCONTROL | VK_RCONTROL => Some(Modifier::Ctrl),
        VK_SHIFT | VK_LSHIFT | VK_RSHIFT => Some(Modifier::Shift),
        VK_MENU | VK_LMENU | VK_RMENU => Some(Modifier::Alt),
        VK_LWIN | VK_RWIN => Some(Modifier::Super),
        _ => None,
    }
}

unsafe extern "system" fn wndproc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if msg == WM_INPUT {
        let mut buf = [0u64; 16]; // RAWINPUT for mouse/keyboard fits in 128 bytes, 8-byte aligned
        let mut size = std::mem::size_of_val(&buf) as u32;
        let got = unsafe {
            GetRawInputData(
                lparam as HRAWINPUT,
                RID_INPUT,
                buf.as_mut_ptr() as *mut c_void,
                &mut size,
                std::mem::size_of::<RAWINPUTHEADER>() as u32,
            )
        };
        if got != u32::MAX && got as usize >= std::mem::size_of::<RAWINPUTHEADER>() {
            let raw = unsafe { &*(buf.as_ptr() as *const RAWINPUT) };
            SINK.with(|s| {
                if let Some((sink, _)) = s.borrow().as_ref() {
                    dispatch(raw, sink);
                }
            });
        }
        return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
    }
    if msg == show_message() && msg != 0 {
        SINK.with(|s| {
            if let Some((_, show)) = s.borrow().as_ref() {
                show();
            }
        });
        return 0;
    }
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

fn dispatch(raw: &RAWINPUT, sink: &Sink) {
    let physical = !raw.header.hDevice.is_null();
    if raw.header.dwType == RIM_TYPEKEYBOARD {
        if !physical {
            return; // synthetic keys (ours or another tool's) never trigger shortcuts
        }
        let kb = unsafe { raw.data.keyboard };
        if kb.VKey == 0xFF {
            return; // fake key from an escape sequence
        }
        let down = kb.Flags as u32 & RI_KEY_BREAK == 0;
        let vk = kb.VKey as u32;
        sink(RawEvent::Key { key: key_from_vk(vk), modifier: modifier_of(vk), down });
    } else if raw.header.dwType == RIM_TYPEMOUSE {
        let m = unsafe { raw.data.mouse };
        let flags = unsafe { m.Anonymous.Anonymous.usButtonFlags } as u32;
        if flags == 0 {
            return;
        }
        let injected = !physical && m.ulExtraInformation as usize == INJECT_MARK;
        if !physical && !injected {
            return;
        }
        const MAP: [(u32, MouseButton, bool); 10] = [
            (RI_MOUSE_LEFT_BUTTON_DOWN, MouseButton::Left, true),
            (RI_MOUSE_LEFT_BUTTON_UP, MouseButton::Left, false),
            (RI_MOUSE_RIGHT_BUTTON_DOWN, MouseButton::Right, true),
            (RI_MOUSE_RIGHT_BUTTON_UP, MouseButton::Right, false),
            (RI_MOUSE_MIDDLE_BUTTON_DOWN, MouseButton::Middle, true),
            (RI_MOUSE_MIDDLE_BUTTON_UP, MouseButton::Middle, false),
            (RI_MOUSE_BUTTON_4_DOWN, MouseButton::X1, true),
            (RI_MOUSE_BUTTON_4_UP, MouseButton::X1, false),
            (RI_MOUSE_BUTTON_5_DOWN, MouseButton::X2, true),
            (RI_MOUSE_BUTTON_5_UP, MouseButton::X2, false),
        ];
        for (bit, button, down) in MAP {
            if flags & bit != 0 {
                sink(RawEvent::Mouse { button, down, injected });
            }
        }
    }
}

/// Starts the input listener thread. `show` runs when a second instance asks to be shown.
pub fn start_listener(sink: Sink, show: Box<dyn Fn() + Send>) -> Result<(), String> {
    let (tx, rx) = std::sync::mpsc::channel::<Result<(), String>>();
    std::thread::Builder::new()
        .name("cadence-input".into())
        .spawn(move || unsafe {
            SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);
            let hinst = GetModuleHandleW(std::ptr::null());
            let class = wide("CadenceRsInput");
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wndproc),
                hInstance: hinst,
                lpszClassName: class.as_ptr(),
                ..std::mem::zeroed()
            };
            RegisterClassW(&wc);
            // A hidden top-level window (not message-only) so it also receives the broadcast
            // a second instance sends.
            let hwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW,
                class.as_ptr(),
                wide("Cadence input").as_ptr(),
                WS_POPUP,
                0,
                0,
                0,
                0,
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                hinst,
                std::ptr::null(),
            );
            if hwnd.is_null() {
                let _ = tx.send(Err("CreateWindowEx failed".into()));
                return;
            }
            let show: Box<dyn Fn()> = Box::new(move || show());
            SINK.with(|s| *s.borrow_mut() = Some((sink, show)));
            show_message();
            let devices = [
                RAWINPUTDEVICE { usUsagePage: 1, usUsage: 6, dwFlags: RIDEV_INPUTSINK, hwndTarget: hwnd },
                RAWINPUTDEVICE { usUsagePage: 1, usUsage: 2, dwFlags: RIDEV_INPUTSINK, hwndTarget: hwnd },
            ];
            if RegisterRawInputDevices(devices.as_ptr(), 2, std::mem::size_of::<RAWINPUTDEVICE>() as u32) == 0 {
                let _ = tx.send(Err(format!("RegisterRawInputDevices failed ({})", GetLastError())));
                return;
            }
            let _ = tx.send(Ok(()));
            let mut msg: MSG = std::mem::zeroed();
            while GetMessageW(&mut msg, std::ptr::null_mut(), 0, 0) > 0 {
                DispatchMessageW(&msg);
            }
        })
        .map_err(|e| e.to_string())?;
    rx.recv().unwrap_or_else(|_| Err("listener thread died".into()))
}

// ── Process / desktop integration ───────────────────────────────────────────

pub fn process_metrics() -> ProcessMetrics {
    unsafe {
        let h = GetCurrentProcess();
        let (mut c, mut e, mut k, mut u) = (std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed());
        GetProcessTimes(h, &mut c, &mut e, &mut k, &mut u);
        let ft = |f: FILETIME| ((f.dwHighDateTime as u64) << 32 | f.dwLowDateTime as u64) as f64 / 1e7;
        let mut pmc: PROCESS_MEMORY_COUNTERS = std::mem::zeroed();
        pmc.cb = std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32;
        GetProcessMemoryInfo(h, &mut pmc, pmc.cb);
        ProcessMetrics { cpu_seconds: ft(k) + ft(u), rss_bytes: pmc.WorkingSetSize as u64, threads: thread_count() }
    }
}

fn thread_count() -> u32 {
    use windows_sys::Win32::System::Diagnostics::ToolHelp::*;
    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE {
            return 0;
        }
        let mut e: PROCESSENTRY32W = std::mem::zeroed();
        e.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
        let me = std::process::id();
        let mut n = 0;
        if Process32FirstW(snap, &mut e) != 0 {
            loop {
                if e.th32ProcessID == me {
                    n = e.cntThreads;
                    break;
                }
                if Process32NextW(snap, &mut e) == 0 {
                    break;
                }
            }
        }
        CloseHandle(snap);
        n
    }
}

pub fn set_autostart(enabled: bool) {
    use windows_sys::Win32::System::Registry::*;
    unsafe {
        let mut key: HKEY = std::ptr::null_mut();
        let path = wide("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
        if RegOpenKeyExW(HKEY_CURRENT_USER, path.as_ptr(), 0, KEY_SET_VALUE, &mut key) != 0 {
            return;
        }
        let name = wide("CadenceRs");
        if enabled {
            let exe = std::env::current_exe().map(|p| p.display().to_string()).unwrap_or_default();
            let value = wide(&format!("\"{exe}\" --tray"));
            RegSetValueExW(key, name.as_ptr(), 0, REG_SZ, value.as_ptr() as *const u8, (value.len() * 2) as u32);
        } else {
            RegDeleteValueW(key, name.as_ptr());
        }
        RegCloseKey(key);
    }
}

pub fn open_folder(path: &std::path::Path) {
    let _ = std::fs::create_dir_all(path);
    let _ = std::process::Command::new("explorer").arg(path).spawn();
}

pub fn restart_as_admin() -> bool {
    use windows_sys::Win32::UI::Shell::ShellExecuteW;
    let exe = std::env::current_exe().map(|p| p.display().to_string()).unwrap_or_default();
    let args = wide(&format!("--wait-for {}", std::process::id()));
    let r = unsafe {
        ShellExecuteW(std::ptr::null_mut(), wide("runas").as_ptr(), wide(&exe).as_ptr(), args.as_ptr(), std::ptr::null(), SW_SHOWNORMAL)
    };
    r as isize > 32
}

pub fn is_elevated() -> bool {
    use windows_sys::Win32::Security::*;
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return false;
        }
        let mut elev: TOKEN_ELEVATION = std::mem::zeroed();
        let mut len = 0u32;
        let ok = GetTokenInformation(token, TokenElevation, &mut elev as *mut _ as *mut c_void, std::mem::size_of::<TOKEN_ELEVATION>() as u32, &mut len);
        CloseHandle(token);
        ok != 0 && elev.TokenIsElevated != 0
    }
}

/// Returns false (after asking the running instance to show itself) if Cadence already runs.
pub fn single_instance(wait_for_pid: Option<u32>) -> bool {
    unsafe {
        if let Some(pid) = wait_for_pid {
            // Relaunch as admin: let the old instance exit first.
            let h = OpenProcess(PROCESS_SYNCHRONIZE, 0, pid);
            if !h.is_null() {
                WaitForSingleObject(h, 5000);
                CloseHandle(h);
            }
        }
        let name = wide("Local\\CadenceRs.SingleInstance");
        let m = CreateMutexW(std::ptr::null(), 1, name.as_ptr());
        if GetLastError() == ERROR_ALREADY_EXISTS {
            PostMessageW(HWND_BROADCAST, show_message(), 0, 0);
            if !m.is_null() {
                CloseHandle(m);
            }
            return false;
        }
        let _ = m; // the handle stays open for the life of the process
        true
    }
}

/// Native window handle of the main window, as an integer (HWND).
pub fn window_id(handle: raw_window_handle::RawWindowHandle) -> isize {
    match handle {
        raw_window_handle::RawWindowHandle::Win32(h) => h.hwnd.get(),
        _ => 0,
    }
}

pub fn show_window(id: isize) {
    if id == 0 {
        return;
    }
    unsafe {
        let hwnd = id as HWND;
        ShowWindow(hwnd, SW_SHOW);
        if IsIconic(hwnd) != 0 {
            ShowWindow(hwnd, SW_RESTORE);
        }
        SetForegroundWindow(hwnd);
    }
}

pub fn hide_window(id: isize) {
    if id != 0 {
        unsafe { ShowWindow(id as HWND, SW_HIDE) };
    }
}

pub fn system_fonts() -> Vec<(String, String)> {
    let dir = std::env::var("WINDIR").unwrap_or_else(|_| "C:\\Windows".into());
    vec![
        (format!("{dir}\\Fonts\\segoeui.ttf"), format!("{dir}\\Fonts\\segoeuib.ttf")),
        (format!("{dir}\\Fonts\\arial.ttf"), format!("{dir}\\Fonts\\arialbd.ttf")),
    ]
}

pub fn display_info() -> String {
    "Windows".into()
}

/// Shortcut listener fallback check (always available on Windows).
pub fn shortcuts_supported() -> Result<(), String> {
    Ok(())
}

/// Windows keeps the HUD above other windows through WS_EX_TOPMOST already.
pub fn keep_on_top(_title: &str) {}

#[allow(dead_code)]
pub fn is_wayland() -> bool {
    false
}

#[allow(dead_code)]
fn _unused(_: Duration) {}
