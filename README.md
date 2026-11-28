# Cadence — precision auto clicker with in-game HUD

Built for Roblox / Blade Ball.

## ⭐ Recommended: Cadence 2 (native Rust, Windows + Linux)

| | Windows 10/11 | Linux Mint / Ubuntu |
|---|---|---|
| Get it | [`Cadence-2.0.0-Windows.zip`](https://github.com/lololyeye/cadence/releases/latest): unzip, double-click `Cadence.exe`, nothing to install (no Visual C++ runtime needed) | [`cadence_2.0.0_amd64.deb`](https://github.com/lololyeye/cadence/releases/latest): `sudo apt install ./cadence_2.0.0_amd64.deb` |
| Source | [`rust/`](rust) | same code |

The engine runs on a real-time thread with a competition mode that catches up missed clicks. It also counts the clicks the OS actually received. Tested at 300 CPS with every core saturated: 900/900 clicks in 3 s. End to end on X11: 1870 sent, 1870 received. Details in [rust/README.md](rust/README.md).

## Previous editions (kept for reference)

| | Windows | Linux (Mint) |
|---|---|---|
| Folder | [`src/`](src) | [`linux/`](linux) |
| Tech | .NET 10 / WPF | Python 3 + GTK 3 |
| Get it | build from source (below) | build with `linux/packaging/build-deb.sh` |
| Docs | below | [linux/README.md](linux/README.md) |

Installing the 2.0 .deb replaces the 1.3 Python package automatically (same package name).

---

# Previous Windows edition (.NET)

## Run

```
dotnet run --project src/Cadence
```

Release build (framework-dependent single exe, needs the .NET 10 Desktop Runtime):

```
dotnet publish src/Cadence -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Built-in profiles

| Profile | Rate | Humanize | Press |
|---|---|---|---|
| Legit | 11 CPS | ±25 % | 18 ms |
| Mid Legit | 28 CPS | ±14 % | 6 ms |
| Ultra Hard | 100 CPS (10 ms interval) | off | instant |

Rates go from 1 to 1000 CPS. Roblox samples input once per rendered frame, so the game registers at most about one click per frame regardless of the rate sent, and flooding it far beyond that can crash the client. The **anti-crash limit** (on by default, 120 CPS) caps the real rate; turn it off only for other targets.

## Language

English and French. "Automatic" (default) follows the Windows display language; change it under Settings → General. Switching is live.

## Game FPS

The HUD / Performance FPS is the focused game's real frame rate, measured from the DXGI Present events Windows emits for each frame (the PresentMon technique: a read-only ETW session, nothing injected). Windows only allows that for administrators: without elevation the readout shows "—" and the Performance page offers **Restart as admin**.

## Default shortcuts

| Action | Key |
|---|---|
| Start / stop (per profile) | F6 |
| Emergency stop | End |
| Show / hide HUD | Ctrl + Shift + O |
| Edit (move/resize) HUD in-game | Ctrl + Shift + H |

All are rebindable (keyboard, or middle / side mouse buttons for activation). Shortcuts never block the key from reaching the game.

## Architecture (Windows)

```
src/Cadence
├─ Engine/      ClickEngine (dedicated thread, high-res waitable timer, absolute schedule),
│               InputSender (SendInput), ForegroundGate (never clicks Cadence itself; optional game-only mode)
├─ Input/       GlobalInputHook (LL keyboard/mouse hooks on their own message-loop thread), Hotkey
├─ Stats/       ClickStats (lock-light ring buffer), ProcessMetrics (kernel CPU/memory), GameFrameRate (ETW)
├─ Overlay/     HudWindow (topmost, no-activate, click-through layered window), HudView, GIF decoder
├─ Services/    AppController (composition root, adaptive sampler), HudController (placement, multi-monitor), LiveStats
├─ Settings/    JSON persistence (%APPDATA%\Cadence), profiles, Start-with-Windows (HKCU Run key)
├─ Shell/       Tray icon (Shell_NotifyIcon), DWM effects (acrylic, blur), monitor enumeration
├─ Controls/    Gauge ring, sparkline, number box, hotkey recorder, colour picker, animated number/image
└─ UI/          Main window + Dashboard / Performance / HUD / Settings pages
tests/Cadence.Harness   timing accuracy, stats estimator, GIF decoding, off-screen UI snapshots
```

Performance notes: the click thread sleeps on a kernel event when idle (0 % CPU); the statistics sampler only
runs while a window or the HUD is on screen (10 Hz while clicking, 2 Hz idle); the game FPS session only runs
while an FPS readout is visible; the HUD window only exists while enabled.

Run the checks (never sends input or steals focus):

```
dotnet run --project tests/Cadence.Harness -- all
```

## Fair use

Cadence only emits standard input (SendInput on Windows, XTest on Linux), like a physical mouse or keyboard. It does not read or modify game
memory, inject code, or interact with anti-cheat. Follow the rules of the games and servers you play on.
