<div align="center">
  <img src="docs/icon.png" alt="DoorKing Gate Manager" width="96" />
  <h1>DoorKing Gate Manager for Windows 11</h1>
  <p><em>Native Windows 11 desktop client built with WinUI 3, Windows App SDK, and .NET 10 for ARM64 and x64.</em></p>
  <p>
    <a href="https://github.com/rouing/doorking-win/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/rouing/doorking-win/build.yml?branch=main&amp;style=flat-square&amp;logo=githubactions&amp;logoColor=white&amp;label=CI%20%2F%20MSIX" alt="CI / MSIX build" /></a>
    <a href="https://github.com/rouing/doorking-win/releases"><img src="https://img.shields.io/github/v/tag/rouing/doorking-win?style=flat-square&amp;label=version&amp;color=0078D4" alt="Version" /></a>
    <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt=".NET 10" />
    <a href="https://doorking-docs.docs7.io/windows/overview"><img src="https://img.shields.io/badge/docs-Docs7-00639b?style=flat-square" alt="Documentation" /></a>
    <img src="https://img.shields.io/github/last-commit/rouing/doorking-win?style=flat-square&amp;color=2EA44F" alt="Last commit" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue?style=flat-square" alt="MIT License" /></a>
  </p>
  <p>
    <a href="https://learn.microsoft.com/windows/apps/winui/winui3/"><img src="https://img.shields.io/badge/WinUI-3%20%C2%B7%20Windows%20App%20SDK-0078D4?style=flat-square" alt="WinUI 3 · Windows App SDK" /></a>
    <a href="https://github.com/rouing/doorking-win/releases"><img src="https://img.shields.io/badge/Arch-ARM64%20%C2%B7%20x64-0078D4?style=flat-square" alt="Arch ARM64 · x64" /></a>
    <a href="https://github.com/rouing/doorking-win/releases"><img src="https://img.shields.io/badge/Package-MSIX%20%C2%B7%20Portable-0078D4?style=flat-square" alt="MSIX and Portable" /></a>
  </p>
</div>

---

## Overview

**DoorKing Gate Manager for Windows 11** is a native desktop client for [`doorking-api`](https://github.com/rouing/doorking-api). Residents get one-tap gate buzz and entry codes from the main window or system tray; staff get directory editing, live relays, cameras, insights, board settings, and bridge management. `Doorking.Core` holds cross-platform logic; `Doorking.WinUI` handles XAML, DPAPI, Windows Hello, WinRT BLE, and MSIX packaging.

## Documentation

- **Windows 11 guides:** [doorking-docs.docs7.io/windows/overview](https://doorking-docs.docs7.io/windows/overview)
- **API & OpenAPI 3.1:** [doorking-api.docs7.io](https://doorking-api.docs7.io)
- **LLM index:** [doorking-docs.docs7.io/llms.txt](https://doorking-docs.docs7.io/llms.txt)

## Features

- **Windows 11 shell:** Mica backdrop, custom title bar, `Ctrl+K` Quick Jump, system tray menu, and single-instance `doorking://` deep links.
- **Auth & security:** DPAPI sessions, WebAuthn (`webauthn.dll`) passkeys, Windows Hello lock, OIDC SSO discovery, and resident social login (`https://` required except loopback).
- **Resident Portal:** One-tap buzz, remasking entry codes (4-digit Series 30/4E, 5-digit 1812), welcome PDFs, and native H.265 clips.
- **Admin Console:** Residents/Vendors directory (and 100-slot 1812 editor), transactions, Insights, `sendBlockers`-checked sync (with opt-in DK Cloud check-first sends, timed account fences, recovery actions, and SSE logs), schedules, and audit history.
- **Settings & bridges:** Series 30/4E tabs, metadata-driven 1812 cards, custom domains/SMTP, `p4-eth`/`p4-wifi6`/`p4-nano` bridge admin (LAN DNS-SD and WinRT BLE setup), dormant-setting `InfoBar` notices for inactive board/portal/SMTP/hub-slug/camera-relay/radio values, and raw/out-of-range value preservation without silent clamping.
- **Packaging:** Certum-signed ARM64/x64 `.msix`, `.msixbundle`, and portable `.zip` releases, plus Microsoft Store `.msixupload`.

## Requirements

- **Windows 11** (or 10 build 19041+), **.NET 10 SDK**, **[WinApp CLI](https://github.com/microsoft/WinAppCli) 0.8+**, and [`doorking-api`](https://github.com/rouing/doorking-api) over `https://`.

## Quick Start

Download signed ARM64/x64 `.msixbundle` or portable `.zip` builds from [GitHub Releases](https://github.com/rouing/doorking-win/releases), or run from source:

```powershell
git clone https://github.com/rouing/doorking-win.git && cd doorking-win
winapp run .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64   # or --arch x64
winapp package .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64 --cert .\devcert.pfx
```

## Development & Tests

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
dotnet format src/Doorking.Core/Doorking.Core.csproj --verify-no-changes
dotnet tool restore && dotnet xstyler --directory src --recursive --passive
```

Register new API DTOs in `DoorkingJsonContext` (`System.Text.Json` source generation).

## Contributing

PRs welcome. Run core tests, `dotnet format --verify-no-changes`, and `dotnet xstyler` before opening a PR and keep fixtures free of private site names, phones, hostnames, and secrets.

## Related Repositories

| Repository | Docs | Description |
| --- | --- | --- |
| [`rouing/doorking-api`](https://github.com/rouing/doorking-api) | [Docs](https://doorking-api.docs7.io) | Headless Fastify REST API, PostgreSQL 18, DKS Cloud SOAP & direct transports, Series 30 / 4E / 1812 codecs, and OpenAPI 3.1 |
| [`rouing/doorking-webui`](https://github.com/rouing/doorking-webui) | [Docs](https://doorking-docs.docs7.io/web-ui/overview) | React 19 + `floor/material` + Vite 8 PWA with Web Serial (`local_serial`) and live bridge provisioning |
| [`rouing/doorking-mcp`](https://github.com/rouing/doorking-mcp) | [Docs](https://doorking-mcp.docs7.io) | `@rouing/doorking-mcp` server with stdio & Streamable HTTP, OAuth 2.1, and per-relay `mcpGrant` scopes |
| [`rouing/doorking-protocol`](https://github.com/rouing/doorking-protocol) | [Docs](https://doorking-protocol.docs7.io) | Browser-safe `@rouing/doorking-protocol` package for Series 30/4E & 1812 streams, bridge-host helpers, and API contracts |
| [`rouing/doorking-android`](https://github.com/rouing/doorking-android) | [Docs](https://doorking-docs.docs7.io/android/overview) | Native Kotlin + Compose Material 3 app for Android, Glance Wear OS widgets, Android Auto, and AppFunctions |
| **[`rouing/doorking-win`](https://github.com/rouing/doorking-win)** | [Docs](https://doorking-docs.docs7.io/windows/overview) | Native Windows 11 WinUI 3 + Windows App SDK + .NET 10 desktop client (ARM64 & x64) |
| [`rouing/doorking-lora-bridge`](https://github.com/rouing/doorking-lora-bridge) | [Docs](https://doorking-docs.docs7.io/bridge/overview-and-variants) | ESP32-P4 Rev 3.x RS-232/LoRa USB-to-WSS bridge firmware (ESP-IDF v6.1.1; `p4-eth`, `p4-wifi6`, `p4-nano`) |
| [`rouing/doorking-docker`](https://github.com/rouing/doorking-docker) | [Docs](https://doorking-docs.docs7.io/deploy/compose-and-caddy) | Public Docker Compose + Caddy On-Demand TLS deployment consuming multi-arch GHCR images |
| [`rouing/doorking-alexa`](https://github.com/rouing/doorking-alexa) | [Docs](https://doorking-docs.docs7.io/alexa/overview) | Stateless AWS Lambda (`nodejs26.x`, `arm64`, zero runtime deps) adapter for Alexa Smart Home v3 |
| [`rouing/doorking-docs`](https://github.com/rouing/doorking-docs) | [Docs](https://doorking-docs.docs7.io) | Unified Docs7 documentation portal (`productGroups`) for the DoorKing Gate Manager ecosystem |

## Disclaimer

DoorKing Gate Manager is an independent open-source project and is not affiliated with, endorsed by, or sponsored by DoorKing, Inc. (DKS).

## License

Licensed under the [MIT License](LICENSE).

*Last reviewed: 2027-01-02*
