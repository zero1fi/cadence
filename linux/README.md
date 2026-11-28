# Cadence for Linux (Linux Mint / X11)

The Linux edition of Cadence: same click engine, same three profiles, same HUD idea, rebuilt
natively with Python 3 + GTK 3 for Linux Mint (Cinnamon). No compilation, no pip packages:
everything it needs ships with Mint.

## Install

**Easiest — one file:** build `cadence_1.3.0_all.deb` with `packaging/build-deb.sh` (it lands in
`dist/linux/`), double-click it and press **Install Package**. Mint's package
installer pulls the few dependencies by itself. Or in a terminal:

```bash
sudo apt install ./cadence_1.3.0_all.deb
```

Then start **Cadence** from the menu. Uninstall: `sudo apt remove cadence`.
Rebuild the package: `bash packaging/build-deb.sh` (needs `dpkg-deb`, present on any Debian/Ubuntu/Mint).

Cadence does **not** need to be a Flatpak to work with Sober: it sends clicks through the X
server to whatever window is focused, sandboxed or not.

**From source (no root):**

```bash
git clone <this repo> cadence && cd cadence/linux
./install.sh
```

Then start **Cadence** from the menu (or run `cadence`). The installer is per-user
(`~/.local/share/cadence`, a launcher in `~/.local/bin`, a menu entry); it only asks for `sudo`
if a system package is missing (`python3-gi`, `python3-gi-cairo`, `gir1.2-gtk-3.0`, `libxtst6`).

Run without installing: `python3 -m cadence` from this folder. Remove: `./uninstall.sh`
(`--purge` also deletes the settings in `~/.config/cadence`).

## Roblox on Linux

Roblox runs on Linux through **Sober** (`flatpak install flathub org.vinegarhq.Sober`).
Cadence clicks whatever window is focused, so it works with Sober like with any other game.
To make it click *only* inside the game, enable **Targeting → Only click inside the game** —
the default target is `sober` (matched against the focused window's process name and class).

## Requirements & limits

| | |
|---|---|
| Session | **X11** (the default Cinnamon session on Mint). Wayland forbids apps from sending or watching global input, so choose "Cinnamon" rather than a Wayland session at login. |
| Tray | XApp status icon (Mint), Ayatana AppIndicator or GtkStatusIcon — whichever exists. |
| HUD | Always on top, click-through, works over fullscreen games. Transparency needs the compositor (on by default in Cinnamon); without it the HUD is an opaque box. |
| Game FPS | Not available: Linux does not let one app read another app's frame rate. Use MangoHud in Sober: `flatpak override --user --env=MANGOHUD=1 org.vinegarhq.Sober`. |
| Blur | GTK on X11 cannot blur what is behind a window; the dashboard uses an animated colour backdrop with glass panels instead. |

## Built-in profiles

| Profile | Rate | Humanize | Press |
|---|---|---|---|
| Legit | 11 CPS | ±25 % | 18 ms |
| Mid Legit | 28 CPS | ±14 % | 6 ms |
| Ultra Hard | 100 CPS | off | instant |

Rates go from 1 to 1000 CPS. The **anti-crash limit** (on by default, 120 CPS) caps the real
rate, because Roblox reads at most one click per frame and flooding it can crash the client.

## Shortcuts

| Action | Default |
|---|---|
| Start / stop (per profile, toggle or hold) | F6 |
| Emergency stop | End |
| Show / hide HUD | Ctrl + Shift + O |
| Move / resize the HUD in game | Ctrl + Shift + H (drag it, scroll over it to resize) |

All rebindable, including middle / side mouse buttons. Shortcuts are **observed, never
grabbed**: the key still reaches the game.

## How it works

```
cadence/
├─ x11.py       ctypes bindings: XTest (input), XInput2 raw events (global shortcuts), focused window → process
├─ engine.py    click thread: absolute timeline, 1 ns timer slack, first click sent the instant it wakes
├─ hotkeys.py   shortcut model + listener (sub-millisecond detection, no auto-repeat)
├─ stats.py     ring buffer of click times, /proc CPU & memory
├─ settings.py  ~/.config/cadence/settings.json (atomic writes), profiles, presets, anti-crash limit
├─ i18n.py      English / French, follows the session locale ("Automatic")
├─ hud.py       override-redirect overlay, empty input shape (click-through), themes, GIF/PNG image
├─ ui.py        main window (Dashboard / Performance / HUD / Settings), widgets.py (ring, sparkline…)
├─ tray.py      XApp / AppIndicator / GtkStatusIcon
└─ app.py       composition root
```

Measured on an isolated X server (`tests/harness.py`): 1000 CPS held at 1000.1 CPS, first click
≈ 2–3 ms after start, shortcut detection ≈ 0.3 ms.

## Tests

```bash
python3 -m unittest discover tests -p 'test_*.py'          # pure logic
Xvfb :77 & DISPLAY=:77 XDG_CONFIG_HOME=$(mktemp -d) python3 tests/harness.py all /tmp/shots
```

The harness sends real XTest input, so it refuses to run on `:0` — always point it at a
throwaway Xvfb display.

## Fair use

Cadence only emits standard X11 input, exactly like a physical mouse or keyboard. It does not
read or modify game memory, inject code, or interact with anti-cheat. Follow the rules of the
games and servers you play on.
