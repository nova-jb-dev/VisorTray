# VisorTray

A lightweight, native Windows dynamic visor / top-edge HUD for Now Playing media controls, Volume HUD, Temporary File Shelf, Clipboard History, and local Classic Outlook Calendar integration — built by **Brackley Dev**.

> **Status:** Active development on branch `v0.1.0-beta` (currently at **Stage 0 — Scaffolding**). See [docs/DEVELOPMENT_PLAN.md](docs/DEVELOPMENT_PLAN.md) for the full staged roadmap.

## Tech Stack
- `.NET 10` (`net10.0` + `net10.0-windows10.0.22621.0`)
- `WPF` + Win32 / WinRT interop
- `xUnit` test suite (`tests/VisorTray.Tests`)
- `Inno Setup 6` per-user Windows installer (`installer/VisorTray.iss`)

## Local Build & Test (Windows)

```powershell
.\scripts\build-local.ps1
```

Outputs a self-contained single-file portable executable at `publish\win-x64\VisorTray.exe`.

## License

MIT License — Copyright (c) 2026 Brackley Dev. See [LICENSE](LICENSE).
