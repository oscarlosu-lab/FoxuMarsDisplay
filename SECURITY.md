[🇪🇸 Leer en Español](SECURITY_ES.md)

# Security Policy — FoxuMarsDisplay

## Supported Versions

| Version | Supported |
| --- | --- |
| Latest release (`main`) | Yes |
| Older releases | No (please update to the latest version) |

## Reporting a Vulnerability

**Do not report security vulnerabilities through public GitHub issues.**

Please submit a private report using GitHub Security Advisories:

- **GitHub Security Advisories:** <https://github.com/oscarlosu-lab/FoxuMarsDisplay/security/advisories/new>
- **Official Updates & Announcements:** <https://t.me/oscarlosu_lab>

Include:
1. A clear description of the vulnerability and potential impact.
2. Step-by-step reproduction instructions or a minimal proof of concept.
3. Affected version and operating system details.

We aim to acknowledge reports within **72 hours** and coordinate a fix and disclosure timeline with you.

## Release & Supply-Chain Verification

- Download official installers and binaries **only** from <https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases>.
- Verify file integrity against the published `SHA256SUMS.txt` checksums whenever provided.
- FoxuMarsDisplay communicates with USB displays locally and never collects telemetry or transmits credentials.
- All network features introduced in `v2.2.0` are **disabled by default** and opt-in:
  - **Local Web/REST remote:** loopback-only (`127.0.0.1`) with optional Bearer/query token.
  - **Wireless QR panel:** LAN-only browser viewer protected by a cryptographic pairing token.
  - **Home Assistant MQTT export:** connects only to your configured broker (optional TLS) and publishes numeric hardware metrics only — never window titles, game names, songs, or IP addresses.
  - **1-click USB diagnostics (`--diagnose`):** read-only PnP/Registry inspection that masks serial numbers and omits local folder paths.
