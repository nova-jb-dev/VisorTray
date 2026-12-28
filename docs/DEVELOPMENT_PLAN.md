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

## Post-`v0.1.0` Roadmap (`v0.2.0`+)

### Stage 8 (`v0.2.0`) — Visor Omnisearch & Quick Actions Command Bar
- **Global Launcher Shortcut:** Customizable hotkey (recommended default **`Ctrl+Alt+K`** to avoid colliding with Windows/PowerToys `Alt+Space`, with live shortcut capture so users can rebind to `Alt+Space` or any preferred combo).
- **Windows App Launcher:** Fast local fuzzy search across installed Start Menu shortcuts and Windows apps (`shell:AppsFolder`), launch with `Enter`.
- **Live Visor Timers & Countdowns:** Natural quick commands like `timer 10m` or `timer 25m focus` that display a live countdown pill directly inside the visor and trigger a completion peek/chime.
- **Web & App-Compatible Actions:**
  - `search <prompt>` (or `g <prompt>`) → opens a web search in the user's default browser (configurable search engine: Google, DuckDuckGo, Bing, etc.).
  - Extensible action/command provider architecture so future integrations can plug in cleanly (e.g., `calc <expression>` inline calculator, `yt <query>` YouTube, `clip <query>` clipboard jump, quick system commands like `mute`, `lock`, or opening files/URLs).
- **100% Local-First Privacy:** Local app indexing, timers, and calculator stay strictly offline; external browser navigation only happens explicitly when the user executes a web action like `search <prompt>`.
