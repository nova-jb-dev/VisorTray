# Changelog

All notable changes to VisorTray are documented in this file.

## 0.3.0

- **Quick Launch Dock & Mini Strip:** Pin up to 5 Windows apps (with native UWP/MSIX/shell icons) or local Chromium browser bookmarks (Chrome, Edge, Brave — 100% local) in the idle Now Playing card, plus a compact pinned-icon strip above active media controls.
- **Scratchpad Notes Tab:** Added a persistent local **Notes** tab (`%LOCALAPPDATA%\VisorTray\scratchpad.txt`) with debounced auto-save, Copy All, Clear, and `note <text>` / `notes` quick-append from Omnisearch.
- **Bluetooth Battery Badges, Compact Ring & Panel:** Live Bluetooth device battery levels via native Windows PnP (`DEVPKEY_Bluetooth_Battery`), minimalist idle Compact Pill with a colour-coded circular battery ring, hover pill breakdown tooltip, dedicated pinned Bluetooth Battery panel, audio switcher `%` pills, and optional `<= 20%` low-battery peeks.
- **Windows Notification Pulse & Optional 3-Second Peek:** Outward green perimeter pulse on incoming Windows notifications (radiating off the pill or off the bottom and sides of the Auto-Hide Edge Strip), with an optional **3-Second Notification Peek** toggle (Pulse on / Peek off by default), burst coalescing, Privacy Mode masking, Reduce Motion support, and Focus Assist / Fullscreen suppression (`0%` idle CPU).
- **Clipboard Item-Count Retention (`Last 5 / 10 / 25` items):** Replaced time-based clipboard expiry with count-based retention (default 25 unpinned items; pinned items always exempt) and automatic cleanup of orphaned screenshots so Clipboard History stays snappy.
- **Refined Searchable Settings & Global Dark Scrollbars:** Reorganized Settings into 9 focused sections with a pinned live search bar (`Ctrl+F`), promoted slim dark scrollbars globally across all visor tabs and dialogs, and wired Scratchpad flush/edit safety into the signed self-updater.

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
