# VisorTray — v0.1.0 Development Action Plan

- **Product:** VisorTray (Brackley Dev)
- **Target Version:** `v0.1.0`
- **Stack:** `.NET 10` (`net10.0-windows10.0.22621.0`) + `WPF` + `VisorTray.Core` (`net10.0`) + `xUnit` + `Inno Setup 6`
- **Dev Repo:** `https://github.com/nova-jb-dev/VisorTray-dev` (active development branch: `v0.1.0-beta`; do **not** merge to `main` until all stages are tested and confirmed)
- **Public Production Repo (future):** `https://github.com/nova-jb-dev/VisorTray` (live production builds only)
- **Local Testing:** User tests directly from `/opt/workspaces/VisorTray` via SMB on Windows (`publish/win-x64/VisorTray.exe` and `scripts/build-local.ps1`)
- **Release Automation:** GitHub Actions workflow (`.github/workflows/release.yml`) auto-builds tests, portable `VisorTray.exe`, and Inno Setup `VisorTray-Setup.exe` on push to `main` and publishes them to the latest GitHub Release (`/releases/latest/download/VisorTray-Setup.exe` and `VisorTray.exe`).
- **Calendar Priority:** Classic Outlook desktop via local COM/MAPI (100% local, zero network calls) as the primary provider, with optional `.ics` file/URL fallback.
- **Core UX Constraints:**
  - **System-tray & startup app only:** VisorTray never appears as a running app in the Windows taskbar or `Alt+Tab` (`ShowInTaskbar=False`, `WS_EX_TOOLWINDOW`); it lives solely in the system tray, the top-edge visor, and Windows Startup (`--startup`).
  - **Tray-driven Settings & Custom Tray Popout:** Left- or right-clicking the system tray icon opens a stylised, dark-themed custom WPF tray popout (PulseDesk-style, anchored above the tray) featuring quick status/toggles and a **Settings** cogwheel that opens the dedicated **`VisorTray Settings`** window.
  - **Primary monitor only:** On multi-monitor setups, the visor anchors exclusively to the Windows primary monitor (and automatically repositions if the primary monitor or DPI scaling changes).

> **Workflow Rule:** Stop after every stage, publish/push the stage output on `v0.1.0-beta`, print the Windows test checklist, and wait for user confirmation before starting the next stage.

---

## Stage 0 — Repo Setup, Branching, CI/Release Pipeline & Solution Scaffolding
- Initialize git in `/opt/workspaces/VisorTray`, attach remote `origin` (`https://github.com/nova-jb-dev/VisorTray-dev`), and work exclusively on branch `v0.1.0-beta`.
- Scaffold `.NET 10` solution:
  - `src/VisorTray.Core` (`net10.0`): settings (`%APPDATA%\VisorTray\settings.json`), spring physics math, clipboard/shelf/calendar core abstractions.
  - `src/VisorTray` (`net10.0-windows10.0.22621.0`): WPF desktop app, Win32/WinRT interop, system tray icon, single-instance guard.
  - `tests/VisorTray.Tests` (`net10.0`): xUnit test suite.
  - `scripts/build-local.ps1` (Windows build & publish) + Linux cross-publish check into `publish/win-x64/VisorTray.exe` (when `.NET 10` SDK is available) for immediate SMB testing.
  - `.github/workflows/release.yml`: runs on push to `main`, executes `dotnet test`, builds self-contained portable `VisorTray.exe` and Inno Setup 6 `VisorTray-Setup.exe`, and uploads both to the GitHub Release (also runnable via `workflow_dispatch`).
  - `LICENSE` (MIT, `Copyright (c) 2026 Brackley Dev`), `.gitignore`, placeholder icon.
- **Windows Test Gate 0:** Launch `publish/win-x64/VisorTray.exe` (or run `scripts/build-local.ps1`), confirm `dotnet test` passes, system tray icon appears, and stub top-center pill renders cleanly.

## Stage 1 — Dynamic Visor Shell & Spring Physics
- Fixed-canvas transparent topmost WPF window (`WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, `ShowInTaskbar=False`) anchored top-center on the **Windows primary monitor only** (per-monitor DPI aware, auto-repositioning on display/DPI changes).
- `WM_NCHITTEST` hit-testing so transparent regions outside the drawn pill pass clicks straight through to maximized browser tabs and title bars.
- Interruptible damped-harmonic spring physics engine synced to `CompositionTarget.Rendering` (60/120fps) + Reduce Motion fallback.
- Styles & idle modes: **Flush Top-Edge** or **Floating Capsule**; **Compact Pill** vs. **Auto-Hide Edge Strip** (hover top-center to wake).
- Hover to peek/expand, click to keep open, click outside / `Esc` to collapse, global hotkey (`Ctrl+Alt+Space`).
- Fullscreen/game auto-hide (`SHQueryUserNotificationState`) + screen-capture exclusion (`WDA_EXCLUDEFROMCAPTURE`).
- **Windows Test Gate 1:** Confirm zero focus steal while typing, no taskbar/`Alt+Tab` presence, click-through onto maximized browser tabs beside the pill, silky spring animations, fullscreen YouTube/game auto-hide, and primary-monitor placement across multi-monitor/DPI setups.

## Stage 2 — Now Playing (Spotify, YouTube, Browsers & Media Apps)
- WinRT `GlobalSystemMediaTransportControlsSessionManager` (GSMTC) tracking Spotify, Chrome/Edge/Firefox YouTube, VLC, etc.
- Compact pill: album art thumbnail, source app badge, and animated audio waveform (WASAPI/Core Audio peak metering with near-0% idle CPU).
- Expanded **Now Playing** tab: full artwork, title/artist, play/pause/prev/next, interactive scrub bar, volume slider, and multi-session switcher.
- Brief track-change peek animation.
- Core Audio output device switcher (switch speakers/headphones straight from the visor).
- **Windows Test Gate 2:** Test Spotify and browser YouTube simultaneously; verify artwork, waveform, scrubbing, output switching, track-change peeks, and idle CPU.

## Stage 3 — Volume HUD (and Charging Peek)
- Event-driven Core Audio `IAudioEndpointVolumeCallback` listener reacting instantly to hardware volume keys, headset wheels, and Windows mixer changes.
- Compact visor HUD peek with animated bar, percentage, and mute icon; auto-collapses after ~1.5s.
- Scroll wheel over the pill adjusts system volume directly.
- Optional lightweight charging/battery plug-in peek (`WM_POWERBROADCAST`).
- **Windows Test Gate 3:** Test volume keys, mute toggle, mouse scroll on pill, and power plug/unplug (if laptop); verify zero focus steal.

## Stage 4 — Temporary File Shelf (Drag-and-Hold Access)
- Dragging file(s) from Explorer, Desktop, or browsers near the top-center edge wakes and expands the **Shelf** drop zone.
- Stores staged copies/references in `%LOCALAPPDATA%\VisorTray\shelf` (originals untouched), with toggleable auto-remove retention (Off / 6h / 24h / 7d / 30d).
- Shows thumbnails/shell icons, names, and sizes; quick actions for Open, Copy Path, Reveal in Explorer, Remove, Clear All.
- Native **drag-out** (`DragDrop.DoDragDrop` with `CF_HDROP`) straight into Outlook, Teams, Slack, Explorer, or browser upload inputs.
- **Windows Test Gate 4:** Drag 1 and multiple files onto the visor, switch apps, drag them back out into another folder and a browser/chat app; verify originals stay untouched and clearing removes temp copies.

## Stage 5 — Clipboard History
- Event-driven Win32 `AddClipboardFormatListener` storing text, images, file paths, and hex/RGB colours in local SQLite (`%LOCALAPPDATA%\VisorTray\clipboard.db`) with configurable retention (Off / 6h / 24h / 7d / 30d).
- Deduplication, pinning, instant search/filter, full preview on hover/select, and one-click re-copy / paste.
- Accessible via the **Clipboard** tab and global hotkey (`Ctrl+Alt+V`).
- Respects Windows clipboard privacy formats (`CanIncludeInClipboardHistory` / `ExcludeClipboardContentFromMonitorProcessing`) so password managers are excluded, plus Privacy Mode masking.
- **Windows Test Gate 5:** Copy text, screenshots, colour codes, and files; test `Ctrl+Alt+V`, search, pin, re-copy/paste, and verify password-manager copies are ignored.

## Stage 6 — Outlook Calendar Integration ("Today / Next Meeting")
- **Classic Outlook local COM/MAPI provider** (100% local, zero network traffic, late-bound COM with STA isolation & graceful fallback when Outlook is closed) + optional local `.ics` file/URL fallback.
- Today's upcoming meetings list, compact pill countdown badge (e.g., `Standup · 5m`), and brief pre-meeting peek alert.
- Automatic meeting link extraction for **Microsoft Teams**, **Zoom**, **Google Meet**, and **Webex** with one-click **Join**.
- **Windows Test Gate 6:** Verify Classic Outlook meetings appear accurately, countdown updates cleanly, pre-meeting peek fires, and 1-click Join opens the meeting link (plus verify clean behavior when Outlook isn't running).

## Stage 7 — Custom Tray Popout, Settings Window, Polish, Packaging & v0.1.0 Release Prep
- **Stylised Custom System Tray Popout (`TrayFlyoutWindow`):** Replaces the default WinForms menu with a dark, rounded PulseDesk-style WPF popout anchored neatly above the system tray on left- or right-click — showing live VisorTray status, quick toggles (Style, Idle Mode, Privacy Mode, Hide Visor), a **Settings** cogwheel button, and Exit.
- Instant-save **`VisorTray Settings`** window (SnipSlate-style), launched from the tray popout's **Settings** cogwheel: Appearance/Style, Idle mode, Live Shortcut capture with conflict checks, Privacy (`WDA_EXCLUDEFROMCAPTURE` + Privacy Mode), Module toggles, Calendar settings, and **Start with Windows** (`--startup`).
- **Brackley Dev Icon Concepts & Full Icon Pack:** Present minimalist two-tone vector icon concepts matching the Brackley Dev suite (SnipSlate / PulseDesk / SiteBrief / VoIPForge / SipSense / RecordReport) for user review, then generate the full icon pack (`svg/` + `png/{any-background,on-dark,on-light}` at 16–1024px + `visortray-profile-picture.png` + `visortray.ico` + embedded `src/VisorTray/Assets/VisorTray.png` & `.ico`).
- Full `README.md` matching the SnipSlate template (Privacy & Network transparency section, Shortcuts table, Settings Reference, Build instructions, Screenshot slots).
- Per-user **Inno Setup 6** script (`installer/VisorTray.iss` → `VisorTray-Setup.exe`, installs to `%LOCALAPPDATA%\Programs\VisorTray` with no admin prompt).
- Final verification of `.github/workflows/release.yml` so pushing to `main` automatically attaches `VisorTray-Setup.exe` and `VisorTray.exe` to the latest GitHub Release.
- **Windows Test Gate 7 (Final `v0.1.0` Sign-Off):** Clean test of portable `VisorTray.exe` and `VisorTray-Setup.exe`, tray-only presence (no taskbar icon), custom tray popout (left & right click) + cogwheel → `VisorTray Settings`, Start with Windows, uninstall behavior, and RAM/CPU check → upon user confirmation, merge `v0.1.0-beta` to `main` and prepare clone to public `nova-jb-dev/VisorTray`.

---

## Post-`v0.1.0` Roadmap — `v0.2.0` Development Action Plan (`v0.2.0-beta`)

- **Target Version:** `v0.2.0`
- **Active Development Branch:** `v0.2.0-beta` (branched from `main` after `v0.1.1` fixes; do **not** merge to `main` until all `v0.2.0` test gates pass and are confirmed).
- **Workflow Rule:** Stop after every sub-stage (`8A`–`8E`), run `dotnet test`, cross-publish `publish/win-x64/VisorTray.exe`, push to `v0.2.0-beta`, print the **Windows Test Gate** checklist, and wait for user confirmation before starting the next sub-stage.

---

### Stage 8A (`v0.2.0`) — Mic / Webcam Active Indicator & Audio Input Switcher
- **Settings Foundation:** Add `v0.2.0` feature toggles and defaults to `VisorSettings` (`EnableMediaPrivacyIndicators`, `EnableDownloadsWatcher`, `EnableOmnisearch`, `OmnisearchHotkey = "Ctrl+Alt+K"`, `OmnisearchWebEngine = Google`).
- **Mic & Webcam Active Indicator:**
  - Read local Windows `CapabilityAccessManager\ConsentStore\microphone` and `webcam` registry keys (both packaged UWP/MSIX and `NonPackaged` desktop apps like Teams, Zoom, Discord, OBS, browsers) to detect active microphone/camera sessions with near-`0%` idle CPU.
  - Pure-C# evaluator (`PrivacyDeviceActivityEvaluator`) in `VisorTray.Core` with unit tests.
  - Show a subtle live indicator dot/badge on the compact pill (and active app tooltip/label in the expanded header) when the mic or camera is in use.
- **Audio Input (Microphone) Switcher:**
  - Extend `CoreAudioService` to enumerate active `EDataFlow.Capture` endpoints and switch the default microphone (`Console`, `Multimedia`, and `Communications` roles via `IPolicyConfig`), strictly confined to the UI Dispatcher thread to preserve zero-deadlock safety on USB/Bluetooth device changes.
  - Add an inline **Input Device** selector right alongside the existing **Output Device** selector in the expanded visor.
- **Windows Test Gate 8A:** Verify `dotnet test` passes; test mic/webcam indicators with Teams, Zoom, Discord, or browser calls; switch between multiple microphones and verify default input updates in Windows Sound settings with zero UI freeze/deadlock when toggling Bluetooth headsets.

### Stage 8B (`v0.2.0`) — Downloads Watcher Peek & Device Connected Peek
- **Part 1 — Downloads Watcher → Auto-Shelf Peek:**
  - Pure-C# download completion filter & debouncer (`VisorTray.Core`) ignoring incomplete/temp browser files (`.crdownload`, `.part`, `.tmp`, `.opdownload`, hidden/zero-byte lock files) and debouncing rapid rename/write bursts, with xUnit coverage.
  - `DownloadsWatcherService` monitoring the real Windows Known Folder `Downloads` (`FOLDERID_Downloads` with `%USERPROFILE%\Downloads` fallback) via `FileSystemWatcher`, waiting until the file handle is unlocked/readable before notifying.
  - Spring-animated transient peek (`VisorHudKind.DownloadPeek`) showing filename, file icon/size, and **only 3 actions**:
    1. **Add to Shelf** — stages the file into `%LOCALAPPDATA%\VisorTray\shelf` via `LocalFileShelfStore`.
    2. **Copy** — places the file onto the Windows clipboard (`CF_HDROP`) for immediate `Ctrl+V` paste into Explorer, Outlook, Teams, Slack, or browsers.
    3. **Open** — launches the downloaded file with its default Windows app.
- **Part 2 — Peripheral & Audio Device Connected Peek (Heads-Up Only):**
  - Event-driven detection combining Core Audio endpoint arrivals (`IMMNotificationClient` render/capture active transitions) and native Win32 `WM_DEVICECHANGE` (`RegisterDeviceNotification` for USB/HID/webcam peripherals) with ~400ms coalescing/deduplication so a multi-interface device (e.g. USB headset) triggers one clean peek instead of multiple.
  - Pure-C# `DeviceConnectionClassifier` (`VisorTray.Core`) with unit tests mapping symbols (`🎧` headphones/headset, `🎙` mic, `🔊` speakers, `⌨` keyboard, `🖱` mouse, `📷` camera, `🎮` controller, `🔌` USB device) and friendly names.
  - Non-interactive heads-up peek (`VisorHudKind.DeviceConnected`) showing **`<Symbol> <Device Name> connected`** (~2.4s auto-collapse, zero buttons, zero focus steal).
- **Settings Toggles:** Add toggles for both **Downloads Watcher Peek** and **Device Connected Peek**.
- **Windows Test Gate 8B:** Verify `dotnet test` passes; download files in Chrome/Edge/Brave/Firefox (confirming no premature triggers and strictly **Add to Shelf**, **Copy**, **Open**); connect Bluetooth headphones, a USB mic, keyboard/mouse, or USB drive and confirm a single clean `<Symbol> <Device Name> connected` heads-up peek appears and auto-collapses with zero focus steal.

### Stage 8C (`v0.2.0`) — Visor Omnisearch & Quick Actions Command Bar
- **Global Launcher Shortcut:** Customizable hotkey defaulting to **`Ctrl+Alt+K`** (avoiding Windows/PowerToys `Alt+Space`), configurable via live shortcut capture with conflict detection and hotkey suspension during capture.
- **Extensible Omnisearch Engine (`VisorTray.Core`):**
  - Pluggable `IOmnisearchProvider` pipeline + fuzzy matcher, query parser, and unit tests.
  - **Web Search Action:** `search <prompt>` (or `g <prompt>`) opens the query in the user's default browser using the configured search engine (Google, DuckDuckGo, Bing, Brave).
  - **Built-in Local Quick Actions:** Inline `calc <expression>` calculator (Enter to copy), `clip <query>` clipboard search/copy, and quick commands (`mute`, `unmute`, `lock`, `shelf`, `settings`, `guide`).
  - **100% Local-First Privacy:** Local indexing, calculator, and clipboard search stay strictly offline; browser navigation only occurs when the user explicitly executes a web action.
- **Windows App Launcher:** Fast local fuzzy search across installed Start Menu shortcuts (`.lnk`) and installed Windows apps (`shell:AppsFolder`), launching on `Enter`.
- **Keyboard-First Command Bar UI:** Integrated visor search view with `↑`/`↓` selection, `Enter` execute, `Esc` dismiss, and smooth spring sizing.
- **Windows Test Gate 8C:** Verify `dotnet test` passes; test `Ctrl+Alt+K` (and rebinding in Settings), launching Win32 and UWP apps, `search <prompt>` across search engines, `calc`, `clip`, and system commands; confirm clean dismissal and zero stray focus issues.

### Stage 8D (`v0.2.0`) — Live Visor Timers & Countdowns
- **Timer Engine & Natural Parser (`VisorTray.Core`):**
  - Parse natural commands such as `timer 10m`, `timer 25m focus`, `timer 1h 30m`, and `timer 45s`, plus pause/resume/cancel and multiple concurrent timers, backed by unit tests.
- **Live Compact Pill Countdown & Completion Peek:**
  - Show active countdown directly inside the compact idle pill (e.g., `⏱ 09:42 · Focus`), coordinating cleanly with Now Playing and Outlook meeting countdowns while keeping idle CPU near `0%` when no timer is active.
  - Trigger a spring-animated completion peek (`VisorHudKind.TimerComplete`) with an optional subtle chime and **+5m** / **Dismiss** actions.
- **Omnisearch Integration:** Start, inspect, pause, and stop timers directly from the `Ctrl+Alt+K` command bar (`timer ...`, `timers`, `stop timer`) as well as from the expanded visor.
- **Windows Test Gate 8D:** Verify `dotnet test` passes; start short and labeled timers via `Ctrl+Alt+K`, verify live countdown updates on the compact pill, test pause/cancel/+5m, verify completion peek and chime, and confirm timer ticks stop completely when idle.

### Stage 8E (`v0.2.0`) — Settings Polish, Update Check Refresh, User Guide, Docs & `v0.2.0` Release Sign-Off
- **Update Checker Polish & Pill Indicator:**
  - Add a throttled background re-check when opening the system tray popout (e.g., if >15 minutes since the last check, plus dynamic `User-Agent` version using `AppVersionInfo.SemVer`) so newly published releases surface promptly without waiting 12 hours.
  - Show a subtle **green pulsing ring around the left blue dot** in the visor pill whenever a newer GitHub release is available (static green ring under Reduce Motion; yields cleanly when mic/cam privacy dots are active).
- Update **`VisorTray Settings`** (new module toggles, `Ctrl+Alt+K` shortcut capture, Omnisearch default search engine dropdown).
- Update built-in **`UserGuideControl`** and **`README.md`** (feature docs, shortcuts table, Settings reference, and Privacy transparency note for explicit web searches).
- Bump version to `0.2.0` across `VisorTray.csproj`, `VisorTray.Core.csproj`, `app.manifest`, and `installer/VisorTray.iss`.
- Run full `dotnet test` suite and build portable `VisorTray.exe` (+ verify Inno Setup script).
- **Windows Test Gate 8E (Final `v0.2.0` Sign-Off):** End-to-end Windows verification of all `v0.1.x` + `v0.2.0` features, tray popout (including throttled update re-check), settings, User Guide, installer, and idle RAM/CPU → upon user confirmation, merge `v0.2.0-beta` to `main` and release `v0.2.0`.

---

## Future Roadmap (`v0.3.0`)

### Stage 9 (`v0.3.0`) — Ambient Utilities, Quick Launch Pins & Notification Ping
- **Pinned Apps & Bookmarks (Quick Launch Empty State):** When nothing is playing, clicking the visor opens a **Quick Launch** view with up to 4–5 user-pinned Windows apps (reusing `v0.2.0`'s local app indexer + shell icons) and/or browser bookmarks (open in default browser, with optional local import from Chrome/Edge/Brave/Firefox bookmarks), switching seamlessly back to full Now Playing controls whenever media is active.
- **Ephemeral Scratchpad Tab:** Minimalist, auto-saved local plain-text scratchpad (`%LOCALAPPDATA%\VisorTray\scratchpad.txt`) inside the visor for jotting down phone numbers, ticket IDs, or quick call notes without opening Notepad (with quick Copy All / Clear actions).
- **Bluetooth & Peripheral Battery Peeks:** Query connected Bluetooth audio/HID device battery levels (PnP `DEVPKEY_Bluetooth_Battery` / BLE Battery Service) to show battery percentages right inside the audio device switcher, plus an optional low-battery peek.
- **Windows Notification Ping / Subtle Peek:** Listen for incoming Windows toast notifications (via WinRT `UserNotificationListener` where package identity is available, or lightweight UI Automation toast-arrival fallback for the unpackaged portable `.exe`) to trigger a brief, non-intrusive visual pulse/ping on the visor pill—respecting Privacy Mode and Do Not Disturb / Focus Assist.
