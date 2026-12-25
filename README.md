# Dynamic Island for Windows

A sleek, lightweight, native-feeling Windows 11 desktop overlay inspired by Apple's Dynamic Island, built with **.NET 10, WPF, WinRT GSMTC, and Core Audio (WASAPI)**.

## Quick Start

Run the ready-to-use self-contained build directly (no separate runtime install or admin rights required):

```powershell
.\publish\DynamicIsland.exe
```

- **Default Toggle Hotkey:** `Ctrl + Alt + I` (customizable in Settings)
- **System Tray Icon:** Left-click to show/hide; right-click for **Hide**, **Pause Auto-Expand (DND)**, **Settings**, **Restart Media Service**, and **Exit**.

## Features

- **Floating Glass Pill Overlay:** Borderless, per-pixel transparent, top-center pill (`WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) that **never steals focus** when clicked and passes mouse clicks straight through (`WM_NCHITTEST -> HTTRANSPARENT`) outside the visible pill bounds.
- **Interruptible Spring Physics:** Custom damped-spring animation controller driving width, height, corner radius, opacity, and content fades. Automatically unsubscribes from `CompositionTarget.Rendering` when settled (~0% idle CPU/GPU).
- **Event-Driven Media Integration (GSMTC):**
  - Detects active media sessions (Spotify, Chrome, Edge, Firefox, Brave, Windows Media Player, Apple Music, Tidal, etc.) using Windows Global System Media Transport Controls.
  - Displays album artwork/thumbnails (cached with bounded LRU + dynamic dominant-color ambient glow), title, artist/channel, media type (`Music` / `Video`), and playback status.
  - Strictly capability-gated controls (Previous, Play/Pause, Next, Seek) — unsupported actions are disabled honestly, and the timeline/scrubber is hidden when an app does not expose duration metadata.
  - Live elapsed time interpolation (`Position + (Now - LastUpdatedTime) * Rate`) that only ticks while the expanded media view is open and actively playing.
- **Multi-App Session Switcher:**
  - Click the app badge inside the expanded pill to view all active media sessions with icons, names, playing/paused status, and current track titles.
  - Switch instantly between apps with **Pin** vs **Auto-Follow** mode and automatic fallback if a pinned app closes.
  - Separates non-SMTC audio apps (such as stock VLC 3.x) into an honest **"Audio Only — No Playback Controls"** section with working per-app **WASAPI volume and mute** sliders.
- **Modular Quick Panel & Secondary Features:**
  - Live clock & date, battery status (automatically hidden on desktop PCs without a battery), display brightness control (**WMI** for laptop panels and debounced async **DDC/CI** for supported external monitors), system volume HUD, and quick actions (Mute, DND, Hide, Settings).
- **Multi-Monitor, DPI & Fullscreen Aware:**
  - Per-monitor DPI v2 aware; works across mixed resolutions and orientations (e.g. horizontal primary + vertical secondary monitors).
  - Event-driven fullscreen detector (`SetWinEventHook` + `SHQueryUserNotificationState`) hides the overlay during fullscreen videos, games, and presentations.
- **Live Settings UI & Persistence:**
  - Settings saved atomically to `%APPDATA%\DynamicIsland\settings.json` with live preview.
  - Customize monitor, X/Y offset, scale, opacity, idle style (`Minimal Pill`, `Ultra-Slim Notch`, `Auto-Hide`), animation speed (`Slow`, `Normal`, `Fast`, `Reduced Motion`), accent color (dynamic from artwork or custom hex), hover dwell delay, auto-expand rules, ignored apps, startup launch (`HKCU\...\Run`), and secondary modules.

## Honest Windows API Limitations

- **Stock VLC 3.x / non-SMTC apps:** Do not publish GSMTC playback controls by default. Rather than showing fake transport buttons, Dynamic Island detects them via WASAPI and exposes working per-app volume and mute under *Audio Only*.
- **Browser Tabs:** Chromium browsers (Chrome, Edge, Brave) and Firefox consolidate media into a single GSMTC session per browser instance rather than exposing separate controls for every background tab.
- **Volume & Mute:** GSMTC does not provide volume control; Dynamic Island uses **WASAPI** (`IAudioEndpointVolume` for master volume and aggregated `IAudioSessionManager2` / `ISimpleAudioVolume` for per-app volume).
- **External Monitor Brightness:** Uses DDC/CI on a debounced background thread; automatically reports unsupported if the monitor disables DDC/CI.
- **Windows Toast Notifications:** Mirroring OS notifications via `UserNotificationListener` requires MSIX package identity on Windows; unpackaged desktop apps cannot access it reliably, so Dynamic Island keeps notifications internal (track/session banners, volume HUD, low battery alerts, action feedback).

## Project Structure

```text
DynamicIsland/
├── DynamicIsland.sln
├── src/
│   ├── DynamicIsland.Core/         # Pure models, timeline interpolator, spring physics, state machine, settings
│   ├── DynamicIsland.Platform/     # GSMTC, WASAPI, Win32 overlay/hotkey, monitors/DPI, fullscreen, battery, brightness, tray
│   ├── DynamicIsland.App/          # WPF overlay UI, spring animation controller, settings window, logging
│   └── DynamicIsland.Diagnostics/  # CLI probe for live Windows API inspection
└── tests/
    └── DynamicIsland.Core.Tests/   # xUnit tests for Core logic
```

## Build, Test & Diagnostics

```powershell
# Using per-user .NET 10 SDK (or system dotnet if installed)
$dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"
$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"

# Run diagnostics probe
& $dotnet run --project src\DynamicIsland.Diagnostics\DynamicIsland.Diagnostics.csproj -- --once

# Run unit tests
& $dotnet test DynamicIsland.sln -c Release

# Build & publish self-contained exe
& $dotnet publish src\DynamicIsland.App\DynamicIsland.App.csproj -c Release -r win-x64 --self-contained true -o publish
```

Logs are written to `%APPDATA%\DynamicIsland\logs\app.log`.

## System Requirements & Compatibility

- **Windows 11 (x64):** Fully supported (recommended).
- **Windows 10 (version 2004 / Build 19041 or newer, x64):** Supported — targets `net10.0-windows10.0.19041.0` so GSMTC, WASAPI, Per-Monitor DPI v2, and WMI/DDC-CI APIs are available. (Older Windows 10 builds < 2004 and Windows 7/8 are not supported.)
- **Desktops & Laptops:** Works on both. Battery status & low-battery alerts automatically hide on desktops without a battery; brightness uses WMI on laptop panels and DDC/CI on supported external monitors.
- **Windows on ARM (ARM64):** The prebuilt `win-x64` zip runs under x64 emulation, or you can publish natively with `-r win-arm64`.
- **macOS / Linux / Mobile:** Not supported (relies on Windows-only Win32, WPF, WinRT GSMTC, and WASAPI APIs).

## License

Licensed under the [MIT License](LICENSE).
