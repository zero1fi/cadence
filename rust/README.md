# Cadence 2 — native Rust edition (Windows + Linux)

One Rust codebase builds both the Windows exe and the Linux (X11) binary. It replaces the
.NET and Python editions: same features and settings, but a much tighter click engine.

## Download

Files are on the [releases page](https://github.com/lololyeye/cadence/releases/latest).

| | File | How |
|---|---|---|
| Windows 10/11 x64 | `Cadence-2.0.0-Windows.zip` | unzip, double-click `Cadence.exe` (static C runtime: no Visual C++ Redistributable needed) |
| Linux Mint / Ubuntu / Debian | `cadence_2.0.0_amd64.deb` | `sudo apt install ./cadence_2.0.0_amd64.deb` |
| Other Linux (x86_64, glibc ≥ 2.31) | `cadence-2.0.0-linux-x86_64.tar.gz` | extract, run `./cadence` |

Linux needs an X11 session (Cinnamon or Xfce on Mint). Under Wayland, clicks only reach X11 apps.

## What makes the engine hold its rate

- **Dedicated click thread** on an absolute timeline (`next += interval`), so timing errors never accumulate.
- **Competition mode** (on in the Ultra profile):
  - the click thread gets real-time priority (Windows: MMCSS "Games" + TIME_CRITICAL; Linux: SCHED_FIFO, or nice −10 as a fallback);
  - each wait ends with a 250 µs spin instead of trusting the OS scheduler;
  - power throttling is disabled.
- **Catch-up**: if the system stalls (another macro, the game loading), missed clicks are sent as soon as the thread runs again, up to 4 intervals. Beyond that the timeline resyncs instead of bursting.
- **Atomic clicks**: down and up go out in one `SendInput` batch on Windows or one XTest flush on Linux, so nothing can slip between them.
- **Delivered CPS / Lost clicks** (Performance page): clicks are counted a second time from the OS raw input stream, independently of the engine. It is proof, not an estimate.
- **Idle cost**: the thread sleeps on a kernel event while stopped. The animated UI pauses whenever Cadence is not focused.

Measured benchmark: 300 CPS for 3 s with no input emitted (`cargo test --release -- --ignored --nocapture bench`). The first row is an idle machine; the second has every core busy with spin threads, to simulate a rival macro plus the game.

| Load | Compete | Clicks (target 900) | Mean interval | σ | Worst gap |
|---|---|---|---|---|---|
| idle | on | 900 | 3.333 ms | 0.164 ms | 3.80 ms |
| all cores busy | on | 901 | 3.334 ms | 0.170 ms | 3.77 ms |

Linux end-to-end on an isolated X server at 300 CPS: 1870 clicks sent and 1870 received by the server, 0 lost.

**Limit to know:** Roblox reads input once per rendered frame. If two macros both send 300 CPS, the game registers at most about one click per frame for each of them. Cadence guarantees that it emits every click on time and loses none. What the game does with them depends on your FPS, ping and the server.

## Build

```
cargo build --release                       # Windows exe → target/release/cadence.exe
sh tools/build-linux.sh                     # Linux binary from Windows (cargo-zigbuild + zig)
bash packaging/build-deb.sh                 # in Linux/WSL: .deb + tar.gz into ../dist/rust
cargo test                                  # unit tests
```

The cross-build needs these one-time setup steps:

- `rustup target add x86_64-unknown-linux-gnu`
- `pip install ziglang`
- `cargo install cargo-zigbuild`

## Layout

```
src/engine.rs     click thread, timeline, competition mode, catch-up, dry-run (CADENCE_DRY_RUN=1)
src/platform/     windows.rs (SendInput, Raw Input, MMCSS, waitable timer) · linux.rs (XTest, XInput2, EWMH)
src/app.rs        state, shortcuts handled on the input thread (no UI round trip before the first click)
src/ui.rs         main window (egui)       src/hud.rs   click-through overlay
src/tray.rs       tray icon                src/fps.rs   game FPS via ETW (Windows, admin)
src/settings.rs   JSON settings (%APPDATA%\Cadence\cadence-rs.json, ~/.config/cadence/cadence-rs.json)
```

## Fair use

Cadence only sends standard input, exactly like a mouse or keyboard: SendInput on Windows, XTest on Linux.

- It never reads or writes game memory.
- It never injects code.
- It never touches anti-cheat.

Follow the rules of the games you play.
