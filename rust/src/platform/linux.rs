//! Linux (X11): XTest output, XInput2 raw-event shortcuts, EWMH focused window.
//! Pure-Rust X11 protocol (x11rb): no libX11 headers needed to build, nothing to install to run.

use super::{key_from_keysym, keysym_from_key, ProcessMetrics, RawEvent, Sink};
use crate::hotkey::{Modifier, MouseButton};
use parking_lot::{Condvar, Mutex};
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::OnceLock;
use std::time::{Duration, Instant};
use x11rb::connection::Connection;
use x11rb::protocol::xinput::{self, ConnectionExt as _};
use x11rb::protocol::xproto::{self, AtomEnum, ConnectionExt as _};
use x11rb::protocol::xtest::ConnectionExt as _;
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;

fn connect() -> Option<(RustConnection, u32)> {
    let (conn, screen) = x11rb::connect(None).ok().or_else(connect_abstract)?;
    let root = conn.setup().roots.get(screen)?.root;
    Some((conn, root))
}

/// Fallback for servers that only listen on the Linux abstract socket "@/tmp/.X11-unix/X<n>"
/// (x11rb only tries the filesystem path).
fn connect_abstract() -> Option<(RustConnection, usize)> {
    use std::os::linux::net::SocketAddrExt;
    let display = std::env::var("DISPLAY").ok()?;
    let rest = display.strip_prefix(':')?;
    let (num, screen) = rest.split_once('.').unwrap_or((rest, "0"));
    let num: u32 = num.parse().ok()?;
    let screen: usize = screen.parse().unwrap_or(0);
    let addr = std::os::unix::net::SocketAddr::from_abstract_name(format!("/tmp/.X11-unix/X{num}")).ok()?;
    let stream = std::os::unix::net::UnixStream::connect_addr(&addr).ok()?;
    let (stream, _peer) = x11rb::rust_connection::DefaultStream::from_unix_stream(stream).ok()?;
    let conn = RustConnection::connect_to_stream(stream, screen).ok()?;
    Some((conn, screen))
}

pub fn x11_available() -> bool {
    connect().is_some()
}

pub fn is_wayland() -> bool {
    std::env::var("XDG_SESSION_TYPE").map(|v| v.eq_ignore_ascii_case("wayland")).unwrap_or(false)
}

// ── Signal: condvar + spin tail ─────────────────────────────────────────────

pub struct Signal {
    flag: AtomicBool,
    lock: Mutex<()>,
    cv: Condvar,
}

impl Signal {
    pub fn new() -> Signal {
        Signal { flag: AtomicBool::new(false), lock: Mutex::new(()), cv: Condvar::new() }
    }

    pub fn set(&self) {
        self.flag.store(true, Ordering::Release);
        let _g = self.lock.lock();
        self.cv.notify_all();
    }

    pub fn wait(&self, deadline: Option<Instant>, spin: Duration) -> bool {
        loop {
            if self.flag.swap(false, Ordering::AcqRel) {
                return true;
            }
            let Some(deadline) = deadline else {
                let mut g = self.lock.lock();
                if !self.flag.load(Ordering::Acquire) {
                    self.cv.wait(&mut g);
                }
                continue;
            };
            let now = Instant::now();
            if now >= deadline {
                return false;
            }
            if deadline - now <= spin {
                while Instant::now() < deadline {
                    if self.flag.load(Ordering::Acquire) {
                        return self.flag.swap(false, Ordering::AcqRel);
                    }
                    std::hint::spin_loop();
                }
                return false;
            }
            let mut g = self.lock.lock();
            if !self.flag.load(Ordering::Acquire) {
                self.cv.wait_until(&mut g, deadline - spin);
            }
        }
    }
}

// ── Keyboard mapping (keysym ↔ keycode) ─────────────────────────────────────

struct Keymap {
    to_code: HashMap<u32, u8>,
    to_sym: HashMap<u8, u32>,
}

fn load_keymap(conn: &RustConnection) -> Keymap {
    let setup = conn.setup();
    let (min, max) = (setup.min_keycode, setup.max_keycode);
    let mut km = Keymap { to_code: HashMap::new(), to_sym: HashMap::new() };
    if let Ok(Ok(reply)) = conn.get_keyboard_mapping(min, max - min + 1).map(|c| c.reply()) {
        let per = reply.keysyms_per_keycode as usize;
        for (i, chunk) in reply.keysyms.chunks(per.max(1)).enumerate() {
            let code = min + i as u8;
            if let Some(&sym) = chunk.first() {
                if sym != 0 {
                    km.to_sym.insert(code, sym);
                }
            }
            for &sym in chunk.iter().take(2) {
                if sym != 0 {
                    km.to_code.entry(sym).or_insert(code);
                }
            }
        }
    }
    km
}

fn keymap() -> &'static Keymap {
    static KM: OnceLock<Keymap> = OnceLock::new();
    KM.get_or_init(|| match connect() {
        Some((c, _)) => load_keymap(&c),
        None => Keymap { to_code: HashMap::new(), to_sym: HashMap::new() },
    })
}

/// Platform key code for the "keyboard key" output (an X keycode on Linux).
pub fn key_code(key: egui::Key) -> Option<u32> {
    let sym = keysym_from_key(key)?;
    keymap().to_code.get(&sym).map(|c| *c as u32)
}

// ── Synthetic input (XTest) ─────────────────────────────────────────────────

pub struct Injector {
    conn: Option<(RustConnection, u32)>,
}

/// Keycode Cadence itself is typing (0 = none). Only that key is ignored when it comes back
/// through XTEST, so virtual keyboards, remappers and xdotool still trigger shortcuts.
static OWN_KEY: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);

fn x_button(b: MouseButton) -> u8 {
    match b {
        MouseButton::Left => 1,
        MouseButton::Middle => 2,
        MouseButton::Right => 3,
        MouseButton::X1 => 8,
        MouseButton::X2 => 9,
    }
}

impl Injector {
    pub fn new() -> Injector {
        Injector { conn: connect() }
    }

    fn fake(&self, kind: u8, detail: u8, flush: bool) {
        if let Some((c, root)) = &self.conn {
            let _ = c.xtest_fake_input(kind, detail, 0, *root, 0, 0, 0);
            if flush {
                let _ = c.flush();
            }
        }
    }

    /// Press + release written in one flush: the server processes them back to back.
    pub fn click(&mut self, b: MouseButton) {
        let d = x_button(b);
        self.fake(xproto::BUTTON_PRESS_EVENT, d, false);
        self.fake(xproto::BUTTON_RELEASE_EVENT, d, true);
    }
    pub fn button(&mut self, b: MouseButton, down: bool) {
        let kind = if down { xproto::BUTTON_PRESS_EVENT } else { xproto::BUTTON_RELEASE_EVENT };
        self.fake(kind, x_button(b), true);
    }
    pub fn key_click(&mut self, code: u32) {
        OWN_KEY.store(code, Ordering::Relaxed);
        self.fake(xproto::KEY_PRESS_EVENT, code as u8, false);
        self.fake(xproto::KEY_RELEASE_EVENT, code as u8, true);
    }
    pub fn key(&mut self, code: u32, down: bool) {
        OWN_KEY.store(code, Ordering::Relaxed);
        let kind = if down { xproto::KEY_PRESS_EVENT } else { xproto::KEY_RELEASE_EVENT };
        self.fake(kind, code as u8, true);
    }
}

// ── Focused window → process ────────────────────────────────────────────────

pub struct ForegroundProbe {
    conn: Option<(RustConnection, u32)>,
    atoms: HashMap<&'static str, u32>,
    last: (u32, u32, String),
    names: HashMap<u32, String>,
}

impl ForegroundProbe {
    pub fn new() -> Self {
        Self { conn: connect(), atoms: HashMap::new(), last: (0, 0, String::new()), names: HashMap::new() }
    }

    fn atom(&mut self, name: &'static str) -> u32 {
        if let Some(a) = self.atoms.get(name) {
            return *a;
        }
        let a = self
            .conn
            .as_ref()
            .and_then(|(c, _)| c.intern_atom(false, name.as_bytes()).ok()?.reply().ok())
            .map(|r| r.atom)
            .unwrap_or(0);
        self.atoms.insert(name, a);
        a
    }

    fn prop32(&mut self, window: u32, name: &'static str) -> Option<u32> {
        let atom = self.atom(name);
        let (c, _) = self.conn.as_ref()?;
        let r = c.get_property(false, window, atom, AtomEnum::ANY, 0, 1).ok()?.reply().ok()?;
        let v = r.value32()?.next();
        v
    }

    pub fn query(&mut self) -> (u32, String) {
        let Some(root) = self.conn.as_ref().map(|(_, r)| *r) else { return (0, String::new()) };
        let window = self.prop32(root, "_NET_ACTIVE_WINDOW").unwrap_or(0);
        if window == self.last.0 && window != 0 {
            return (self.last.1, self.last.2.clone());
        }
        if window == 0 {
            return (0, String::new());
        }
        let pid = self.prop32(window, "_NET_WM_PID").unwrap_or(0);
        let class = self
            .conn
            .as_ref()
            .and_then(|(c, _)| c.get_property(false, window, AtomEnum::WM_CLASS, AtomEnum::STRING, 0, 256).ok()?.reply().ok())
            .map(|r| String::from_utf8_lossy(&r.value).replace('\0', " "))
            .unwrap_or_default();
        let comm = self
            .names
            .entry(pid)
            .or_insert_with(|| std::fs::read_to_string(format!("/proc/{pid}/comm")).map(|s| s.trim().to_string()).unwrap_or_default())
            .clone();
        let identity = format!("{comm} {class}").to_lowercase();
        self.last = (window, pid, identity.clone());
        (pid, identity)
    }
}

// ── Scheduling ──────────────────────────────────────────────────────────────

pub struct ThreadBoost {
    compete: Option<bool>,
}

impl ThreadBoost {
    pub fn new() -> ThreadBoost {
        // Timer slack 50 µs → 1 ns: sleeps end when asked.
        unsafe { libc::prctl(libc::PR_SET_TIMERSLACK, 1, 0, 0, 0) };
        ThreadBoost { compete: None }
    }

    pub fn apply(&mut self, compete: bool) {
        if self.compete == Some(compete) {
            return;
        }
        self.compete = Some(compete);
        unsafe {
            if compete {
                // Real-time FIFO when the user allows it (rtkit / CAP_SYS_NICE); otherwise the best nice level we may set.
                let param = libc::sched_param { sched_priority: 20 };
                if libc::sched_setscheduler(0, libc::SCHED_FIFO, &param) != 0 {
                    libc::setpriority(libc::PRIO_PROCESS, libc::gettid() as u32, -10);
                }
            } else {
                let param = libc::sched_param { sched_priority: 0 };
                libc::sched_setscheduler(0, libc::SCHED_OTHER, &param);
            }
        }
    }

    pub fn relax(&mut self) {
        self.apply(false);
    }
}

pub fn set_process_priority(_high: bool) {}

pub fn timer_description() -> &'static str {
    "clock_nanosleep, 1 ns timer slack"
}

// ── XInput2 raw-event listener ──────────────────────────────────────────────

fn modifier_of(sym: u32) -> Option<Modifier> {
    match sym {
        0xFFE3 | 0xFFE4 => Some(Modifier::Ctrl),
        0xFFE1 | 0xFFE2 => Some(Modifier::Shift),
        0xFFE9 | 0xFFEA | 0xFFE7 | 0xFFE8 => Some(Modifier::Alt),
        0xFFEB | 0xFFEC => Some(Modifier::Super),
        _ => None,
    }
}

fn mouse_of(detail: u32) -> Option<MouseButton> {
    match detail {
        1 => Some(MouseButton::Left),
        2 => Some(MouseButton::Middle),
        3 => Some(MouseButton::Right),
        8 => Some(MouseButton::X1),
        9 => Some(MouseButton::X2),
        _ => None, // 4–7 are scroll steps
    }
}

/// Starts the input listener thread. `show` runs when a second instance asks to be shown.
pub fn start_listener(sink: Sink, show: Box<dyn Fn() + Send>) -> Result<(), String> {
    start_instance_server(show);
    let (conn, root) = connect().ok_or("cannot open the X display")?;
    let v = conn
        .xinput_xi_query_version(2, 2)
        .map_err(|e| e.to_string())?
        .reply()
        .map_err(|e| e.to_string())?;
    if (v.major_version, v.minor_version) < (2, 1) {
        return Err("XInput 2.1 required".into());
    }
    let mut synthetic: HashSet<u16> = HashSet::new();
    if let Ok(Ok(r)) = conn.xinput_xi_query_device(xinput::Device::ALL).map(|c| c.reply()) {
        for info in r.infos {
            if String::from_utf8_lossy(&info.name).contains("XTEST") {
                synthetic.insert(info.deviceid);
            }
        }
    }
    let mask = xinput::XIEventMask::RAW_KEY_PRESS
        | xinput::XIEventMask::RAW_KEY_RELEASE
        | xinput::XIEventMask::RAW_BUTTON_PRESS
        | xinput::XIEventMask::RAW_BUTTON_RELEASE;
    conn.xinput_xi_select_events(root, &[xinput::EventMask { deviceid: xinput::Device::ALL_MASTER.into(), mask: vec![mask] }])
        .map_err(|e| e.to_string())?
        .check()
        .map_err(|e| e.to_string())?;
    let km = load_keymap(&conn);
    std::thread::Builder::new()
        .name("cadence-input".into())
        .spawn(move || loop {
            let Ok(event) = conn.wait_for_event() else { return };
            let (kind, detail, source, repeat) = match &event {
                Event::XinputRawKeyPress(e) => (0, e.detail, e.sourceid, e.flags.contains(xinput::KeyEventFlags::KEY_REPEAT)),
                Event::XinputRawKeyRelease(e) => (1, e.detail, e.sourceid, false),
                Event::XinputRawButtonPress(e) => (2, e.detail, e.sourceid, false),
                Event::XinputRawButtonRelease(e) => (3, e.detail, e.sourceid, false),
                _ => continue,
            };
            let injected = synthetic.contains(&source);
            match kind {
                0 | 1 => {
                    if repeat || (injected && detail == OWN_KEY.load(Ordering::Relaxed)) {
                        continue;
                    }
                    let sym = km.to_sym.get(&(detail as u8)).copied().unwrap_or(0);
                    sink(RawEvent::Key { key: key_from_keysym(sym), modifier: modifier_of(sym), down: kind == 0 });
                }
                _ => {
                    if let Some(button) = mouse_of(detail) {
                        sink(RawEvent::Mouse { button, down: kind == 2, injected });
                    }
                }
            }
        })
        .map_err(|e| e.to_string())?;
    Ok(())
}

// ── Single instance (abstract unix socket) ──────────────────────────────────

fn instance_addr() -> std::io::Result<std::os::unix::net::SocketAddr> {
    use std::os::linux::net::SocketAddrExt;
    let uid = unsafe { libc::getuid() };
    std::os::unix::net::SocketAddr::from_abstract_name(format!("cadence-rs-{uid}").as_bytes())
}

static SERVER: OnceLock<std::os::unix::net::UnixListener> = OnceLock::new();

pub fn single_instance(_wait_for_pid: Option<u32>) -> bool {
    let Ok(addr) = instance_addr() else { return true };
    match std::os::unix::net::UnixListener::bind_addr(&addr) {
        Ok(l) => {
            let _ = SERVER.set(l);
            true
        }
        Err(_) => {
            // Another instance owns the name: ask it to show its window.
            let _ = std::os::unix::net::UnixStream::connect_addr(&addr);
            false
        }
    }
}

fn start_instance_server(show: Box<dyn Fn() + Send>) {
    let Some(listener) = SERVER.get() else { return };
    let Ok(listener) = listener.try_clone() else { return };
    let _ = std::thread::Builder::new().name("cadence-instance".into()).spawn(move || {
        for conn in listener.incoming() {
            if conn.is_ok() {
                show();
            }
        }
    });
}

// ── Process / desktop integration ───────────────────────────────────────────

pub fn process_metrics() -> ProcessMetrics {
    let mut m = ProcessMetrics::default();
    if let Ok(stat) = std::fs::read_to_string("/proc/self/stat") {
        if let Some(rest) = stat.rsplit_once(')').map(|(_, r)| r) {
            let f: Vec<&str> = rest.split_whitespace().collect();
            let tick = unsafe { libc::sysconf(libc::_SC_CLK_TCK) }.max(1) as f64;
            let num = |i: usize| f.get(i).and_then(|v| v.parse::<f64>().ok()).unwrap_or(0.0);
            m.cpu_seconds = (num(11) + num(12)) / tick;
            m.threads = num(17) as u32;
        }
    }
    if let Ok(statm) = std::fs::read_to_string("/proc/self/statm") {
        let pages: u64 = statm.split_whitespace().nth(1).and_then(|v| v.parse().ok()).unwrap_or(0);
        m.rss_bytes = pages * unsafe { libc::sysconf(libc::_SC_PAGESIZE) }.max(4096) as u64;
    }
    m
}

fn desktop_quote(s: &str) -> String {
    format!("\"{}\"", s.replace('\\', "\\\\").replace('"', "\\\"").replace('`', "\\`").replace('$', "\\$"))
}

pub fn set_autostart(enabled: bool) {
    let base = std::env::var_os("XDG_CONFIG_HOME")
        .map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| std::path::PathBuf::from(h).join(".config")));
    let Some(base) = base else { return };
    let path = base.join("autostart").join("cadence.desktop");
    if enabled {
        let exe = std::env::current_exe().map(|p| p.display().to_string()).unwrap_or_else(|_| "cadence".into());
        let text = format!(
            "[Desktop Entry]\nType=Application\nName=Cadence\nExec={} --tray\nIcon=cadence\nTerminal=false\nX-GNOME-Autostart-enabled=true\nX-GNOME-Autostart-Delay=3\n",
            desktop_quote(&exe)
        );
        let _ = std::fs::create_dir_all(path.parent().unwrap());
        let _ = std::fs::write(path, text);
    } else {
        let _ = std::fs::remove_file(path);
    }
}

pub fn autostart_path() -> Option<std::path::PathBuf> {
    let base = std::env::var_os("XDG_CONFIG_HOME")
        .map(std::path::PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| std::path::PathBuf::from(h).join(".config")))?;
    Some(base.join("autostart").join("cadence.desktop"))
}

pub fn open_folder(path: &std::path::Path) {
    let _ = std::fs::create_dir_all(path);
    let _ = std::process::Command::new("xdg-open").arg(path).spawn();
}

pub fn restart_as_admin() -> bool {
    false
}

pub fn is_elevated() -> bool {
    false
}

pub fn window_id(handle: raw_window_handle::RawWindowHandle) -> isize {
    match handle {
        raw_window_handle::RawWindowHandle::Xlib(h) => h.window as isize,
        raw_window_handle::RawWindowHandle::Xcb(h) => h.window.get() as isize,
        _ => 0,
    }
}

pub fn show_window(id: isize) {
    if id == 0 {
        return;
    }
    let Some((c, root)) = connect() else { return };
    let w = id as u32;
    let _ = c.map_window(w);
    // Ask the window manager to raise and focus it (EWMH _NET_ACTIVE_WINDOW, source = pager).
    if let Ok(Ok(atom)) = c.intern_atom(false, b"_NET_ACTIVE_WINDOW").map(|r| r.reply()) {
        let ev = xproto::ClientMessageEvent::new(32, w, atom.atom, [2u32, 0, 0, 0, 0]);
        let _ = c.send_event(
            false,
            root,
            xproto::EventMask::SUBSTRUCTURE_REDIRECT | xproto::EventMask::SUBSTRUCTURE_NOTIFY,
            ev,
        );
    }
    let _ = c.flush();
}

pub fn hide_window(id: isize) {
    if id == 0 {
        return;
    }
    if let Some((c, _)) = connect() {
        let _ = c.unmap_window(id as u32);
        let _ = c.flush();
    }
}

pub fn system_fonts() -> Vec<(String, String)> {
    let pairs = [
        ("/usr/share/fonts/truetype/ubuntu/Ubuntu-R.ttf", "/usr/share/fonts/truetype/ubuntu/Ubuntu-B.ttf"),
        ("/usr/share/fonts/truetype/ubuntu/Ubuntu[wdth,wght].ttf", "/usr/share/fonts/truetype/ubuntu/Ubuntu[wdth,wght].ttf"),
        ("/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf"),
        ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
        ("/usr/share/fonts/TTF/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf"),
    ];
    pairs.iter().map(|(a, b)| (a.to_string(), b.to_string())).collect()
}

pub fn display_info() -> String {
    std::env::var("XDG_SESSION_TYPE").map(|s| s.to_uppercase()).unwrap_or_else(|_| "X11".into())
}

/// Keeps the HUD (an override-redirect window, which no window manager restacks) above
/// everything, fullscreen games included. Finds it once by title, then raises it.
pub fn keep_on_top(title: &str) {
    static STATE: OnceLock<Mutex<Option<(RustConnection, u32, u32)>>> = OnceLock::new();
    let cell = STATE.get_or_init(|| Mutex::new(connect().map(|(c, root)| (c, root, 0))));
    let mut guard = cell.lock();
    let Some((conn, root, hud)) = guard.as_mut() else { return };
    if *hud != 0 {
        let ok = conn
            .configure_window(*hud, &xproto::ConfigureWindowAux::new().stack_mode(xproto::StackMode::ABOVE))
            .ok()
            .and_then(|c| c.check().ok())
            .is_some();
        if ok {
            return;
        }
        *hud = 0; // window was recreated
    }
    let Some(tree) = conn.query_tree(*root).ok().and_then(|c| c.reply().ok()) else { return };
    for w in tree.children.iter().rev() {
        let name = conn
            .get_property(false, *w, AtomEnum::WM_NAME, AtomEnum::ANY, 0, 64)
            .ok()
            .and_then(|c| c.reply().ok())
            .map(|r| r.value)
            .unwrap_or_default();
        if name == title.as_bytes() {
            *hud = *w;
            let _ = conn.configure_window(*w, &xproto::ConfigureWindowAux::new().stack_mode(xproto::StackMode::ABOVE));
            let _ = conn.flush();
            return;
        }
    }
}
