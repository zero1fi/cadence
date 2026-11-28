//! Real frame rate of the focused game (Windows): counts DXGI `Present` events from a read-only
//! real-time ETW session (the PresentMon technique). Nothing is injected into the game.
//! Windows only allows such sessions for administrators. Linux has no equivalent.

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum FpsState {
    Off,
    Running,
    NeedsAdmin,
    Unavailable,
}

#[cfg(not(windows))]
pub struct GameFps;

#[cfg(not(windows))]
impl GameFps {
    pub fn new() -> Option<GameFps> {
        None
    }
    pub fn tick(&mut self, _wanted: bool) {}
    pub fn state(&self) -> FpsState {
        FpsState::Unavailable
    }
    pub fn foreground_fps(&self) -> Option<f64> {
        None
    }
}

#[cfg(windows)]
pub use win::GameFps;

#[cfg(windows)]
mod win {
    use super::FpsState;
    use parking_lot::Mutex;
    use std::collections::{HashMap, VecDeque};
    use std::sync::OnceLock;
    use windows_sys::core::GUID;
    use windows_sys::Win32::Foundation::*;
    use windows_sys::Win32::System::Diagnostics::Etw::*;
    use windows_sys::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowThreadProcessId};

    const DXGI: GUID = GUID::from_u128(0xCA11C036_0102_4A2D_A6AD_F03CFED5D3C9);
    const PRESENT_START: u16 = 42;
    const SESSION: &str = "CadenceRs-GameFps";

    fn presents() -> &'static Mutex<HashMap<u32, VecDeque<i64>>> {
        static P: OnceLock<Mutex<HashMap<u32, VecDeque<i64>>>> = OnceLock::new();
        P.get_or_init(|| Mutex::new(HashMap::new()))
    }

    fn qpc() -> i64 {
        let mut v = 0i64;
        unsafe { QueryPerformanceCounter(&mut v) };
        v
    }

    fn qpf() -> i64 {
        let mut v = 0i64;
        unsafe { QueryPerformanceFrequency(&mut v) };
        v.max(1)
    }

    fn guid_eq(a: &GUID, b: &GUID) -> bool {
        a.data1 == b.data1 && a.data2 == b.data2 && a.data3 == b.data3 && a.data4 == b.data4
    }

    unsafe extern "system" fn on_event(rec: *mut EVENT_RECORD) {
        let rec = unsafe { &*rec };
        let h = &rec.EventHeader;
        if h.EventDescriptor.Id != PRESENT_START || !guid_eq(&h.ProviderId, &DXGI) {
            return;
        }
        let mut map = presents().lock();
        let q = map.entry(h.ProcessId).or_default();
        q.push_back(h.TimeStamp);
        let horizon = h.TimeStamp - qpf();
        while q.front().is_some_and(|t| *t < horizon) {
            q.pop_front();
        }
    }

    fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }

    fn props_buffer() -> Vec<u64> {
        let size = std::mem::size_of::<EVENT_TRACE_PROPERTIES>() + 1024;
        let mut buf = vec![0u64; size.div_ceil(8)];
        let p = buf.as_mut_ptr() as *mut EVENT_TRACE_PROPERTIES;
        unsafe {
            (*p).Wnode.BufferSize = size as u32;
            (*p).Wnode.Flags = WNODE_FLAG_TRACED_GUID;
            (*p).Wnode.ClientContext = 1; // QPC timestamps
            (*p).LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
            (*p).LoggerNameOffset = std::mem::size_of::<EVENT_TRACE_PROPERTIES>() as u32;
            (*p).FlushTimer = 1;
        }
        buf
    }

    fn stop_session() {
        let mut buf = props_buffer();
        let name = wide(SESSION);
        unsafe {
            ControlTraceW(CONTROLTRACE_HANDLE { Value: 0 }, name.as_ptr(), buf.as_mut_ptr() as *mut _, EVENT_TRACE_CONTROL_STOP);
        }
    }

    pub struct GameFps {
        state: FpsState,
        handle: u64,
        idle_since: Option<std::time::Instant>,
    }

    impl GameFps {
        pub fn new() -> Option<GameFps> {
            Some(GameFps { state: FpsState::Off, handle: 0, idle_since: None })
        }

        pub fn state(&self) -> FpsState {
            self.state
        }

        /// Starts the session while an FPS readout is visible; stops it 5 s after nothing needs it.
        pub fn tick(&mut self, wanted: bool) {
            if wanted {
                self.idle_since = None;
                if self.state == FpsState::Off {
                    self.state = self.start();
                }
            } else if self.state == FpsState::Running {
                let since = *self.idle_since.get_or_insert_with(std::time::Instant::now);
                if since.elapsed().as_secs() >= 5 {
                    self.stop();
                }
            }
        }

        fn start(&mut self) -> FpsState {
            if !crate::platform::is_elevated() {
                return FpsState::NeedsAdmin;
            }
            stop_session(); // a stale session from a crashed run
            let mut buf = props_buffer();
            let name = wide(SESSION);
            let mut handle = CONTROLTRACE_HANDLE { Value: 0 };
            unsafe {
                let r = StartTraceW(&mut handle, name.as_ptr(), buf.as_mut_ptr() as *mut _);
                if r == ERROR_ACCESS_DENIED {
                    return FpsState::NeedsAdmin;
                }
                if r != ERROR_SUCCESS {
                    return FpsState::Unavailable;
                }
                let r = EnableTraceEx2(handle, &DXGI, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_INFORMATION as u8, 0, 0, 0, std::ptr::null());
                if r != ERROR_SUCCESS {
                    stop_session();
                    return FpsState::Unavailable;
                }
            }
            self.handle = handle.Value;
            std::thread::Builder::new()
                .name("cadence-fps".into())
                .spawn(move || unsafe {
                    let mut name = wide(SESSION);
                    let mut log: EVENT_TRACE_LOGFILEW = std::mem::zeroed();
                    log.LoggerName = name.as_mut_ptr();
                    log.Anonymous1.ProcessTraceMode =
                        PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_RAW_TIMESTAMP;
                    log.Anonymous2.EventRecordCallback = Some(on_event);
                    let h = OpenTraceW(&mut log);
                    if h.Value == u64::MAX {
                        return;
                    }
                    ProcessTrace(&h, 1, std::ptr::null(), std::ptr::null());
                    CloseTrace(h);
                })
                .ok();
            FpsState::Running
        }

        fn stop(&mut self) {
            stop_session();
            presents().lock().clear();
            self.state = FpsState::Off;
            self.idle_since = None;
        }

        pub fn foreground_fps(&self) -> Option<f64> {
            if self.state != FpsState::Running {
                return None;
            }
            let mut pid = 0u32;
            unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut pid) };
            let now = qpc();
            let freq = qpf();
            let map = presents().lock();
            let q = map.get(&pid)?;
            let n = q.iter().filter(|t| **t > now - freq).count();
            Some(n as f64)
        }
    }

    impl Drop for GameFps {
        fn drop(&mut self) {
            if self.state == FpsState::Running {
                stop_session();
            }
        }
    }
}
