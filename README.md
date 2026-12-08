# Power Plan Hub

[![Release](https://img.shields.io/github/v/release/neonekki/PowerPlanHub?style=flat-square)](https://github.com/neonekki/PowerPlanHub/releases/latest)
[![License](https://img.shields.io/github/license/neonekki/PowerPlanHub?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-111111?style=flat-square)](#requirements)

A modern, portable Windows power plan manager. Edit AC/DC settings, compare plans, import and export `.pow` files, and run power diagnostics from one clean black-glass app — with **nothing left running in the background**.

![Power Plan Hub](docs/screenshots/main.png)

## Features

- **Every plan in one place** — list, activate, duplicate, rename, describe and delete Windows power plans.
- **AC/DC editing that applies live** — change any visible setting for plugged-in and battery, with instant `powercfg` writes and a clear modified marker.
- **Side-by-side comparison** — see exactly which settings differ between two plans, per AC/DC side.
- **Import and export `.pow`** — bring plans between machines, or back up a plan as a file.
- **Diagnostics** — battery report, sleep study, last wake source, wake timers, wake-armed devices, available sleep states, and a full backup of every plan.
- **Restore default schemes** — put the standard Windows plans back with one click.
- **No background work** — no service, tray icon, watcher, scheduled task or polling timer. Power status is pushed by Windows via `WM_POWERBROADCAST`.
- **Remembers your place** — window size and position, last selected plan and current filter, stored in `%LOCALAPPDATA%\PowerPlanHub\settings.json`.
- **Black glass UI** — dark Fluent styling, translucent panels, rounded Windows 11 corners, Mica backdrop request and a slow animated background (pure XAML storyboards).

## Download

**[Download the latest release](https://github.com/neonekki/PowerPlanHub/releases/latest)** — `PowerPlanHub.exe` is a single self-contained x64 file. No .NET runtime needed.

Direct link: [PowerPlanHub.exe](https://github.com/neonekki/PowerPlanHub/releases/latest/download/PowerPlanHub.exe)

### Requirements

- Windows 10 or Windows 11, x64.
- Administrator rights. The app edits system-wide power settings, so it requests elevation on launch.

## Usage

1. Run `PowerPlanHub.exe` and accept the UAC prompt.
2. Pick a plan in the sidebar, then edit any setting. Changes apply immediately.
3. Use **Compare** to diff two plans, **Diagnostics** for power reports, and **Import .pow** to bring in a plan from another PC.

The search box, filter chips (`Visible`, `All`, `Hidden`, `Modified`), subgroup selector, group collapsing and bulk reset make large plans manageable.

## Build from source

Requires the .NET 8 SDK on Windows.

```powershell
dotnet build -c Release
```

Portable single-file publish:

```powershell
publish.cmd
```

The output is `dist\PowerPlanHub.exe`.

## How it works

- Reads and writes power settings through `powercfg` and documented registry access.
- Runs elevated only while the window is open.
- Adds no services, startup entries, drivers, shell extensions or scheduled tasks.
- Writes preferences once on close; reads them once on start.

## License

MIT — see [LICENSE](LICENSE). Not affiliated with Microsoft.