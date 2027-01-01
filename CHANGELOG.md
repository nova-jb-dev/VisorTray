# Changelog

All notable changes to VisorTray are documented in this file.

## 0.2.1

- Added cryptographically signed self-updates for installed copies (`release-signed.json` verified with ECDSA P-256 against embedded public keys in `update-keys.txt`, plus dual SHA-256 verification before launching `VisorTray-Setup.exe`; portable `.exe` copies open the GitHub release page).
- Updated the GitHub Actions release pipeline to run exclusively on version tags (`v*`) in the public `nova-jb-dev/VisorTray` repository.
- Added tag-to-code version validation, duplicate-release protection, changelog-driven release notes, and configurable `draft` / `live` publishing via `.github/release-style.txt` (set to `draft`).
- Set explicit `VersionInfoVersion` metadata on `VisorTray-Setup.exe`.

## 0.2.0

- **Omnisearch & Quick Actions (`Ctrl+Alt+K`):** Keyboard-first command bar with local Windows App Launcher (Start Menu + `shell:AppsFolder`), offline inline calculator, clipboard jump (`clip`), system commands, and explicit web searches (Google, DuckDuckGo, Bing, Brave).
- **Live Visor Timers & Countdowns:** Natural commands (`timer 10m`, `timer 25m focus`, `timer 1h 30m`) with live compact pill countdowns, pause/`+5m`/cancel controls, and completion peeks with chime.
- **Mic & Webcam Active Indicator:** Native Core Audio capture sessions (`IAudioSessionManager2`) and Media Foundation (`IMFSensorActivityMonitor`) real-time detection switching the left pill dot to green (`Cam in use`) or orange (`Mic in use`).
- **Audio Input Switcher:** Zero-focus-steal inline microphone selector alongside the Core Audio output switcher.
- **Downloads Watcher & Device Peeks:** Automatic peek on completed Downloads (`Add to Shelf`, `Copy`, `Open`), peripheral connect/disconnect heads-up peeks, and right-edge media vacuum transition.
- **Update Indicator Polish:** Pulsing green ring around the pill dot when a new release is available, throttled tray popout update re-check, and updated User Guide & README.

## 0.1.0

- Initial release of VisorTray for Windows 10/11 (`.NET 10` WPF, per-user Inno Setup 6 installer + portable single-file `.exe`).
- Dynamic top-edge / floating capsule visor with 60/120fps spring physics, `WM_NCHITTEST` click-through, fullscreen auto-hide, and `WDA_EXCLUDEFROMCAPTURE`.
- **Now Playing** WinRT GSMTC media controls, live WASAPI waveform, multi-session switcher, and Core Audio output switcher.
- **Volume HUD & Charging Peek**, **Temporary File Shelf** (drag-in / native `CF_HDROP` drag-out), **SQLite Clipboard History** (with password-manager exclusion & Privacy Mode), **Classic Outlook local COM/MAPI Calendar** (+ `.ics` fallback and 1-click Join), and custom dark system tray popout + instant-save Settings window.
