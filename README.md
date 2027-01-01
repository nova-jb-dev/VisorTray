<p align="left">
  <img src="src/VisorTray/Assets/VisorTray.png" alt="VisorTray Icon" width="64" align="absmiddle" />
</p>

# VisorTray

A lightweight, native Windows dynamic visor / top-edge HUD for **Quick Launch (Pinned Apps & Local Bookmarks)**, **Omnisearch & Live Timers**, **Scratchpad Notes**, **Now Playing** media & audio switching, **Bluetooth Battery Badges & Panel**, **Windows Notification Pulse & 3-Second Peek**, **Mic/Webcam Active Indicators**, **Downloads Watcher & Temporary File Shelf**, **Clipboard History**, **Volume & Device Peeks**, and local **Classic Outlook Calendar** integration — built with `.NET 10` WPF by **Brackley Dev** and packaged as both a per-user Windows Installer (`VisorTray-Setup.exe`) and a portable standalone `.exe`.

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

- **Local-first with minimal optional network checks:** Settings, app indexing, Chromium bookmark import, scratchpad notes, offline calculator, live timers, Bluetooth battery queries, Windows notification detection, mic/camera detection, staged shelf files, SQLite clipboard history, media controls, volume/device HUDs, and Classic Outlook calendar access all operate strictly locally on your PC. The only optional outbound requests are:
  1. **Signed GitHub Release update check** (once a day, toggleable in Settings): checks `https://github.com/nova-jb-dev/VisorTray/releases/latest/download/release-signed.json` over HTTPS sending only `User-Agent: VisorTray` (zero personal data, OS, or PC info sent). **Updates are signed and checked before they are installed:** VisorTray verifies the ECDSA P-256 signature against embedded public keys before reading the manifest, downloads only when you click **Download update**, verifies the installer's SHA-256 hash after download and again immediately before launching on **Update and restart**, and deletes the file without running it if anything fails. Portable `.exe` copies open the release page instead of self-installing.
  2. **Explicit Omnisearch web actions:** browser navigation only occurs when you explicitly execute a web command such as `search <prompt>` or open a URL in your default browser.
  3. **Optional remote `.ics` URL:** only if you explicitly enter an `https://` calendar feed URL in Settings.
- **Classic Outlook Calendar:** Uses local late-bound COM/MAPI against an already-running Classic Outlook desktop instance — zero Microsoft Graph OAuth, zero tokens, zero internet access. (The only optional outbound HTTP request in the entire app occurs if *you explicitly configure* a remote `https://` `.ics` calendar URL in Settings.)
- **Password Manager Clipboard Exclusion:** Honors native Windows clipboard privacy formats (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0`, `Clipboard Viewer Ignore`, `ConcealedType`) so desktop password managers are never recorded.
- **Screen Capture Exclusion & Privacy Mode:** Uses `WDA_EXCLUDEFROMCAPTURE` by default so the visor stays invisible during screenshots, Teams/Zoom screen shares, and recordings, plus an instant **Privacy Mode** toggle to mask Clipboard History and Notification Peek previews.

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
- **Offline Calculator, Quick Notes, Clipboard Jump & Quick Commands:** Inline math (`24 * 7`, `15% of 240`, `sqrt(81)`), `note <text>` / `notes` scratchpad quick-append, `clip <query>`, system commands (`mute`, `lock`, `privacy`, `settings`, `guide`, `shelf`), and explicit web searches (`search <prompt>`, `g <prompt>`, `yt <prompt>` with configurable Google / DuckDuckGo / Bing / Brave engine).

### Quick Launch Dock & Now Playing / Audio Switchers
- **Quick Launch Dock (Empty State) & Mini Strip:** When nothing is playing, pin up to **5 Windows apps** (with real UWP/MSIX/shell icons via `IShellItemImageFactory`) or **local Chromium browser bookmarks** (read locally from Chrome, Edge, or Brave — zero network calls), or enter custom URLs. While media is playing, a compact pinned-icon strip stays accessible right above the player.
- **WinRT GSMTC Integration:** Tracks Spotify, Brave/Chrome/Edge/Firefox YouTube, VLC, Apple Music, and Windows media apps simultaneously, with smooth right-edge enter/exit transitions.
- **Compact Pill & Live Waveform:** Minimalist idle Compact Pill (`dot` + optional circular Bluetooth battery ring) expands smoothly with album artwork, a source badge, and a 5-bar real-time WASAPI audio waveform when media plays (timer stops automatically when paused).
- **Smart Auto-Switching & Multi-Session Chips:** Automatically switches the pill to whichever app resumes playback, while letting you browse and control all active sessions in the expanded card.
- **Full Controls & Dual Audio Switchers:** Play/pause/prev/next, interactive scrub bar, volume slider, brief track-change peeks, and zero-focus-steal inline **Core Audio Output (`🎧`) and Microphone Input (`🎙`) switchers** with live Bluetooth battery `%` pills.

### Windows Notification Pulse, Bluetooth Battery & Privacy Peeks
- **Windows Notification Outward Green Pulse & Optional 3-Second Peek:** Event-driven Windows toast detector (`0%` idle CPU) emits a smooth **outward green perimeter pulse** off the outside of the pill (or strictly off the **bottom and sides** of the Auto-Hide Edge Strip). Optional **3-Second Notification Peek** toggle expands to preview title/body with zero focus steal, burst coalescing, Privacy Mode masking, Reduce Motion support, and Focus Assist / Fullscreen suppression.
- **Bluetooth Battery Ring, Breakdown & Dedicated Panel:** Reads live battery levels via native Windows PnP (`DEVPKEY_Bluetooth_Battery`), displays a colour-coded circular ring (green / amber / red) on the idle Compact Pill and a vector battery chip on hover with a per-device hover tooltip, opens a dedicated pinned **Bluetooth Battery** panel on click, shows `%` pills in audio switchers, and triggers an optional `<= 20%` low-battery peek.
- **Hardware-Level Mic & Webcam Indicator:** Uses native Windows Core Audio capture sessions (`IAudioSessionManager2`) and Media Foundation (`IMFSensorActivityMonitor`) to switch the left pill dot to **green (`Cam in use`)** or **orange (`Mic in use`)** whenever Teams, Zoom, Discord, Camera, Sound Recorder, or browsers access your hardware.
- **Device Connect / Disconnect Peek:** Event-driven heads-up peek (`🎧`, `🎙`, `⌨`, `🖱`, `📷`, `🎮`, `🔌`) whenever Bluetooth headphones, microphones, keyboards, mice, or USB gear connect or disconnect.
- **Volume HUD & Charging Peek:** Event-driven Core Audio listener (`IAudioEndpointVolumeCallback`), scroll-wheel volume over the pill, and laptop plug-in/unplug charging peeks.

### Temporary File Shelf & Downloads Watcher Peek
- **Downloads Watcher Auto-Shelf Peek:** Watches your Windows `Downloads` folder (ignoring incomplete `.crdownload` / `.part` / `.tmp` files) and briefly peeks finished downloads with three clean actions: **Add to Shelf**, **Copy** (`CF_HDROP` for direct `Ctrl+V`), and **Open**.
- **Drag-to-Wake Drop Zone:** Drag one or multiple files (any file type or folder) onto the top-center visor to wake and expand the Shelf.
- **Originals Untouched:** Stages copies under `%LOCALAPPDATA%\VisorTray\shelf` preserving exact filenames, with configurable **Auto-Remove retention** (`Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days`).
- **Native Drag-Out (`CF_HDROP`):** Drag individual items — or **⇪ Drag All (N)** — straight back out into Explorer, Outlook, Teams, Slack, Discord, or browser upload inputs, alongside quick actions for **Open**, **Copy Path**, **Reveal in Explorer**, **Remove**, and **Clear All**.

### Clipboard History
- **Local SQLite Storage (`%LOCALAPPDATA%\VisorTray\clipboard.db`):** Captures text, screenshots/images, hex/RGB/HSL colour codes (with live swatches), and file drops with SHA-256 deduplication and snappy count-based retention (**Last 5 / 10 / 25 items**, default 25; pinned items always exempt and orphaned screenshots cleaned up automatically).
- **Search, Pin, Preview & One-Click Paste:** Open anytime via **`Ctrl+Alt+V`**, filter live, pin favourites (never auto-pruned), preview on hover, click to re-copy, or click **`⚡` / double-click** to paste straight back into your active app.

### Scratchpad Notes Tab
- **Persistent Local Scratchpad (`%LOCALAPPDATA%\VisorTray\scratchpad.txt`):** Dark borderless multiline editor with debounced atomic auto-save, live line/character count, **Copy All**, **Clear**, and instant `note <text>` quick-append from Omnisearch (`Ctrl+Alt+K`).

### Outlook Calendar ("Today / Next Meeting")
- **Local Classic Outlook COM/MAPI + Optional `.ics` Fallback:** Shows today's schedule, highlights live & next meetings, displays a compact pill countdown (`Standup · 5m` / `Standup · Now`), and fires a brief pre-meeting peek alert.
- **One-Click Join:** Automatically extracts **Microsoft Teams**, **Zoom**, **Google Meet**, and **Webex** meeting links.

### Custom System Tray Popout, User Guide & Searchable Settings
- **Stylised Tray Popout:** Left- or right-clicking the system tray icon opens a dark rounded WPF popout anchored above the tray with live status, **Expand / Collapse**, **Open Clipboard History**, **Open Omnisearch**, quick toggles, a **`?` User Guide** button, a **⚙ Settings** button, and a two-click signed update banner (plus a pulsing green ring around the pill dot when a newer release drops).
- **Refined, Searchable `VisorTray Settings`:** 9 cleanly grouped sections with a pinned live **Search Settings** bar (`Ctrl+F`), instant-save persistence, live shortcut capture with conflict detection, slim dark scrollbars across the entire app, and **Start with Windows**.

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
| **Updates** | Check for updates once a day | `On` | Verifies signed releases (`release-signed.json`) daily; shows pulsing green ring on pill dot |
| **Shortcuts** | Toggle Visor | `Ctrl+Alt+Space` | Global toggle hotkey (live capture with conflict detection) |
| | Open Clipboard History | `Ctrl+Alt+V` | Global clipboard hotkey |
| | Open Omnisearch | `Ctrl+Alt+K` | Global launcher & quick actions hotkey |
| **Privacy & Security** | Hide from Screen Capture | `On` | Applies `WDA_EXCLUDEFROMCAPTURE` |
| | Privacy Mode | `Off` | Masks clipboard previews and notification peeks |
| | Mic & Webcam Active Indicator | `On` | Subtle pill indicator when apps use your mic or camera |
| **Media & Quick Launch** | Now Playing / Quick Launch Dock / Volume HUD | `On` | Independently toggle media controls, 5-slot pinned dock, and scroll volume |
| **Notifications & Peeks** | Pulse on Notification | `On` | Outward green pulse around the pill or edge strip when a Windows toast arrives |
| | 3-Second Notification Peek | `Off` | Optional 3s expansion to preview incoming Windows notifications |
| | Charging / Device Connect / Bluetooth Battery / Low-Battery Peek | `On` | Heads-up peeks, compact BT battery ring, switcher badges, and `<= 20%` alerts |
| **File Shelf & Downloads** | Temporary File Shelf / Downloads Watcher Peek | `On` | Drag-to-wake shelf and finished download quick-action peeks |
| | File Shelf Auto-Remove | `24 Hours` | `Off`, `6 Hours`, `24 Hours`, `7 Days`, `30 Days` |
| **Clipboard, Omnisearch & Notes** | Clipboard History / Omnisearch / Scratchpad Notes | `On` | Independently toggle each productivity tool |
| | Clipboard Retention | `Last 25 items` | `Last 5 items`, `Last 10 items`, or `Last 25 items` (pinned items always kept) |
| | Default Web Search Engine | `Google` | `Google`, `DuckDuckGo`, `Bing`, or `Brave Search` |
| **Outlook Calendar** | Provider | `Classic Outlook (Local)` | `Classic Outlook (Local)`, `Local / URL .ics File`, or `Disabled` |
| | Pre-Meeting Peek Alert | `5 minutes before` | `Off`, `2m`, `5m`, `10m`, `15m` |
| | `.ics` File Path or URL | *(empty)* | Optional local `.ics` file or feed fallback |

---

## Local Data Locations

- **Settings:** `%APPDATA%\VisorTray\settings.json`
- **Clipboard SQLite DB & Images:** `%LOCALAPPDATA%\VisorTray\clipboard.db` and `%LOCALAPPDATA%\VisorTray\clipboard_images`
- **Scratchpad Notes:** `%LOCALAPPDATA%\VisorTray\scratchpad.txt`
- **Temporary File Shelf:** `%LOCALAPPDATA%\VisorTray\shelf`
- **Updates Cache:** `%LOCALAPPDATA%\VisorTray\updates`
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

Pushing a version tag (`v*`, e.g. `v0.3.0`) to the public `nova-jb-dev/VisorTray` repository triggers [.github/workflows/release.yml](.github/workflows/release.yml) on `windows-latest`. The workflow validates that the tag matches the app version and has no existing release, extracts notes from [CHANGELOG.md](CHANGELOG.md), runs `dotnet test`, builds portable `VisorTray.exe` and Inno Setup 6 `VisorTray-Setup.exe`, creates a draft GitHub Release with both files attached, and honors `.github/release-style.txt` (`draft` or `live`).

## License

MIT License — Copyright (c) 2026 Brackley Dev. See [LICENSE](LICENSE).
