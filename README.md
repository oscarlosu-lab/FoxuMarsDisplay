<p align="center">
  <img src="docs/images/hero-banner.png" alt="FoxuMarsDisplay - source-available SOEYI replacement for Mars Gaming VMAX USB LCD screens" width="100%">
</p>

# FoxuMarsDisplay — Source-Available SOEYI Alternative for Mars Gaming VMAX & USB LCD PC Case Screens

🌐 **Language:** **English** | [Español](README_ES.md)

[![Release](https://img.shields.io/github/v/release/oscarlosu-lab/FoxuMarsDisplay?color=FF6419&label=release)](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/oscarlosu-lab/FoxuMarsDisplay/total?style=flat-square&logo=github&color=FF1F4B&label=Downloads)](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases)
[![License: Proprietary v1.0](https://img.shields.io/badge/license-Proprietary%20v1.0-FFB820)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4)](#download--install)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](#build--test-from-source)
[![SkiaSharp](https://img.shields.io/badge/render-SkiaSharp-B57BFF)](#key-features)
[![Languages](https://img.shields.io/badge/languages-15%20auto--detected%20%2B%20RTL-3EE08F)](#key-features)
[![Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/oscarlosu)

> **FoxuMarsDisplay v2.3.0** is a free for personal use, source-available, ultra-lightweight Windows engine that drives **Mars Gaming VMAX**, **SOEYI**, **MacroSilicon MS912C / MS9132**, **TURZX / Turing (Serial & WinUSB)**, **ArtInChip**, **Thermalright / ChiZhu / MiraBox**, and an expanded USB display catalog — with **15 auto-detected languages (including Arabic RTL)** and an always-visible **`EN ↔ System` quick language switcher**, a **friendly UX overhaul** with collapsed *Advanced & Integrations*, a **per-screen automatic theme slideshow editor** (intervals, reorder, shuffle, *Next Now*), a built-in **cloud theme store (`799+` curated themes in `catalog_v2.json`)**, **wireless phone/tablet secondary display via QR code**, **Home Assistant MQTT auto-discovery & `/api/homeassistant`**, **per-game automatic theme profiles with browser exclusion**, **multi-GPU (`gpu2.*`/`gpu3.*`) & lightweight FPS sensors**, **1-click USB diagnostic reports (`--diagnose`)**, **native MP4 video backgrounds**, **WASAPI 16-band audio FFT**, **LRCLIB synced lyrics with ms offset**, **manual weather city selector**, **automatic night brightness**, **local Web/REST remote control**, **integrated `FOXU // STUDIO` WYSIWYG rich-text Theme Editor**, **zero-UAC permanent install**, **~0.6 % CPU**, and **~60 MB RAM**. No SOEYI software required.

---

## Download & Install

1. Go to the **[latest release](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases/latest)** and download **`FoxuMarsDisplay_Setup.exe`** (~25 MB).
2. Run it (one UAC prompt, **only for installing**) — it installs permanently to `C:\Program Files\FoxuMarsDisplay`.
3. Autostart is created as a scheduled task, so the app starts with Windows in the tray **without any UAC prompt**.

**Requirements:** Windows 10/11 x64 · [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) · your USB LCD connected (MSDisplay driver, same one SOEYI uses).

> The installer bundles the USB display SDK libraries, so **SOEYI does not need to be installed** (you can uninstall it).

---

## Screenshots

### Connected USB displays — live preview, brightness, rotation, 0 errors
![FoxuMarsDisplay dashboard with two live USB LCD screens: 320x240 horizontal and 360x960 vertical](docs/images/screens-dashboard.png)

### Built-in cloud theme store — 799+ curated themes with live thumbnails
![FoxuMarsDisplay cloud theme store showing 799+ SOEYI, TURZX and community themes with resolution and orientation filters](docs/images/cloud-store.jpg)

### Unified gallery — filter by orientation and resolution, click to zoom, apply in one click
![FoxuMarsDisplay unified theme gallery with vertical, horizontal and square filters](docs/images/unified-gallery.jpg)

### Real-time hardware telemetry — CPU, multi-GPU (NVML + LHM), FPS, RAM and network
![FoxuMarsDisplay real-time telemetry for CPU temperature, GPU temperature, memory and network](docs/images/telemetry.png)

---

## Benchmark: FoxuMarsDisplay vs stock SOEYI

| | Stock SOEYI | **FoxuMarsDisplay** |
|---|---|---|
| CPU usage (2 screens, steady state) | ~6–12 % | **~0.6–0.9 %** |
| RAM | ~300–600 MB | **~60 MB** |
| MS9132 screen rebooting every ~8 s (OSD watchdog) | possible | **Fixed — 2 Hz USB keep-alive** |
| UAC prompt on every start | yes | **No (installed scheduled task)** |
| Built-in theme store | no | **799+ (233+ official + community mirror)** |
| Wireless phone / tablet panel (QR) | no | **Yes — LAN MJPEG viewer, no app needed** |
| Home Assistant / MQTT auto-discovery | no | **Yes — MQTT 3.1.1 + `/api/homeassistant`** |
| Per-game themes & browser exclusion | no | **Yes — `GameThemeRules` + Game Mode** |
| 1-click USB diagnostics (`--diagnose`) | no | **Yes — masked read-only reports** |
| Per-screen theme slideshow (shuffle & reorder) | no | **Yes — built-in playlist editor** |
| Orientation / resolution filters + zoom preview | no | **Yes** |
| UI languages | limited | **15, auto-detected + Arabic RTL + `EN ↔ System`** |
| Source-available | no | **Yes (Proprietary v1.0)** |

*Measured on a real dual-screen setup (240×320 AIO + 360×960 vertical panel), 0 USB send errors.*

---

## Key Features

- **Zero-allocation SkiaSharp renderer** (BGRA8888) with native Media Foundation `.mp4` decoding, `.sdac` animation cache and dirty-checking → static themes cost ~0 % CPU.
- **Integrated `FOXU // STUDIO` WYSIWYG editor:** live font preview (including theme-bundled fonts), B/I/U/S/Shadow, alignment, 48-swatch RGBA palette, proportional canvas scaling, and `.smtheme` / `Setting.txt` / `theme.json` export.
- **Wireless phone / tablet secondary display (QR):** LAN `TcpListener` server (no URL ACL elevation needed) with built-in ISO/IEC 18004 QR code generator, pairing token auth, MJPEG streaming (`/panel/stream`), Wake Lock viewer, fit/fill/fullscreen toggle, and 0 % idle CPU rendering.
- **Home Assistant integration:** pure-.NET MQTT 3.1.1 publisher with optional TLS, LWT `online`/`offline`, auto-discovery payloads, numeric-only privacy-first telemetry, and authenticated `GET /api/homeassistant`.
- **Per-game automatic theme profiles:** map processes directly to themes per display (`GameThemeRules`) with generic Game Mode fallback and expanded browser/shell exclusion so fullscreen video never triggers Game Mode.
- **Multi-GPU & lightweight FPS sensors:** NVML + LibreHardwareMonitor enumeration (`gpu2.*`, `gpu3.*`) across Telemetry, YAML themes and Studio, plus tiered FPS detection (RTSS Shared Memory v2 → elevated DXGI ETW → DWM frame delta).
- **1-click USB diagnostic report:** read-only `pnputil` + Registry descriptor export with masked serials and no local paths from the UI (**Diagnose USB**) or CLI (`--diagnose` / `devices --report` / `--diagnose-json`).
- **Audio, lyrics, weather & automation:** WASAPI 16-band FFT spectrum, LRCLIB synced lyrics with ms offset, manual Open-Meteo weather city search, automatic day/night brightness schedule, and local Web/REST remote control (`127.0.0.1:47821`).
- **Per-screen automatic theme slideshow:** enable per display, pick interval presets (`30s`–`1h`), shuffle, add/remove/reorder themes, and skip with *Next Now* (automatically paused during active game/idle overrides).
- **AI Theme Prompt Studio:** generate tailored prompts for ChatGPT, Gemini, Flux, Ideogram, Midjourney (`--ar`/`--no`), or complete `foxu-theme-v1` JSON layouts matched to your display's exact aspect ratio — with 1-click import straight into `FOXU // STUDIO`.
- **Community Theme Sharing:** click **📤 Share Theme** from the Gallery, Store, or Studio to package your theme with a clean `preview.png` and submit it via GitHub Issues or Hugging Face.
- **15 global languages + Arabic RTL & quick switcher:** `en`, `es`, `zh-CN`, `ja`, `ko`, `de`, `fr`, `pt`, `hi`, `ar` (RTL with `LeftToRight` numeric/preview isolation), `ru`, `it`, `id`, `tr`, `pl` — auto-detected from Windows with an always-visible **`EN ↔ System`** header toggle and 100 % key parity.
- **Friendly UX for everyone:** clean everyday settings with jargon-free labels and recoverable error messages; power-user tools (`Web Remote`, `Home Assistant / MQTT`, `Lyrics sync offset`, cache/SOEYI actions) neatly tucked inside a collapsed *Advanced & Integrations* expander.
- **System tray** with automatic thumbnail RAM trim on minimize, single instance, and Named Pipe IPC (`FoxuMarsDisplay_IPC_v1`).

## Supported Hardware & Resolutions

| Chip / device family | Typical products | Resolutions |
|---|---|---|
| MacroSilicon **MS912C / MS9132 / MS9133 / MS9135** | Mars Gaming VMAX cases, SOEYI AIO / vertical panels | 240×320, 320×240, 360×960, 480×480, 1024×600 |
| **HL-VMAX / SOEYI CDC** & **ArtInChip** | SOEYI CH1L / VMAXC170 / Delta CW360 / AIC panels | 320×1480, 480×320, 480×480 |
| **TURZX / Turing** (Serial & WinUSB SLV3) | 2.1", 2.8", 3.5", 4.0", 5.0", 6.2", 6.5", 6.8", 8.8", 9.2" | 320×480, 480×480, 800×480, 480×1920, 462×1920 |
| **Thermalright / ChiZhu / MiraBox** | Trofeo Vision LY, HID LCD, Somore, MiraBox D92 | 320×320, 480×480, 1280×480, 1920×462 |
| **Phone / Tablet (Wireless QR Panel)** | Any mobile or tablet browser on local Wi-Fi | 360×960, 480×480, 480×800, 800×480, 1024×600 |

## Ecosystem

- **Built-in `FOXU // STUDIO`:** create, edit and push `.smtheme` themes live to connected displays.
- **Named Pipe IPC (`FoxuMarsDisplay_IPC_v1`):** query screen status and push themes live from local tools.
- **Home Assistant & Local REST API:** MQTT 3.1.1 auto-discovery plus `/api/status` and `/api/homeassistant`.

## Roadmap

See **[ROADMAP.md](ROADMAP.md)** and **[CHANGELOG.md](CHANGELOG.md)** for full release history. Next up (`v2.4.0+`):
1. Additional native HID/USB drivers for newly cataloged AIO and GPU edge displays.
2. One-click horizontal ↔ vertical layout adaptation presets in `FOXU // STUDIO`.
3. Local favorites/bookmarks synced with slideshow playlists.

## Build, Test & Diagnostics from Source

```powershell
dotnet build FoxuMarsDisplay.slnx -c Release
dotnet test tests/FoxuMarsDisplay.Core.Tests/FoxuMarsDisplay.Core.Tests.csproj -c Release   # 121/121 passing
.\scripts\Build-Installer.ps1   # produces dist\FoxuMarsDisplay_Setup.exe

# Read-only USB descriptor diagnostic report (serials masked)
src\FoxuMarsDisplay.Cli\bin\Release\net8.0-windows\FoxuMarsDisplay.Cli.exe --diagnose
src\FoxuMarsDisplay.Cli\bin\Release\net8.0-windows\FoxuMarsDisplay.Cli.exe --diagnose-json
```

The native USB SDK libraries are not redistributed in this repository; place `MSDISPLAYSDKWRRAPER.dll` and `AicUsbDisplay.dll` (x64) in `vendor/native/x64/` before building the installer.

## FAQ & Troubleshooting

**My MS9132 screen reboots / shows the OSD every few seconds.** Fixed in FoxuMarsDisplay with a 2 Hz keep-alive that does not cost render CPU.

**Can I use it without SOEYI installed?** Yes. `.photo` themes are extracted natively and the USB libraries are bundled in the installer.

**Does it ask for administrator rights every time?** No. Only the installer asks once. CPU temperature on some systems needs the optional *Admin (PawnIO)* button.

**Vertical 360×960 orientation:** Since `v1.0.1`, `VMAXC` vertical panels are automatically calibrated (`+180°` hardware offset) with upright live previews in *Displays*, while still allowing manual `0° / 90° / 180° / 270°` overrides.

## Support the project

If this saved you from the stock software, consider supporting development:

[![Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/oscarlosu)

## License & Disclaimer

[FoxuMarsDisplay Proprietary License v1.0](LICENSE) — Source-available, free for personal non-commercial use. **NOT Open Source.** Not affiliated with Mars Gaming, SOEYI, MacroSilicon or TURZX; all trademarks belong to their owners. Official themes are downloaded from their public source at the user's request.
