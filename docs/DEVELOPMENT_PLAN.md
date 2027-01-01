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

## `v0.3.0` Development Action Plan (`v0.3.0-beta`)

- **Target Version:** `v0.3.0`
- **Active Development Branch:** `v0.3.0-beta` (branched from `main` at `v0.2.0`; do **not** merge to `main` until all `v0.3.0` test gates pass and are confirmed).
- **Workflow Rule:** Stop after every sub-stage (`9A`–`9F`), run `dotnet test`, atomically cross-publish `publish/win-x64/VisorTray.exe`, push to `v0.3.0-beta`, print the **Windows Test Gate** checklist, and wait for user confirmation before starting the next sub-stage.

---

### Stage 9A (`v0.3.0`) — `v0.3.0` Settings Foundation & Pinned Apps / Bookmarks (Quick Launch Empty State)
- **Settings Foundation:** Extend `VisorSettings` with `v0.3.0` toggles and data models (`EnableQuickLaunch`, `PinnedQuickLaunchItems` up to 5 entries, `EnableScratchpad`, `EnableBluetoothBattery`, `EnableLowBatteryPeek`, `EnableNotificationPing`) with `SettingsStore` normalization & round-trip tests.
- **Local Bookmark Importer & Quick Launch Store (`VisorTray.Core`):**
  - Pure-C# `QuickLaunchManager` (add/remove/reorder up to 5 pinned apps or URLs) and read-only Chromium `Bookmarks` JSON parser (Chrome, Edge, Brave — 100% local, zero network calls) with xUnit tests.
- **Quick Launch Empty State (`NowPlayingCard`):**
  - When no media session is active, swap the `"Nothing Playing"` empty state for a crisp **Quick Launch Dock** (up to 5 pinned tiles with real shell icons for apps and clean colour-coded badges for browser bookmarks), keeping the Volume + Output/Input switcher anchored underneath.
  - Inline **`+ Pin`** picker allowing users to pin installed apps (reusing `WindowsAppIndexerService`), pick bookmarks imported from their local browser, or enter a custom URL — plus remove/unpin right from the tile.
  - Automatically returns to full Now Playing media controls the moment Spotify/YouTube/VLC starts playing.
- **Windows Test Gate 9A:** Verify `dotnet test` passes; pin up to 5 apps and browser bookmarks (including local browser bookmark import), confirm clicking the idle pill opens Quick Launch and launches apps/bookmarks cleanly, verify playing media swaps smoothly back to Now Playing and returns to Quick Launch when stopped, and confirm pins persist across restarts.

### Stage 9B (`v0.3.0`) — Ephemeral Scratchpad Tab (`Notes`)
- **Local Scratchpad Store (`VisorTray.Core`):**
  - Pure-C# `LocalScratchpadStore` saving plain text atomically to `%LOCALAPPDATA%\VisorTray\scratchpad.txt` with debounced auto-save, line/character counts, and unit tests.
- **Scratchpad UI & Omnisearch Quick-Append:**
  - Add a clean **Notes** tab in the expanded visor with a dark borderless multiline editor (activates cleanly on click via `WM_MOUSEACTIVATE` and restores `WS_EX_NOACTIVATE` on collapse), subtle auto-saved badge, **Copy All**, and **Clear**.
  - Plug `notes` / `note <text>` into `OmnisearchEngine` so typing `note call back 07700 900123` from `Ctrl+Alt+K` appends a line straight to the scratchpad without even opening the tab.
- **Windows Test Gate 9B:** Verify `dotnet test` passes; type notes, collapse & restart VisorTray to confirm persistence, test **Copy All**, **Clear**, and `Ctrl+Alt+K` → `note <text>`, and confirm zero focus steal when hovering/scrolling outside the text editor.

### Stage 9C (`v0.3.0`) — Bluetooth & Peripheral Battery Peeks
- **Pure-C# Battery Evaluator (`VisorTray.Core`):**
  - `BluetoothBatteryEvaluator` matching PnP Bluetooth device names to audio endpoints, formatting clean battery badges (`85%`, `20%`), and tracking low-battery alert cooldowns (`<= 20%`, once per charge cycle) with unit tests.
- **Native Windows PnP Battery Query (`BluetoothBatteryService`):**
  - Queries connected Bluetooth audio & HID device battery levels via `SetupDi` / `CM_Get_DevNode_PropertyW(DEVPKEY_Bluetooth_Battery)` (`{104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2`) on a lightweight background pass (triggered on device connect/disconnect and lazily when opening the audio switcher — ~0% idle CPU).
- **Audio Switcher Badges & Low-Battery Peek:**
  - Show live battery % pills next to matching Bluetooth devices inside both the **🎧 Output** and **🎙 Input** switchers.
  - Optional heads-up low-battery peek (`🪫 <Device Name> · 15%`) when a connected peripheral drops to `<= 20%`.
- **Windows Test Gate 9C:** Verify `dotnet test` passes; connect Bluetooth headphones/mouse/keyboard reporting Windows battery %, verify battery % displays cleanly in the audio device switcher, test hotplug connect/disconnect, and confirm idle CPU stays at `0%`.

### Stage 9D (`v0.3.0`) — Windows Notification Ping / 3-Second Peek & Outward Green Pulse
- **Settings Foundation:** Two independent toggles in `VisorSettings` & Settings UI:
  - `EnableNotificationPing` (**Pulse on Notification**, default `On`): master toggle for reacting to incoming Windows toast notifications (when `Off`, nothing happens).
  - `EnableNotificationPeek` (**3-Second Notification Peek**, default `Off`): when `On`, expands to a 3-second notification peek; when `Off` (with `EnableNotificationPing` `On`), stays in Compact Pill or Auto-Hide Edge Strip and fires only the outward green pulse.
- **Notification Filter & Rate Limiter (`VisorTray.Core`):**
  - `NotificationPingPolicy` handling cooldown/burst coalescing, Privacy Mode masking (hides notification text/body while keeping a subtle generic ping), and Do Not Disturb / Focus Assist suppression (`SHQueryUserNotificationState`), backed by unit tests.
- **Lightweight Toast Watcher (`WindowsNotificationMonitorService`):**
  - Listens for incoming Windows toast notifications locally via UI Automation (`WindowOpenedEvent` filtered strictly to native Windows toast windows — works cleanly on both portable `.exe` and Inno Setup installs without MSIX packaging).
- **Outward Green Pulse + Optional 3-Second Peek Animation:**
  - **Peek On (`EnableNotificationPing && EnableNotificationPeek`):** Visor expands smoothly to a **3-second notification peek** (showing notification summary, masked under Privacy Mode) paired with an **outward green pulse ring/glow radiating off the outside edges of the whole pill**, then cleanly collapses after 3 seconds.
  - **Peek Off (`EnableNotificationPing && !EnableNotificationPeek`):** No expansion — fires only the **outward green pulse** around the Compact Pill (or radiating cleanly off the **bottom and sides of the Auto-Hide Edge Strip** when Auto-Hide mode is active).
  - **Pulse Off (`!EnableNotificationPing`):** Completely silent (nothing happens).
  - Respects **Privacy Mode**, **Reduce Motion**, **Fullscreen Auto-Hide**, and **Focus Assist / Do Not Disturb**, with zero focus steal.
- **Windows Test Gate 9D:** Verify `dotnet test` passes; trigger test Windows notifications (Teams/Discord/Outlook/toast), confirm (1) 3-second peek + outward green pill pulse when both toggles are On, (2) pulse-only on Compact Pill and bottom/sides of Auto-Hide Edge Strip when Notification Peek is Off, (3) total silence when Pulse on Notification is Off, (4) burst coalescing, Privacy Mode masking, Fullscreen/Focus Assist suppression, zero focus steal, and `0%` idle CPU.

### Stage 9E (`v0.3.0`) — Clipboard Item-Count Retention (`Last 5 / 10 / 25` Items) & Dark Scrollbar Polish
- **Count-Based Clipboard Retention (`VisorTray.Core` & SQLite):**
  - Replace day/hour-based `ClipboardRetentionHours` with count-based **`ClipboardMaxItems`** (`5`, `10`, or `25` — default `25`, with **Pinned** items always exempt from pruning) so Clipboard History never accumulates hundreds of items and stays snappy with zero lag.
  - Prune excess unpinned entries (and delete orphaned image files in `%LOCALAPPDATA%\VisorTray\clipboard_images`) cleanly in `SqliteClipboardHistoryStore` on every new copy, startup, and setting change, with graceful migration of existing `settings.json` files and xUnit tests.
- **Settings & UI Polish:**
  - Replace the Clipboard Retention dropdown in **`VisorTray Settings`** with **`Last 5 items`**, **`Last 10 items`**, and **`Last 25 items`** (keeping `"Pinned items are always kept"`).
  - Add a live **Search Settings** bar pinned at the top of **`VisorTray Settings`** and reorganize the large `MODULES & RETENTION` card into cleaner, refined category cards (**Privacy & Security**, **Media & Quick Launch**, **Notifications & Peeks**, **File Shelf & Downloads**, **Clipboard, Omnisearch & Notes**, **Outlook Calendar**).
  - Promote the slim dark `ScrollBar` style from `SettingsWindow.xaml` into `App.xaml` so Calendar, Clipboard, File Shelf, Notes, and Bluetooth Battery lists all match the dark theme cleanly.
- **Windows Test Gate 9E:** Verify `dotnet test` passes; set retention to `Last 5 items`, copy 8+ items (with 1–2 pinned) and confirm only the 5 newest unpinned items + all pinned items remain with instant scrolling/opening, switch between `5 / 10 / 25`, confirm orphaned screenshots are deleted, and verify dark scrollbars across all visor tabs.

### Stage 9F (`v0.3.0`) — Merge `v0.2.1` Signed Updates, User Guide, README, Screenshots & `v0.3.0` Release Sign-Off
- Merge `main` (`v0.2.1` signed self-updates, `CHANGELOG.md`, `update-keys.txt`, draft-only release workflow, silent Inno Setup relaunch) cleanly into `v0.3.0-beta` (and wire Notes scratchpad flush/guard into `UpdateReadinessGuard`).
- Polish **`VisorTray Settings`** with all `v0.3.0` module toggles and clean layout spacing.
- Update built-in **`UserGuideControl`**, **`README.md`**, **`CHANGELOG.md`** (`## 0.3.0`), and `docs/screenshots/` for `v0.3.0`.
- Bump version to `0.3.0` across `VisorTray.csproj`, `VisorTray.Core.csproj`, `app.manifest`, and `installer/VisorTray.iss`.
- Run full `dotnet test` suite and atomically build `publish/win-x64/VisorTray.exe`.
- **Windows Test Gate 9F (Final `v0.3.0` Sign-Off):** Full end-to-end Windows regression check + `0%` idle CPU check → upon user confirmation, merge `v0.3.0-beta` to `main`, release `v0.3.0` via your signed draft release flow, and delete `v0.3.0-beta`.

---

## Pre-`v1.0.0` Release Readiness Checklist (Mandatory Sign-Off Gate)

> **Hard Gate Rule:** Do **NOT** bump to or release `v1.0.0` until the user has explicitly reviewed and signed off on **every** item below after `v0.3.0` has shipped and soaked.

- [ ] **1. Real-World Soak of `v0.3.0` Native Windows Interop Hooks:**
  - Verify Stage 9C (`SetupDi` / `DEVPKEY_Bluetooth_Battery`) and Stage 9D (UI Automation `WindowOpenedEvent` toast watcher) across daily Windows 10/11 usage with zero handle/memory leaks, zero OS-build quirks, and verified `0%` idle CPU.
- [ ] **2. Decompose `VisorWindow.xaml.cs` (~4,500 lines):**
  - Extract major tab/card surfaces and overlays out of `VisorWindow.xaml.cs` into dedicated controls/partial modules so `1.x` maintenance and bug fixes stay isolated and low-risk.
- [ ] **3. Distribution Trust & SmartScreen Readiness:**
  - Decide and implement binary signing (Authenticode / Trusted Signing) for `VisorTray.exe` and `VisorTray-Setup.exe` in `.github/workflows/release.yml` and/or publish `SHA256SUMS.txt` release checksums.
- [ ] **4. Operational Hardening & Schema Freeze:**
  - [ ] **Settings schema freeze:** Add `SchemaVersion` to `VisorSettings` and audit/remove or wire unused properties (`TargetMonitorDeviceName`, `AccentHex`) before freezing the `1.0` config contract.
  - [ ] **Portable vs. installer update flow:** Ensure `UpdateCheckService` / tray update action routes portable `.exe` users appropriately (or offers the right download/release page) rather than always launching `VisorTray-Setup.exe`.
  - [ ] **Crash log rotation & uninstall cleanup:** Add size cap / rotation to `CrashLogger` (`crash.log`) and add an optional user-data cleanup step on uninstall in `installer/VisorTray.iss`.
