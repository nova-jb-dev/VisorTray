# VisorTray — v0.1.0 Development Action Plan

- **Product:** VisorTray (Brackley Dev)
- **Target Version:** `v0.1.0`
- **Stack:** `.NET 10` (`net10.0-windows10.0.22621.0`) + `WPF` + `VisorTray.Core` (`net10.0`) + `xUnit` + `Inno Setup 6`
- **Dev Repo:** `https://github.com/nova-jb-dev/VisorTray-dev` (active development branch: `v0.1.0-beta`; do **not** merge to `main` until all stages are tested and confirmed)
- **Public Production Repo (future):** `https://github.com/nova-jb-dev/VisorTray` (live production builds only)
- **Local Testing:** User tests directly from `/opt/workspaces/VisorTray` via SMB on Windows (`publish/win-x64/VisorTray.exe` and `scripts/build-local.ps1`)
- **Release Automation:** GitHub Actions workflow (`.github/workflows/release.yml`) auto-builds tests, portable `VisorTray.exe`, and Inno Setup `VisorTray-Setup.exe` on push to `main` and publishes them to the latest GitHub Release (`/releases/latest/download/VisorTray-Setup.exe` and `VisorTray.exe`).
- **Calendar Priority:** Classic Outlook desktop via local COM/MAPI (100% local, zero network calls) as the primary provider, with optional `.ics` file/URL fallback.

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
- Fixed-canvas transparent topmost WPF window (`WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) anchored top-center on the selected monitor (per-monitor DPI aware).
- `WM_NCHITTEST` hit-testing so transparent regions outside the drawn pill pass clicks straight through to maximized browser tabs and title bars.
- Interruptible damped-harmonic spring physics engine synced to `CompositionTarget.Rendering` (60/120fps) + Reduce Motion fallback.
- Styles & idle modes: **Flush Top-Edge** or **Floating Capsule**; **Compact Pill** vs. **Auto-Hide Edge Strip** (hover top-center to wake).
- Hover to peek/expand, click to keep open, click outside / `Esc` to collapse, global hotkey (`Ctrl+Alt+Space`).
- Fullscreen/game auto-hide (`SHQueryUserNotificationState`) + screen-capture exclusion (`WDA_EXCLUDEFROMCAPTURE`).
- **Windows Test Gate 1:** Confirm zero focus steal while typing, click-through onto maximized browser tabs beside the pill, silky spring animations, fullscreen YouTube/game auto-hide, and multi-monitor/DPI placement.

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
- Stores staged copies/references in `%LOCALAPPDATA%\VisorTray\shelf` (originals untouched).
- Shows thumbnails/shell icons, names, and sizes; quick actions for Open, Copy Path, Reveal in Explorer, Remove, Clear All.
- Native **drag-out** (`DragDrop.DoDragDrop` with `CF_HDROP`) straight into Outlook, Teams, Slack, Explorer, or browser upload inputs.
- **Windows Test Gate 4:** Drag 1 and multiple files onto the visor, switch apps, drag them back out into another folder and a browser/chat app; verify originals stay untouched and clearing removes temp copies.

## Stage 5 — Clipboard History
- Event-driven Win32 `AddClipboardFormatListener` storing text, images, file paths, and hex/RGB colours in local SQLite (`%LOCALAPPDATA%\VisorTray\clipboard.db`) with configurable retention (24h / 7d / 30d).
- Deduplication, pinning, instant search/filter, full preview on hover/select, and one-click re-copy / paste.
- Accessible via the **Clipboard** tab and global hotkey (`Ctrl+Alt+V`).
- Respects Windows clipboard privacy formats (`CanIncludeInClipboardHistory` / `ExcludeClipboardContentFromMonitorProcessing`) so password managers are excluded, plus Privacy Mode masking.
- **Windows Test Gate 5:** Copy text, screenshots, colour codes, and files; test `Ctrl+Alt+V`, search, pin, re-copy/paste, and verify password-manager copies are ignored.

## Stage 6 — Outlook Calendar Integration ("Today / Next Meeting")
- **Classic Outlook local COM/MAPI provider** (100% local, zero network traffic, late-bound COM with STA isolation & graceful fallback when Outlook is closed) + optional local `.ics` file/URL fallback.
- Today's upcoming meetings list, compact pill countdown badge (e.g., `Standup · 5m`), and brief pre-meeting peek alert.
- Automatic meeting link extraction for **Microsoft Teams**, **Zoom**, **Google Meet**, and **Webex** with one-click **Join**.
- **Windows Test Gate 6:** Verify Classic Outlook meetings appear accurately, countdown updates cleanly, pre-meeting peek fires, and 1-click Join opens the meeting link (plus verify clean behavior when Outlook isn't running).

## Stage 7 — Settings Window, Polish, Packaging & v0.1.0 Release Prep
- Instant-save in-app **Settings** window (SnipSlate-style): Appearance/Style, Monitor picker, Idle mode, Live Shortcut capture with conflict checks, Privacy (`WDA_EXCLUDEFROMCAPTURE` + Privacy Mode), Module toggles, Calendar settings, and **Start with Windows** (`--startup`).
- Final app icon (`src/VisorTray/Assets/VisorTray.png` & `.ico`).
- Full `README.md` matching the SnipSlate template (Privacy & Network transparency section, Shortcuts table, Settings Reference, Build instructions, Screenshot slots).
- Per-user **Inno Setup 6** script (`installer/VisorTray.iss` → `VisorTray-Setup.exe`, installs to `%LOCALAPPDATA%\Programs\VisorTray` with no admin prompt).
- Final verification of `.github/workflows/release.yml` so pushing to `main` automatically attaches `VisorTray-Setup.exe` and `VisorTray.exe` to the latest GitHub Release.
- **Windows Test Gate 7 (Final `v0.1.0` Sign-Off):** Clean test of portable `VisorTray.exe` and `VisorTray-Setup.exe`, Start with Windows, uninstall behavior, and RAM/CPU check → upon user confirmation, merge `v0.1.0-beta` to `main` and prepare clone to public `nova-jb-dev/VisorTray`.
