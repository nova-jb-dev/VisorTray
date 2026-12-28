<p align="left">
  <img src="src/VisorTray/Assets/VisorTray.png" alt="VisorTray Icon" width="64" align="absmiddle" />
</p>

# VisorTray

A lightweight, native Windows dynamic visor / top-edge HUD for **Now Playing** media controls, **Volume HUD**, **Temporary File Shelf**, **Clipboard History**, and local **Classic Outlook Calendar** integration — built with `.NET 10` WPF by **Brackley Dev** and packaged as both a per-user Windows Installer (`VisorTray-Setup.exe`) and a portable standalone `.exe`.

## Download

[![Download VisorTray Installer](https://img.shields.io/badge/Download_Installer-VisorTray--Setup.exe-0284C7?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/VisorTray/releases/latest/download/VisorTray-Setup.exe)
[![Download Portable EXE](https://img.shields.io/badge/Download_Portable-VisorTray.exe-1E293B?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/VisorTray/releases/latest/download/VisorTray.exe)

- **Windows Installer (`VisorTray-Setup.exe`)** *(Recommended)* — installs per-user into `%LOCALAPPDATA%\Programs\VisorTray` (no admin prompt), registers in **Apps → Installed apps**, and optionally enables Windows Startup.
- **Portable Single `.exe` (`VisorTray.exe`)** — run directly with no installation.

---

## Screenshots

| Compact Pill & Now Playing | Temporary File Shelf & Clipboard History |
| :---: | :---: |
| ![Now Playing](docs/screenshots/visor-now-playing.png) | ![File Shelf & Clipboard History](docs/screenshots/visor-shelf-clipboard.png) |

| Volume HUD & Outlook Calendar | Custom Tray Popout & Built-In User Guide |
| :---: | :---: |
| ![Volume HUD & Calendar](docs/screenshots/visor-calendar-volume.png) | ![Tray Popout & User Guide](docs/screenshots/tray-and-settings.png) |

---

## Privacy & Network Transparency

VisorTray is designed to be **100% local-first** with zero telemetry, zero analytics, zero cloud sync, and zero background network calls:

- **Local-first with minimal optional network checks:** Settings, staged shelf files, SQLite clipboard history, media controls, volume HUD, and Classic Outlook calendar access all operate strictly locally on your PC. The only optional outbound requests are:
  1. **GitHub Release update check** (toggleable in Settings): a lightweight check against `https://api.github.com/repos/nova-jb-dev/VisorTray/releases/latest` so the system tray popout can notify you when a newer `VisorTray-Setup.exe` is published (zero personal data sent).
  2. **Optional remote `.ics` URL:** only if you explicitly enter an `https://` calendar feed URL in Settings.
- **Classic Outlook Calendar:** Uses local late-bound COM/MAPI against an already-running Classic Outlook desktop instance — zero Microsoft Graph OAuth, zero tokens, zero internet access. (The only optional outbound HTTP request in the entire app occurs if *you explicitly configure* a remote `https://` `.ics` calendar URL in Settings.)
- **Password Manager Clipboard Exclusion:** Honors native Windows clipboard privacy formats (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0`, `Clipboard Viewer Ignore`, `ConcealedType`) so desktop password managers are never recorded.
- **Screen Capture Exclusion & Privacy Mode:** Uses `WDA_EXCLUDEFROMCAPTURE` by default so the visor stays invisible during screenshots, Teams/Zoom screen shares, and recordings, plus an instant **Privacy Mode** toggle to mask Clipboard History previews.

---

## Features

### Dynamic Visor Shell & Spring Physics
- **System-Tray & Startup App Only:** Never clutters your Windows taskbar or `Alt+Tab` (`ShowInTaskbar=False`, `WS_EX_TOOLWINDOW`, `WS_EX_NOACTIVATE`). Anchors exclusively to your **Windows primary monitor** with full `PerMonitorV2` DPI awareness.
- **Pixel-Exact Click-Through (`WM_NCHITTEST`):** Transparent space beside and below the pill passes clicks straight through to maximized browser tabs and title bars.
- **Interruptible Spring Physics (`60/120fps`):** Smooth damped-harmonic spring engine synced to `CompositionTarget.Rendering` that automatically detaches at rest (`~0%` idle CPU), plus a **Reduce Motion** snap mode.
- **Styles & Idle Modes:** Choose **Flush Top-Edge** or **Floating Capsule**, and **Compact Pill** or **Auto-Hide Edge Strip** (hover top-center to wake).
- **Fullscreen & Game Auto-Hide:** Automatically hides during fullscreen videos, games, and presentations (`SHQueryUserNotificationState` + primary-monitor borderless fullscreen detection).

### Now Playing (Spotify, YouTube, Browsers & Media Apps)
- **WinRT GSMTC Integration:** Tracks Spotify, Brave/Chrome/Edge/Firefox YouTube, VLC, Apple Music, and Windows media apps simultaneously.
- **Compact Pill & Live Waveform:** Displays album artwork thumbnail, source badge, track title, and a 5-bar real-time WASAPI audio waveform (timer stops automatically when paused).
- **Smart Auto-Switching & Multi-Session Chips:** Automatically switches the pill to whichever app resumes playback, while letting you browse and control all active sessions in the expanded card.
- **Full Controls & Audio Output Switcher:** Play/pause/prev/next, interactive scrub bar, volume slider, brief track-change peeks, and a zero-focus-steal inline **Core Audio Output Device switcher** (speakers ↔ headphones).

### Volume HUD & Charging Peek
- **Event-Driven Core Audio Listener (`IAudioEndpointVolumeCallback`):** Instantly peeks a spring-animated volume bar, icon, and percentage when using hardware volume keys, headset wheels, or the Windows mixer, auto-collapsing after ~1.5s.
- **Scroll-Wheel Volume:** Scroll directly over the pill to adjust system volume (scrolling up unmutes automatically) with zero focus steal.
- **Charging / Battery Peek (`WM_POWERBROADCAST`):** Brief plug-in/unplug peek on laptops (quiet on desktops).

### Temporary File Shelf (Drag-and-Hold)
- **Drag-to-Wake Drop Zone:** Drag one or multiple files (any file type or folder) onto the top-center visor to wake and expand the Shelf.
- **Originals Untouched:** Stages copies under `%LOCALAPPDATA%\VisorTray\shelf` preserving exact filenames, with configurable **Auto-Remove retention** (`Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days`).
- **Native Drag-Out (`CF_HDROP`):** Drag individual items — or **⇪ Drag All (N)** — straight back out into Explorer, Outlook, Teams, Slack, Discord, or browser upload inputs, alongside quick actions for **Open**, **Copy Path**, **Reveal in Explorer**, **Remove**, and **Clear All**.

### Clipboard History
- **Local SQLite Storage (`%LOCALAPPDATA%\VisorTray\clipboard.db`):** Captures text, screenshots/images, hex/RGB/HSL colour codes (with live swatches), and file drops with SHA-256 deduplication.
- **Search, Pin, Preview & One-Click Paste:** Open anytime via **`Ctrl+Alt+V`**, filter live, pin favourites (never auto-pruned), preview on hover, click to re-copy, or click **`⚡` / double-click** to paste straight back into your active app.

### Outlook Calendar ("Today / Next Meeting")
- **Local Classic Outlook COM/MAPI + Optional `.ics` Fallback:** Shows today's schedule, highlights live & next meetings, displays a compact pill countdown (`Standup · 5m` / `Standup · Now`), and fires a brief pre-meeting peek alert.
- **One-Click Join:** Automatically extracts **Microsoft Teams**, **Zoom**, **Google Meet**, and **Webex** meeting links.

### Custom System Tray Popout & Settings
- **Stylised Tray Popout:** Left- or right-clicking the system tray icon opens a dark rounded WPF popout anchored above the tray with live status, quick toggles, and a **⚙ Settings** button.
- **Instant-Save `VisorTray Settings`:** Configure styles, idle mode, live shortcuts with conflict detection, privacy, modules, shelf/clipboard retention, calendar `.ics` fallback, and **Start with Windows**.

---

## Keyboard Shortcuts

| Shortcut | Scope | Action |
| :--- | :--- | :--- |
| `Ctrl+Alt+Space` *(customizable)* | Global | Expand / collapse the visor |
| `Ctrl+Alt+V` *(customizable)* | Global | Open visor directly to **Clipboard History** |
| `Esc` | Visor Expanded | Collapse the visor |
| `Scroll Wheel` | Hovering Pill / Header | Adjust system volume directly (zero focus steal) |

---

## Settings Reference

All settings save automatically to `%APPDATA%\VisorTray\settings.json`:

| Section | Setting | Default | Description |
| :--- | :--- | :--- | :--- |
| **Appearance** | Visor Style | `Flush Top-Edge` | `Flush Top-Edge` or `Floating Capsule` |
| | Idle Mode | `Compact Pill` | `Compact Pill` or `Auto-Hide Edge Strip` |
| | Reduce Motion | `Off` | Disables spring animations and waveform motion |
| | Auto-Hide in Fullscreen | `On` | Hides visor during fullscreen video/games |
| | Start with Windows | `Off` *(On via installer task)* | Registers `VisorTray.exe --startup` in Windows Startup Apps |
| **Shortcuts** | Toggle Visor | `Ctrl+Alt+Space` | Global toggle hotkey (live capture with conflict detection) |
| | Open Clipboard History | `Ctrl+Alt+V` | Global clipboard hotkey |
| **Privacy** | Exclude from Screen Capture | `On` | Applies `WDA_EXCLUDEFROMCAPTURE` |
| | Privacy Mode | `Off` | Masks clipboard text & image previews |
| **Modules** | Now Playing / Volume HUD / Charging / File Shelf / Clipboard / Calendar | `On` | Independently toggle each module |
| | File Shelf Auto-Remove | `24 Hours` | `Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days` |
| | Clipboard Retention | `7 Days` | `Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days` (pinned items kept) |
| **Calendar** | Provider | `Classic Outlook (Local)` | `Classic Outlook (Local)`, `Local / URL .ics File`, or `Disabled` |
| | Pre-Meeting Peek Alert | `5 minutes before` | `Off`, `2m`, `5m`, `10m`, `15m` |
| | `.ics` File Path or URL | *(empty)* | Optional local `.ics` file or feed fallback |

---

## Local Data Locations

- **Settings:** `%APPDATA%\VisorTray\settings.json`
- **Clipboard SQLite DB & Images:** `%LOCALAPPDATA%\VisorTray\clipboard.db` and `%LOCALAPPDATA%\VisorTray\clipboard_images`
- **Temporary File Shelf:** `%LOCALAPPDATA%\VisorTray\shelf`
- **Crash Logs:** `%LOCALAPPDATA%\VisorTray\crash.log`

---

## Building on Windows

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows 10/11 (and optionally [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer):

```powershell
# Run tests and build portable publish\win-x64\VisorTray.exe
.\scripts\build-local.ps1

# Also build publish\installer\VisorTray-Setup.exe and launch
.\scripts\build-local.ps1 -BuildInstaller -Run
```

---

## Release Automation

Pushing to `main` (or pushing a `v*` tag / running `workflow_dispatch`) triggers [.github/workflows/release.yml](.github/workflows/release.yml) on `windows-latest`, running `dotnet test`, building portable `VisorTray.exe` and Inno Setup 6 `VisorTray-Setup.exe`, and publishing both to the latest GitHub Release.

## License

MIT License — Copyright (c) 2026 Brackley Dev. See [LICENSE](LICENSE).
