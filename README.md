<p align="left">
  <img src="src/VisorTray/Assets/VisorTray.png" alt="VisorTray Icon" width="64" align="absmiddle" />
</p>

# VisorTray

A lightweight, native Windows dynamic visor / top-edge HUD for **Omnisearch & Quick Actions**, **Live Visor Timers**, **Now Playing** media & audio switching, **Mic/Webcam Active Indicators**, **Downloads Watcher & Temporary File Shelf**, **Clipboard History**, **Volume & Device Connect/Disconnect HUDs**, and local **Classic Outlook Calendar** integration — built with `.NET 10` WPF by **Brackley Dev** and packaged as both a per-user Windows Installer (`VisorTray-Setup.exe`) and a portable standalone `.exe`.

## Download

[![Download VisorTray Installer](https://img.shields.io/badge/Download_Installer-VisorTray--Setup.exe-0284C7?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/VisorTray/releases/latest/download/VisorTray-Setup.exe)
[![Download Portable EXE](https://img.shields.io/badge/Download_Portable-VisorTray.exe-1E293B?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/nova-jb-dev/VisorTray/releases/latest/download/VisorTray.exe)

- **Windows Installer (`VisorTray-Setup.exe`)** *(Recommended)* — installs per-user into `%LOCALAPPDATA%\Programs\VisorTray` (no admin prompt), registers in **Apps → Installed apps**, and optionally enables Windows Startup.
- **Portable Single `.exe` (`VisorTray.exe`)** — run directly with no installation.

---

## Screenshots

| Omnisearch & Live Timers (`Ctrl+Alt+K`) | Mic/Cam Indicators, Device & Downloads Peeks |
| :---: | :---: |
| ![Omnisearch & Live Timers](docs/screenshots/visor-omnisearch.png) | ![Peeks & Privacy Indicators](docs/screenshots/visor-peeks-privacy.png) |

| Compact Pill & Now Playing | Temporary File Shelf & Clipboard History |
| :---: | :---: |
| ![Now Playing](docs/screenshots/visor-now-playing.png) | ![File Shelf & Clipboard History](docs/screenshots/visor-shelf-clipboard.png) |

| Volume HUD & Outlook Calendar | Custom Tray Popout & Built-In User Guide |
| :---: | :---: |
| ![Volume HUD & Calendar](docs/screenshots/visor-calendar-volume.png) | ![Tray Popout & User Guide](docs/screenshots/tray-and-settings.png) |

---

## Privacy & Network Transparency

VisorTray is designed to be **100% local-first** with zero telemetry, zero analytics, zero cloud sync, and zero background network calls:

- **Local-first with minimal optional network checks:** Settings, app indexing, offline calculator, live timers, mic/camera detection, staged shelf files, SQLite clipboard history, media controls, volume/device HUDs, and Classic Outlook calendar access all operate strictly locally on your PC. The only optional outbound requests are:
  1. **Signed GitHub Release update check** (once a day, toggleable in Settings): checks `https://github.com/nova-jb-dev/VisorTray/releases/latest/download/release-signed.json` over HTTPS sending only `User-Agent: VisorTray` (zero personal data, OS, or PC info sent). **Updates are signed and checked before they are installed:** VisorTray verifies the ECDSA P-256 signature against embedded public keys before reading the manifest, downloads only when you click **Download update**, verifies the installer's SHA-256 hash after download and again immediately before launching on **Update and restart**, and deletes the file without running it if anything fails. Portable `.exe` copies open the release page instead of self-installing.
  2. **Explicit Omnisearch web actions:** browser navigation only occurs when you explicitly execute a web command such as `search <prompt>` or open a URL in your default browser.
  3. **Optional remote `.ics` URL:** only if you explicitly enter an `https://` calendar feed URL in Settings.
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

### Omnisearch, App Launcher & Live Visor Timers (`Ctrl+Alt+K`)
- **Keyboard-First Command Bar:** Press **`Ctrl+Alt+K`** (customizable in Settings) from any app to launch Omnisearch with instant keyboard focus (`↑`/`↓`, `Enter`, `Tab`, `Esc`).
- **Local Windows App Launcher:** Fast local fuzzy & acronym search across Start Menu shortcuts (with native icons) and installed Windows Store/UWP/MSIX apps (`shell:AppsFolder`).
- **Live Visor Timers & Countdowns:** Type natural commands like `timer 10m`, `timer 25m focus`, `timer 1h 30m`, or `timer 45s` to display a live countdown pill right inside the visor (`⏱ 09:42`, turning warm amber under 60s), manage active timers with Pause/`+5m`/Cancel, and get a completion peek with a subtle chime and `+5m` / `Dismiss`.
- **Offline Calculator, Clipboard Jump & Quick Commands:** Inline math (`24 * 7`, `15% of 240`, `sqrt(81)`), `clip <query>`, system commands (`mute`, `lock`, `privacy`, `settings`, `guide`, `shelf`), and explicit web searches (`search <prompt>`, `g <prompt>`, `yt <prompt>` with configurable Google / DuckDuckGo / Bing / Brave engine).

### Now Playing & Audio Output / Microphone Switchers
- **WinRT GSMTC Integration:** Tracks Spotify, Brave/Chrome/Edge/Firefox YouTube, VLC, Apple Music, and Windows media apps simultaneously, with smooth right-edge enter/exit transitions.
- **Compact Pill & Live Waveform:** Displays album artwork thumbnail, source badge, track title, and a 5-bar real-time WASAPI audio waveform (timer stops automatically when paused).
- **Smart Auto-Switching & Multi-Session Chips:** Automatically switches the pill to whichever app resumes playback, while letting you browse and control all active sessions in the expanded card.
- **Full Controls & Dual Audio Switchers:** Play/pause/prev/next, interactive scrub bar, volume slider, brief track-change peeks, and zero-focus-steal inline **Core Audio Output (`🎧`) and Microphone Input (`🎙`) switchers**.

### Mic / Webcam Active Indicator, Volume & Device Peeks
- **Hardware-Level Mic & Webcam Indicator:** Uses native Windows Core Audio capture sessions (`IAudioSessionManager2`) and Media Foundation (`IMFSensorActivityMonitor`) to switch the left pill dot to **green (`Cam in use`)** or **orange (`Mic in use`)** whenever Teams, Zoom, Discord, Camera, Sound Recorder, or browsers access your hardware.
- **Device Connect / Disconnect Peek:** Event-driven heads-up peek (`🎧`, `🎙`, `⌨`, `🖱`, `📷`, `🎮`, `🔌`) whenever Bluetooth headphones, microphones, keyboards, mice, or USB gear connect or disconnect.
- **Volume HUD & Charging Peek:** Event-driven Core Audio listener (`IAudioEndpointVolumeCallback`), scroll-wheel volume over the pill, and laptop plug-in/unplug charging peeks.

### Temporary File Shelf & Downloads Watcher Peek
- **Downloads Watcher Auto-Shelf Peek:** Watches your Windows `Downloads` folder (ignoring incomplete `.crdownload` / `.part` / `.tmp` files) and briefly peeks finished downloads with three clean actions: **Add to Shelf**, **Copy** (`CF_HDROP` for direct `Ctrl+V`), and **Open**.
- **Drag-to-Wake Drop Zone:** Drag one or multiple files (any file type or folder) onto the top-center visor to wake and expand the Shelf.
- **Originals Untouched:** Stages copies under `%LOCALAPPDATA%\VisorTray\shelf` preserving exact filenames, with configurable **Auto-Remove retention** (`Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days`).
- **Native Drag-Out (`CF_HDROP`):** Drag individual items — or **⇪ Drag All (N)** — straight back out into Explorer, Outlook, Teams, Slack, Discord, or browser upload inputs, alongside quick actions for **Open**, **Copy Path**, **Reveal in Explorer**, **Remove**, and **Clear All**.

### Clipboard History
- **Local SQLite Storage (`%LOCALAPPDATA%\VisorTray\clipboard.db`):** Captures text, screenshots/images, hex/RGB/HSL colour codes (with live swatches), and file drops with SHA-256 deduplication.
- **Search, Pin, Preview & One-Click Paste:** Open anytime via **`Ctrl+Alt+V`**, filter live, pin favourites (never auto-pruned), preview on hover, click to re-copy, or click **`⚡` / double-click** to paste straight back into your active app.

### Outlook Calendar ("Today / Next Meeting")
- **Local Classic Outlook COM/MAPI + Optional `.ics` Fallback:** Shows today's schedule, highlights live & next meetings, displays a compact pill countdown (`Standup · 5m` / `Standup · Now`), and fires a brief pre-meeting peek alert.
- **One-Click Join:** Automatically extracts **Microsoft Teams**, **Zoom**, **Google Meet**, and **Webex** meeting links.

### Custom System Tray Popout, User Guide & Settings
- **Stylised Tray Popout:** Left- or right-clicking the system tray icon opens a dark rounded WPF popout anchored above the tray with live status, **Expand / Collapse**, **Open Clipboard History**, **Open Omnisearch**, quick toggles, a **`?` User Guide** button, a **⚙ Settings** button, and a live update download banner (plus a pulsing green ring around the pill dot when a newer release drops).
- **Instant-Save `VisorTray Settings`:** Configure styles, idle mode, live shortcuts with conflict detection (suspending active hotkeys during capture), privacy, modules, shelf/clipboard retention, default web search engine, calendar `.ics` fallback, and **Start with Windows**.

---

## Keyboard Shortcuts

| Shortcut | Scope | Action |
| :--- | :--- | :--- |
| `Ctrl+Alt+Space` *(customizable)* | Global | Expand / collapse the visor |
| `Ctrl+Alt+K` *(customizable)* | Global | Open **Omnisearch & Quick Actions** (apps, timers, calc, web search) |
| `Ctrl+Alt+V` *(customizable)* | Global | Open visor directly to **Clipboard History** |
| `Esc` | Visor / Omnisearch | Collapse the visor |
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
| | Check for Updates | `On` | Checks GitHub Releases on launch & tray open; shows pulsing green ring on pill dot |
| **Shortcuts** | Toggle Visor | `Ctrl+Alt+Space` | Global toggle hotkey (live capture with conflict detection) |
| | Open Clipboard History | `Ctrl+Alt+V` | Global clipboard hotkey |
| | Open Omnisearch | `Ctrl+Alt+K` | Global launcher & quick actions hotkey |
| **Privacy** | Exclude from Screen Capture | `On` | Applies `WDA_EXCLUDEFROMCAPTURE` |
| | Privacy Mode | `Off` | Masks clipboard text & image previews |
| **Modules** | Now Playing / Volume HUD / Charging / Device Connect Peek / Mic & Cam Indicator / File Shelf / Downloads Watcher / Clipboard / Omnisearch / Calendar | `On` | Independently toggle each module |
| | Default Web Search Engine | `Google` | `Google`, `DuckDuckGo`, `Bing`, or `Brave Search` |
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

Pushing a version tag (`v*`, e.g. `v0.2.1`) to the public `nova-jb-dev/VisorTray` repository triggers [.github/workflows/release.yml](.github/workflows/release.yml) on `windows-latest`. The workflow validates that the tag matches the app version and has no existing release, extracts notes from [CHANGELOG.md](CHANGELOG.md), runs `dotnet test`, builds portable `VisorTray.exe` and Inno Setup 6 `VisorTray-Setup.exe`, creates a draft GitHub Release with both files attached, and honors `.github/release-style.txt` (`draft` or `live`).

## License

MIT License — Copyright (c) 2026 Brackley Dev. See [LICENSE](LICENSE).
