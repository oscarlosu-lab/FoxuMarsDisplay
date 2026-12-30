<p align="center">
  <img src="docs/images/hero-banner.png" alt="FoxuMarsDisplay - alternativa source-available a SOEYI para pantallas USB LCD Mars Gaming VMAX" width="100%">
</p>

# FoxuMarsDisplay — Alternativa Source-Available a SOEYI para Mars Gaming VMAX y Pantallas LCD USB de Caja de PC

🌐 **Idioma:** [English](README.md) | **Español**

[![Release](https://img.shields.io/github/v/release/oscarlosu-lab/FoxuMarsDisplay?color=FF6419&label=release)](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases/latest)
[![Descargas](https://img.shields.io/github/downloads/oscarlosu-lab/FoxuMarsDisplay/total?style=flat-square&logo=github&color=FF1F4B&label=Descargas)](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases)
[![Licencia: Propietaria v1.0](https://img.shields.io/badge/licencia-Propietaria%20v1.0-FFB820)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4)](#descarga-e-instalación)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](#compilar-y-probar-desde-el-código)
[![SkiaSharp](https://img.shields.io/badge/render-SkiaSharp-B57BFF)](#características)
[![Idiomas](https://img.shields.io/badge/idiomas-15%20autodetectados%20%2B%20RTL-3EE08F)](#características)
[![Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/oscarlosu)

> **FoxuMarsDisplay v2.3.0** es un motor gratuito para uso personal, source-available y ultra ligero para Windows que controla **Mars Gaming VMAX**, **SOEYI**, **MacroSilicon MS912C / MS9132**, **TURZX / Turing (Serie y WinUSB)**, **ArtInChip**, **Thermalright / ChiZhu / MiraBox** y un catálogo USB ampliado — con **15 idiomas autodetectados (incluido árabe RTL)** y botón rápido siempre visible **`EN ↔ Sistema`**, **UX rediseñada y amigable** con sección *Avanzado e integraciones* colapsada por defecto, **presentación automática de temas por pantalla** (intervalos, reordenar, aleatorio, *Siguiente ahora*), **tienda de temas integrada (`799+` temas curados en `catalog_v2.json`)**, **móvil/tablet como pantalla secundaria inalámbrica por QR**, **Home Assistant MQTT auto-discovery y `/api/homeassistant`**, **temas automáticos por juego con exclusión de navegadores**, **multi-GPU (`gpu2.*`/`gpu3.*`) y sensor FPS ligero**, **diagnóstico USB en 1 clic (`--diagnose`)**, **vídeos `.mp4` nativos**, **espectro de audio WASAPI FFT de 16 bandas**, **letras sincronizadas LRCLIB con ajuste en ms**, **selector manual de ciudad meteorológica**, **brillo nocturno automático**, **control remoto Web/REST local**, **editor visual WYSIWYG `FOXU // STUDIO`**, **instalación permanente sin UAC**, **~0,6 % de CPU** y **~60 MB de RAM**. No necesitas el software de SOEYI.

---

## Descarga e instalación

1. Ve a la **[última release](https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases/latest)** y descarga **`FoxuMarsDisplay_Setup.exe`** (~25 MB).
2. Ejecútalo (un aviso UAC, **solo para instalar**): se instala de forma permanente en `C:\Program Files\FoxuMarsDisplay`.
3. El autoarranque es una tarea programada: la app inicia con Windows en la bandeja **sin ningún aviso de UAC**.

**Requisitos:** Windows 10/11 x64 · [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) · pantalla USB LCD conectada (driver MSDisplay, el mismo que usa SOEYI).

> El instalador incluye las librerías del SDK USB, así que **no hace falta tener SOEYI instalado** (puedes desinstalarlo).

---

## Capturas

### Pantallas USB conectadas — vista previa en vivo, brillo, rotación, 0 errores
![Panel de FoxuMarsDisplay con dos pantallas USB LCD en vivo: 320x240 horizontal y 360x960 vertical](docs/images/screens-dashboard.png)

### Tienda de temas integrada — 799+ temas curados con miniaturas en vivo
![Tienda de temas de FoxuMarsDisplay con 799+ temas SOEYI, TURZX y comunitarios con filtros de orientación y resolución](docs/images/cloud-store.jpg)

### Galería unificada — filtra por orientación y resolución, zoom con un clic, aplica al instante
![Galería unificada de FoxuMarsDisplay con filtros vertical, horizontal y cuadrado](docs/images/unified-gallery.jpg)

### Telemetría de hardware en tiempo real — CPU, multi-GPU (NVML + LHM), FPS, RAM y red
![Telemetría en tiempo real de FoxuMarsDisplay: temperatura CPU, GPU, memoria y red](docs/images/telemetry.png)

---

## Comparativa: FoxuMarsDisplay vs SOEYI original

| | SOEYI original | **FoxuMarsDisplay** |
|---|---|---|
| CPU (2 pantallas, estable) | ~6–12 % | **~0,6–0,9 %** |
| RAM | ~300–600 MB | **~60 MB** |
| Pantalla MS9132 que se reinicia cada ~8 s (watchdog OSD) | posible | **Corregido — keep-alive USB a 2 Hz** |
| UAC en cada arranque | sí | **No (tarea programada instalada)** |
| Tienda de temas integrada | no | **799+ (233+ oficiales + espejo comunitario)** |
| Móvil / tablet inalámbrico (QR) | no | **Sí — visor MJPEG LAN, sin instalar app** |
| Home Assistant / MQTT auto-discovery | no | **Sí — MQTT 3.1.1 + `/api/homeassistant`** |
| Temas por juego y filtro de navegadores | no | **Sí — `GameThemeRules` + Modo Juego** |
| Diagnóstico USB 1-clic (`--diagnose`) | no | **Sí — informe solo lectura enmascarado** |
| Presentación automática de temas por pantalla | no | **Sí — editor de lista con aleatorio** |
| Filtros de orientación / resolución y zoom | no | **Sí** |
| Idiomas | limitados | **15, autodetectados + árabe RTL + `EN ↔ Sistema`** |
| Código visible (Source-Available) | no | **Sí (Propietaria v1.0)** |

*Medido en un equipo real con dos pantallas (AIO 240×320 + panel vertical 360×960), 0 errores de envío USB.*

---

## Características

- **Renderizador SkiaSharp sin asignaciones** (BGRA8888) con decodificación nativa `.mp4` (Media Foundation), caché `.sdac` y detección de cambios → los temas estáticos cuestan ~0 % de CPU.
- **Editor visual integrado `FOXU // STUDIO`:** vista previa de fuentes (incluidas las empaquetadas en temas), B/I/U/S/Sombra, alineación, paleta RGBA de 48 colores, escalado proporcional y exportación `.smtheme` / `Setting.txt` / `theme.json`.
- **Móvil / tablet como pantalla secundaria inalámbrica (QR):** servidor LAN `TcpListener` (sin elevación URL ACL) con generador QR ISO/IEC 18004 integrado, token de emparejamiento, stream MJPEG (`/panel/stream`), Wake Lock, ajuste *fit/fill/fullscreen* y 0 % de CPU en reposo.
- **Integración con Home Assistant:** cliente MQTT 3.1.1 puro en .NET con TLS opcional, LWT `online`/`offline`, auto-discovery, telemetría numérica privada y endpoint autenticado `GET /api/homeassistant`.
- **Temas automáticos por juego:** reglas `proceso -> tema` por pantalla (`GameThemeRules`) con fallback al Modo Juego y exclusión de navegadores/shell para evitar falsos positivos en vídeo a pantalla completa.
- **Multi-GPU y sensor FPS ligero:** enumeración NVML + LibreHardwareMonitor (`gpu2.*`, `gpu3.*`) en Telemetría, temas YAML y Studio, más detección FPS escalonada (RTSS Shared Memory v2 → DXGI ETW elevado → delta DWM).
- **Informe USB 1-clic:** exportación solo lectura (`pnputil` + registro) con seriales enmascarados y sin rutas locales desde la app (**Diagnosticar USB**) o CLI (`--diagnose` / `devices --report` / `--diagnose-json`).
- **Audio, letras, clima y automatización:** espectro FFT WASAPI de 16 bandas, letras sincronizadas LRCLIB con desfase en ms, buscador manual de ciudad Open-Meteo, brillo automático día/noche y control remoto Web/REST local (`127.0.0.1:47821`).
- **Presentación automática de temas por pantalla:** activa por pantalla, elige intervalo (`30 s`–`1 h`), orden aleatorio, añade/quita/reordena temas y salta con *Siguiente ahora* (se pausa automáticamente durante reglas de juego o inactividad).
- **Estudio de Prompts con IA:** genera prompts optimizados para ChatGPT, Gemini, Flux, Ideogram, Midjourney (`--ar`/`--no`) o diseños completos `foxu-theme-v1` JSON adaptados a la proporción exacta de tu pantalla, con importación en 1 clic a `FOXU // STUDIO`.
- **Compartir temas con la comunidad:** pulsa **📤 Compartir tema** desde la Galería, Tienda o Studio para empaquetar tu tema con vista previa `preview.png` y enviarlo a GitHub Issues o Hugging Face.
- **15 idiomas globales + árabe RTL y cambio rápido:** `en`, `es`, `zh-CN`, `ja`, `ko`, `de`, `fr`, `pt`, `hi`, `ar` (RTL con aislamiento `LeftToRight` en números/vistas previas/lienzo), `ru`, `it`, `id`, `tr`, `pl` — autodetectados de Windows con botón **`EN ↔ Sistema`** siempre visible y paridad 100 %.
- **UX amigable para cualquier usuario:** textos claros sin jerga técnica y errores recuperables; ajustes avanzados (*Control remoto Web*, *Home Assistant / MQTT*, *Desfase de letras*, caché y SOEYI) agrupados en la sección *Avanzado e integraciones* colapsada por defecto.
- **Bandeja del sistema** con liberación automática de RAM de miniaturas al minimizar, instancia única e IPC por Named Pipe (`FoxuMarsDisplay_IPC_v1`).

## Hardware y resoluciones compatibles

| Chip / familia de dispositivo | Productos habituales | Resoluciones |
|---|---|---|
| MacroSilicon **MS912C / MS9132 / MS9133 / MS9135** | Cajas Mars Gaming VMAX, paneles AIO / verticales SOEYI | 240×320, 320×240, 360×960, 480×480, 1024×600 |
| **HL-VMAX / SOEYI CDC** y **ArtInChip** | SOEYI CH1L / VMAXC170 / Delta CW360 / paneles AIC | 320×1480, 480×320, 480×480 |
| **TURZX / Turing** (Serie y WinUSB SLV3) | 2,1", 2,8", 3,5", 4,0", 5,0", 6,2", 6,5", 6,8", 8,8", 9,2" | 320×480, 480×480, 800×480, 480×1920, 462×1920 |
| **Thermalright / ChiZhu / MiraBox** | Trofeo Vision LY, HID LCD, Somore, MiraBox D92 | 320×320, 480×480, 1280×480, 1920×462 |
| **Móvil / Tablet (Panel inalámbrico QR)** | Cualquier navegador móvil o tablet en la misma Wi-Fi | 360×960, 480×480, 480×800, 800×480, 1024×600 |

## Ecosistema

- **`FOXU // STUDIO` integrado:** crea, edita y aplica temas `.smtheme` en vivo.
- **IPC por Named Pipe (`FoxuMarsDisplay_IPC_v1`):** consulta el estado y envía temas en vivo desde herramientas locales.
- **Home Assistant y API REST local:** MQTT 3.1.1 auto-discovery más `/api/status` y `/api/homeassistant`.

## Hoja de ruta

Consulta **[ROADMAP.md](ROADMAP.md)** y **[CHANGELOG.md](CHANGELOG.md)** para el historial completo. Próximamente (`v2.4.0+`):
1. Controladores nativos HID/USB adicionales para paneles AIO y de borde de GPU.
2. Plantillas de adaptación horizontal ↔ vertical en un clic dentro de `FOXU // STUDIO`.
3. Favoritos y colecciones locales sincronizadas con las listas de presentación.

## Compilar, probar y diagnosticar desde el código

```powershell
dotnet build FoxuMarsDisplay.slnx -c Release
dotnet test tests/FoxuMarsDisplay.Core.Tests/FoxuMarsDisplay.Core.Tests.csproj -c Release   # 121/121 superados
.\scripts\Build-Installer.ps1   # genera dist\FoxuMarsDisplay_Setup.exe

# Informe de descriptores USB solo lectura (seriales enmascarados)
src\FoxuMarsDisplay.Cli\bin\Release\net8.0-windows\FoxuMarsDisplay.Cli.exe --diagnose
src\FoxuMarsDisplay.Cli\bin\Release\net8.0-windows\FoxuMarsDisplay.Cli.exe --diagnose-json
```

Las librerías nativas del SDK USB no se redistribuyen en este repositorio; coloca `MSDISPLAYSDKWRRAPER.dll` y `AicUsbDisplay.dll` (x64) en `vendor/native/x64/` antes de generar el instalador.

## Preguntas frecuentes

**Mi pantalla MS9132 se reinicia / muestra el OSD cada pocos segundos.** Corregido en FoxuMarsDisplay con un keep-alive a 2 Hz que no consume CPU de render.

**¿Funciona sin SOEYI instalado?** Sí. Los temas `.photo` se extraen de forma nativa y las librerías USB van en el instalador.

**¿Pide permisos de administrador cada vez?** No. Solo el instalador, una vez. La temperatura de CPU en algunos equipos necesita el botón opcional *Admin (PawnIO)*.

**Orientación vertical 360×960:** Desde `v1.0.1`, los paneles verticales `VMAXC` se calibran automáticamente (`+180°` por hardware) manteniendo la vista previa siempre al derecho en *Pantallas*, con ajuste manual `0° / 90° / 180° / 270°` disponible.

## Apoya el proyecto

Si te ha librado del software original, puedes apoyar el desarrollo:

[![Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/oscarlosu)

## Licencia y aviso legal

[FoxuMarsDisplay Proprietary License v1.0](LICENSE) — Source-available, gratuito para uso personal no comercial. **NO es Open Source.** Sin afiliación con Mars Gaming, SOEYI, MacroSilicon ni TURZX; todas las marcas pertenecen a sus propietarios. Los temas oficiales se descargan de su fuente pública a petición del usuario.
