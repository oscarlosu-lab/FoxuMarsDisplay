# Changelog

## [v2.2.0] — 2026-12-26 — Wireless QR Panel, Home Assistant MQTT, Per-Game Profiles, Multi-GPU & 1-Click USB Diagnostics
- **Wireless Phone / Tablet Secondary Display (QR):** Built-in LAN `TcpListener` server (`WirelessPanelServer`, zero URL ACL elevation required) with pure ISO/IEC 18004 QR code generator (`QrCodeMatrix`, ECC-M versions 1–10), pairing token authentication, MJPEG live streaming (`/panel/stream`), Wake Lock viewer, fit/fill/fullscreen toggle, and 0% idle CPU rendering.
- **Home Assistant Telemetry Export (MQTT & HTTP):** Pure-.NET MQTT 3.1.1 publisher (`HomeAssistantMqttPublisher`) with optional TLS, LWT `online`/`offline`, Home Assistant auto-discovery payloads, numeric-only privacy-first telemetry, and authenticated `GET /api/homeassistant` endpoint.
- **Per-Game Automatic Theme Profiles & Browser Exclusion:** Added per-display `GameThemeRules` (`process -> theme`) with generic Game Mode fallback (`GameProfileMatcher`) and expanded browser/shell exclusion list (`chrome`, `msedge`, `firefox`, `brave`, `thorium`, `palemoon`, `maxthon`, `duckduckgo`, `qqbrowser`, `360se`, `sogouexplorer`).
- **Multi-GPU (`gpu2.*`, `gpu3.*`) & Lightweight FPS Sensor:** Expanded NVML + LibreHardwareMonitor enumeration to multi-GPU (`AdditionalGpus`, `GPU2*`/`GPU3*` tokens in `SensorSnapshot`, YAML themes, Telemetry tab, and `FOXU // STUDIO`), plus tiered `LightweightFpsProvider` (RTSS Shared Memory v2 → elevated native DXGI ETW → DWM frame delta fallback).
- **1-Click USB Diagnostic Report & CLI:** Read-only `UsbDiagnosticReporter` (`pnputil` EN/ES + Registry descriptor enrichment) with strict serial masking, GitHub issue prefill URL, WPF **Diagnose USB** buttons, and CLI `--diagnose` / `devices --report` / `--diagnose-json`.
- **Verification:** Full 5-language UI key parity (`en`, `es`, `fr`, `de`, `pt`), **`76/76` unit tests passing**, OpenCV QR decode `10/10`, and live Playwright + LAN + MQTT E2E verification.

## [v2.1.2] — 2026-12-08 — LHM Memory Leak Fix, Expanded USB LCD Catalog & Protocol Hardening
- **LibreHardwareMonitor Unbounded RAM Leak Fix (`HardwareSensorProvider`):** Explicitly disabled sensor history ring-buffer retention (`ValuesTimeWindow = TimeSpan.Zero`) across all hardware sensors, keeping long-running daemon memory flat (`~40 MB`).
- **Expanded USB LCD Catalog (`UsbDisplayCatalog`):** Added 9 new community-verified USB LCD VID:PID entries including XuanFang rev.B/C, Turing Smart Screen 5"/8.8", WeAct Studio, AX206, WCH CH340, Thermalright/TRCC, and MacroSilicon MS9132.
- **MS9132 & VMAX Transport Hardening (`MultiProtocolEncoders`, `SerialCdcVmaxBackend`):** Hardened packet framing, bounds validation, and error handling across USB LCD transports (`63/63` unit tests passing).

## [v2.1.1] — 2026-11-27 — Studio Rich-Text Editor, Color Palette & Manual Weather Location
- **Manual Weather Location (Sistema Tab):** Added Open-Meteo Geocoding city search with dropdown results, automatic IP geolocation fallback, 5-language live status indicator, `config.json` persistence, and `WEATHER_CITY` sensor support.
- **`FOXU // STUDIO` Rich-Text Editor:** Added virtualized font selector displaying each font in its own typeface (including theme-bundled fonts), dedicated font size controls (`−`, numeric input, `+`, `10–120` presets), Bold/Italic/Underline/Strikeout/Shadow toggles, Left/Center/Right alignment + 1-click Center on screen, and full `.smtheme` / `Setting.txt` / `theme.json` round-trip persistence.
- **Color Palette Dropdown & Static Text Sensor:** Added 48-swatch color palette popup with Transparent quick button and R/G/B/Opacity sliders for primary and background colors, plus `(Ninguno — Texto fijo)` sensor option for static labels.
- **Screen Card `Edit Theme` Action:** Added direct `✏️ Edit Theme` button next to `Download Themes` and `My Themes` on every connected screen card (`Download Themes — My Themes — Edit Theme — Local File`).

## [v2.1.0] — 2026-11-25 — Clean-Room Engine & Hardware Expansion
- **Serial Tile Differential Engine (`SerialTileDiffEngine` + Win32 Handle):** Replaced `SerialPort` with direct Win32 serial handles and a 16×16 tile dirty-rectangle differ with byte-budget pacing for high-FPS updates over bandwidth-limited USB serial displays.
- **Native WinUSB SLV3 Backend (`TurzxWinUsbBackend`):** Direct SetupAPI + WinUSB transport with DES-CBC 512-byte command framing (`VID_1CBE`) and constrained JPEG encoding, plus expanded `UsbDisplayCatalog` device registry (WeAct, Thermaltake HID, NZXT Kraken, Corsair Elite, Gigabyte AORUS).
- **Enhanced Media, Lyrics & Ambient Art:** Added `LyricsOffsetMs` timing slider (`-5000..+5000 ms`), browser/video title cleanup (`CleanTrackQuery`), automatic Deezer album-art fallback, and radial dominant-color ambient backgrounds in `SkiaThemeRenderer`.
- **Automatic Day/Night Brightness (`BrightnessSchedule`):** Configurable overnight or daytime brightness schedule evaluated automatically without overwriting user daytime presets.
- **Studio Proportional Canvas Scaler (`ThemeCanvasScaler`):** Automatic proportional widget scaling when switching target resolutions or screens in `FOXU // STUDIO`.
- **Local Web/REST Remote Control (`LocalHttpRemoteServer`):** Loopback HTTP server (`127.0.0.1`) with optional Bearer token authentication and built-in dark Web UI.

## [v2.0.0] — 2026-11-25 — Unicorn Engine
- **Native MP4 Video Backgrounds:** Zero-dependency Windows Media Foundation COM decoder (`MediaFoundationVideoDecoder`) converting `back.mp4` / `video.mp4` into hardware-ready `.sdac` WebP frame caches.
- **Full SOEYI `Setting.txt` & TURZX `theme.yaml` Parity:** Added `RingProgressBar`, decorative & bordered `BorderLine`, `GridLine` (`maxcount`, `Margin`, `Orientation`), `Text` `Title@` prefix + `TextAlignment` + `IsShowWidth`, `IsEnableItem` status icons, `AudioVisualizerControl`, `SonglyricsControl`, `SongIcon`, `foxu-theme-v1` JSON themes, and fixed `MEMORY.VIRTUAL` / `GPU.MEMORY` mappings.
- **Multi-Hardware USB Ecosystem:** Added `UsbDisplayCatalog` covering 6 hardware families (MacroSilicon MS9132/MS912C, HL-VMAX/SOEYI CDC, ArtInChip, TURZX Win207/Serial, Thermalright LY/HID/ChiZhu, MiraBox), live `SerialCdcVmaxBackend` & `TurzxSerialBackend`, and clean-room `MultiProtocolEncoders`.
- **Hardware Control & Recovery:** Real backlight dimming via `MSDISPLAYSDKWRRAPER.dll` (`MSDisplaySetBrightness`) with automatic software fallback, firmware query, and `UsbRecoveryHelper` (`pnputil`).
- **WASAPI Loopback FFT, Media & Telemetry:** 16-band Cooley-Tukey FFT spectrum analyzer, LRCLIB synced lyrics + iTunes album art with vinyl spin mode, Open-Meteo weather + ICMP ping, and optional AI quota sensors (`AI_CLAUDE`, `AI_CODEX`, `AI_GEMINI`).
- **Automation & Studio:** Foreground game auto-profile switching, idle screensaver switching, integrated WPF WYSIWYG Theme Editor (`ThemeEditorWindow`) with WCAG auto-contrast and `.smtheme` / `Setting.txt` exporter, GitHub Releases `UpdateChecker`, and CI workflow.

## [v1.1.0] — Universal Screen UX & Native TURZX YAML Engine
- Screen-first Gallery/Store UX, universal same-orientation + near-square AIO compatibility, `ThemeScaleMode`, `RemoteZipPreviewExtractor`, and embedded verified HF resolutions.

## [v1.0.0] — Initial Cyber-HUD Release
- Ultra-lightweight SkiaSharp renderer, SOEYI `.photo`/`.smtheme` loader, zero-UAC installer, and 5-language localization.
