# Power Plan Hub

[![Release](https://img.shields.io/github/v/release/neonekki/PowerPlanHub?style=flat-square)](https://github.com/neonekki/PowerPlanHub/releases/latest)
[![License](https://img.shields.io/github/license/neonekki/PowerPlanHub?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-111111?style=flat-square)](#requirements)

A fast, streamlined, portable Windows power plan manager and `.pow` repair tool. Edit visible and hidden AC/DC settings live via the native Windows Power API (`powrprof.dll`), compare plans with one-click copy, auto-repair broken `.pow` files on import, and run power diagnostics — with **zero background services or idle GPU work**.

## Features

- **Native Windows Power API (`powrprof.dll`)** — reads and writes settings directly without slow, locale-dependent `powercfg /qh` text scraping. Works on every Windows language.
- **Automatic `.pow` repair & batch import** — fixes foreign/broken `.pow` hives before import (strips settings not defined on this PC and converts `REG_BINARY`/`REG_QWORD`/`REG_SZ` indices to `REG_DWORD`). Drag and drop one or multiple `.pow` files anywhere onto the window, or save a repaired copy without importing.
- **Live AC/DC editing** — edit visible, hidden, and modified settings directly via exact numeric inputs (with ↑/↓ stepping and Enter to apply) or dropdowns — no clunky sliders. Pending edits flush cleanly before switching plans or closing.
- **Black-glass UI** — translucent frosted panels with specular glass borders, Windows 11 Acrylic/Mica blur backdrop, and ambient drifting glass glow.
- **Integrated Compare view** — diff any two plans side by side, swap A ↔ B, and copy individual or all shown differences from Plan B into Plan A.
- **Integrated Diagnostics & Maintenance** — last wake source, active wake timers, wake-armed devices, available sleep states, HTML battery report & sleep study, standalone `.pow` repair, full plan backup, and factory scheme restore.
- **Full CLI support** — `--list`, `--settings <plan>`, `--import <file.pow> [--no-activate]`, `--repair <in.pow> <out.pow>`, `--activate <plan>`, `--export <plan> <file.pow>`, and `--delete <plan>`.
- **Zero background bloat** — no service, tray icon, polling timer, or continuous background animation. Power source status updates via `WM_POWERBROADCAST`.

## Download

**[Download the latest release](https://github.com/neonekki/PowerPlanHub/releases/latest)** — `PowerPlanHub.exe` is a single self-contained x64 executable. No .NET runtime required.

Direct link: [PowerPlanHub.exe](https://github.com/neonekki/PowerPlanHub/releases/latest/download/PowerPlanHub.exe)

### Requirements

- Windows 10 or Windows 11 (x64)
- Administrator rights (requested via UAC on launch to modify system power plans)

## Build from source

Requires the .NET 8 SDK on Windows:

```powershell
dotnet build -c Release
```

Portable single-file publish (`dist\PowerPlanHub.exe`):

```powershell
publish.cmd
```

## License

MIT — see [LICENSE](LICENSE). Not affiliated with Microsoft.
