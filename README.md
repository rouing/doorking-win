<div align="center">
  <img src="docs/icon.png" alt="DoorKing Gate Manager" width="96" />

  <h1>DoorKing Gate Manager for Windows 11</h1>

  <p><em>Native Windows 11 desktop client built with WinUI 3, Windows App SDK, and .NET 10 for ARM64 and x64.</em></p>

  <p>
    <a href="https://github.com/rouing/doorking-win/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/rouing/doorking-win/build.yml?branch=main&style=flat-square&logo=githubactions&logoColor=white&label=CI%20%2F%20MSIX" alt="CI / MSIX Build" /></a>
    <a href="https://github.com/rouing/doorking-win/releases"><img src="https://img.shields.io/github/v/tag/rouing/doorking-win?style=flat-square&label=version&color=0078D4" alt="Version" /></a>
    <a href="https://github.com/rouing/doorking-win"><img src="https://img.shields.io/github/languages/top/rouing/doorking-win?style=flat-square&logo=dotnet&logoColor=white&color=512BD4" alt="Top Language" /></a>
    <a href="https://github.com/rouing/doorking-win/commits/main"><img src="https://img.shields.io/github/last-commit/rouing/doorking-win?style=flat-square&color=2EA44F" alt="Last Commit" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/github/license/rouing/doorking-win?style=flat-square&color=blue" alt="License: MIT" /></a>
  </p>

  <p>
    <a href="https://dotnet.microsoft.com/download/dotnet/10.0"><img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10" /></a>
    <a href="https://learn.microsoft.com/windows/apps/winui/winui3/"><img src="https://img.shields.io/badge/WinUI-3%20%C2%B7%20Windows%20App%20SDK-0078D4?style=flat-square" alt="WinUI 3 · Windows App SDK" /></a>
    <a href="https://github.com/rouing/doorking-win/releases"><img src="https://img.shields.io/badge/Arch-ARM64%20%C2%B7%20x64-0078D4?style=flat-square" alt="Arch ARM64 · x64" /></a>
  </p>
</div>

---

## Overview

**DoorKing Gate Manager for Windows 11** is a native desktop client for self-hosted [`doorking-api`](https://github.com/rouing/doorking-api) servers. It gives residents a one-tap gate buzz and entry-code portal with Windows 11 system tray access, and gives property managers a full desktop console for directory editing, live relay control, camera playback, board configuration, and DKS Cloud synchronization.

---

## Features

### Native Windows 11 Experience & Security
- **Fluent Design:** Mica backdrop, extended custom title bar, Light/Dark/High Contrast theme support, `Ctrl+K` Quick Jump command palette, and Windows 11 system tray quick-buzz menu.
- **Single-Instance Protocol Handling:** Registers `doorking://` (`doorking://signin?server=...`, `doorking://invite?server=...&token=<invite-token>`, `doorking://configure?server=...`, `doorking://sso/callback`, `doorking://social/callback`, and `doorking://approve?code=<code>`) and routes deep links directly to the running window, auto-filling the server URL with no hardcoded default server required.
- **Custom Per-Gate Domains, Branding & Email-First OIDC SSO:** Supports per-gate custom domains (`community.example.org`), custom community display names, logos, and accent colors across sign-in, app headers, and the Resident Portal; dynamically reveals per-gate branding and staff/admin OIDC Single Sign-On buttons as you type your email or username on the login page (`POST /api/auth/lookup`).
- **Resident Social Login:** Residents can sign in or accept community invitations with **Google**, **Microsoft**, **Apple**, **Facebook**, and **LinkedIn** via the system browser and `doorking://social/callback` deep-link relay (`POST /api/social/start` + `POST /api/social/native-exchange`). Social sessions scope access to Resident Portal units, show a `hasHiddenStaffGates` notice on the Gate Picker and Resident Portal when the user also holds staff roles, and lock sensitive security controls (`accountSecurityLocked`) until signed in with a password, passkey, or enterprise SSO.
- **Security & Native Passkeys:** DPAPI (`CurrentUser`) encrypted session storage, native Windows WebAuthn (`webauthn.dll`) passkey sign-in, passkey registration, and step-up verification, optional Windows Hello app unlock, and password step-up confirmation.

### Resident Self-Service Portal
- **One-Tap Gate Buzz:** Trigger authorized gate relays with live status and cooldown tracking from the main window or the system tray menu.
- **Entry Code & Welcome PDF:** Auto-remasking 4-digit keypad entry code with one-click copy, daily-capped code reroll, and printable resident instructions PDF export.
- **Unit Activity & Requests:** Personal gate activity feed with native H.265 video clip and snapshot viewer, unfamiliar-activity reporting, and self-service directory change requests.

### Staff & HOA Administration
- **Directory (`Residents` & `Vendors`):** Split directory tabs with instant search, safe non-colliding entry code generation, add/edit/delete dialogs, conflict resolution, and DoorKing CSV export.
- **Transactions, Cameras & Insights:** Full transaction log with authenticated snapshot and H.265 clip viewer, **Insights** dashboard with hourly volume chart, 180-day activity window, dormant codes, and unknown-card camera snapshots.
- **Live Relays & Controller Sync:** Recognizes all 8 gate connection types: the 7 server-initiated transports (**DKS Cellular** `dks_cellular`, **DKS Data over IP** `dks_data_ip`, **DKS VoIP Voice + Data** `dks_voip`, **IM Server Modem** `im_server_modem`, and server-enabled **Network (TCP)** `network_tcp`, **RS-232 Direct** `rs232`, and **Serial Bridge** `serial_bridge`, plus dual-panel `dksPhone` shared System IDs) alongside client-initiated **Local RS-232 (Web Serial)** (`local_serial`). Honors `capabilities.serverInitiated` (`SupportsServerInitiated`) and `capabilities.liveRelays` (`SupportsLiveRelays`) with capability-aware live relay pulse/hold/cancel controls, field-by-field diff preview before sending working-copy changes to the physical gate controller, pull/reset actions, and real-time Server-Sent Events job progress logs. On `local_serial` gates, server-initiated Pull, Send, and Live Relays controls are disabled with a clear desktop Web Serial hint while **Directory**, working-copy editing, **Transactions**, **Insights**, **History**, **Cameras**, **Board Settings**, and **Resident Portal** entry codes/activity continue working normally.
- **Schedules:** Create, edit, toggle, run, and delete automated schedules; on `local_serial` gates, schedule actions are restricted to server-side camera `snapshots` (`pull_snapshots`) with an inline desktop Web Serial notice.
- **History & Rollback:** Audit trail organized by **Gate users**, **Past pulls** archive, collapsible **Email Delivery Log**, and revertible **Events**.
- **Board Settings:** Dedicated tabs for Facility Codes, Holidays, Security Levels, Hold Open schedules, Display messages, Anti-Pass Back, Elevators, Relays, and Gate Settings.
- **System Settings:**
  - **Gate Users:** Create User and Admin Edit User dialogs covering role, email, phone, per-user SSO mode (`off` / `optional` / `required`), force password reset, delete MFA, resend invite, and resident portal removal.
  - **Community Branding & Custom Domain:** Per-gate display name, URL slug, accent color, logo upload/removal, FQDN custom domain binding (`community.example.org`), CNAME/A/AAAA and `_doorking-verify` TXT DNS verification, one-click copy buttons, and safe removal warnings.
  - **Single Sign-On (OIDC):** Google Workspace, Microsoft Entra ID, Okta, and Custom OIDC presets, multi-URI `redirectUris` copy buttons, inline **Test Discovery**, and **Apply to all staff/admins** bulk enforcement.
  - **Per-Gate Outbound Email:** Choose between **Platform** default delivery and **Custom SMTP** (BYO SMTP host, port, TLS mode, and AES-256-GCM encrypted credentials), configure a custom sender display name (`From Name`) and `Reply-To` address, reset to platform defaults, and verify delivery with **Send test email**.
  - **Email & Gate Alerts:** Extra alert recipients, repeated denied entry code alert thresholds, admin audit alerts, and **Send test alert**.
  - **Serial Bridge (`serial_bridge`) & Gate-Owned Bridges (`/api/gates/:phone/bridges`):**
    - **Inventory & Claiming:** View all bridges owned by the gate with live online/revoked status, board-variant badges (**P4 PoE Ethernet** `p4-eth` / **P4 Wi-Fi 6 + PoE** `p4-wifi6`), hardware-key source badges (**ECDSA eFuse** `ecdsa_efuse` / **Software NVS** `nvs_sw`), firmware version, and available update badges (`Update vX.Y.Z`). Claim a pending bridge with its 16-hex `deviceId`, display `name`, and 8-character Crockford Base32 `claimCode` (`XXXX-XXXX`, auto-formatted as you type, with optional immediate assignment to `serial_bridge`), switch a standby bridge to active (`PUT /api/gates/:phone/login`), rename, trigger capability-gated **Identify** (`identify_led`), **Revoke** (step-up), or **Forget** (step-up).
    - **Bridge Admin Overlay:** Each bridge opens a full-window overlay with seven tabs:
      - **Status & Logs:** Live hardware, network, USB serial, and LoRa radio status (Wi-Fi SSID/RSSI shown only on `p4-wifi6`), **Recover radio**, **Restart bridge**, and live bridge logs.
      - **Network & Server:** Hostname, server WebSocket URL, IPv4 DHCP/static settings (empty gateway/DNS clears saved static values), Wi-Fi credentials on `p4-wifi6`, and automatic-rollback trial polling.
      - **Device Settings:** Bridge configuration and local Security 2 credentials—issue a one-time local sign-in grant or reveal the offline break-glass user, with a **Hide** button that clears them from view.
      - **Radio & AT:** Configure **SH-L1A (E220)** radio settings (with DoorKing preset), **Waveshare** LoRa radio settings (sends only changed fields, up to 8 per save), or run the **AT console** (1 to 8 commands per batch, at most 6 `AT+VER` or `AT+HELP` commands).
      - **Firmware OTA & Audit:** Check GitHub Releases (`Update vX.Y.Z` badge), import releases in one click, run or abort board-variant-matched server OTA updates with live progress polling, push local OTA images over LAN or BLE (4 MiB max), and view bridge audit events.
    - **Provision Overlay (LAN & Bluetooth LE):** Discovers bridges on the LAN via DNS-SD (`_dks-bridge._tcp`) or manual private-LAN IPv4/`.local` host, or over Bluetooth LE (WinRT GATT). Supports Protocomm Security 2 (RFC 5054 3072-bit SRP6a + AES-256-GCM) sign-in with a one-time grant or break-glass user, **Save & Claim** in one step, and local `.bin` firmware flashing over LAN or BLE (4 MiB max).
    - **Console Sign-In Approval:** Approves a code-based (`XXXX-XXXX`) USB-C console sign-in from the **Approve console sign-in** button in System Settings or a `doorking://approve` deep link. Deep-linked approvals require confirming **"The code on the bridge console matches"** before submitting.
  - **Cameras, API Keys, Webhooks & Resident Portal:** Dahua/Amcrest P2P camera configuration with live MJPEG camera streaming, **Gate Configuration** (including `serial_bridge` bridge selection, read-only guard `UnknownConnTypeNote` if a future connection type is encountered, and preservation of saved `local_serial` gates and serial baud rate without resetting to `dks_cellular`, while requiring on-site desktop Web Serial verification for `local_serial` master code changes), **Working Copy Files**, Scoped API Keys, signed outbound Webhooks, and per-gate **Allow resident social sign-in** (`allowSocialLogin`) toggle.

### Account & Security Settings
- **Personal Preferences:** Theme switcher (System / Light / Dark), per-category Email & Push alert toggles, and Windows Hello lock toggle.
- **Credentials & Sessions:** Native WebAuthn passkey registration and revocation, biometric key inventory, linked enterprise SSO identities, **Linked Social Accounts** (`GET /api/me/social`, `POST /api/me/social/start`, `DELETE /api/me/social/:provider/:subject`) with `accountSecurityLocked` protection during resident social sessions, device approval code entry, **Connected AI Clients** OAuth grant revocation, and password updates.

---

## Installation

### Download Prebuilt Release (Recommended)

Download the latest installer or portable archive for your architecture (**ARM64** for Snapdragon / Windows on ARM, or **x64** for Intel / AMD) from [**GitHub Releases**](https://github.com/rouing/doorking-win/releases):

- **MSIX Bundle / Installer (`DoorkingGate-win.msixbundle`, `DoorkingGate-win-arm64.msix`, `DoorkingGate-win-x64.msix`):** Native packaged Windows 11 installation with automatic `doorking://` protocol registration, Authenticode-signed with a Certum Open Source Code Signing certificate (Microsoft Store packages are signed by Microsoft Store).
- **Portable Archive (`DoorkingGate-win-arm64-portable.zip`, `DoorkingGate-win-x64-portable.zip`):** Self-contained unpackaged executable (`WindowsPackageType=None`) with Certum Authenticode-signed application binaries (`DoorkingGate.exe`, `DoorkingGate.dll`, `Doorking.Core.dll`) that runs without MSIX installation.

---

## Local Build & Run

### Prerequisites (Windows 11)

- Windows 11 (or Windows 10 2004 / build 19041+) with **Developer Mode** enabled
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [WinApp CLI](https://github.com/microsoft/WinAppCli) 0.8+ (`winget install Microsoft.WinAppCli`)
- Running [`doorking-api`](https://github.com/rouing/doorking-api) backend over HTTPS

### Run Unit Tests (`Doorking.Core.Tests`)

`Doorking.Core` and its test suite target cross-platform .NET 10 and run on both Windows and Linux:

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
```

The WinUI project (XAML, WinRT Bluetooth, DNS-SD) is not covered by these tests. XAML compiles only on the `windows-latest` CI runner, so check the build workflow after pushing UI changes.

### Build and Launch (`winapp run`)

```powershell
# ARM64 (Snapdragon / Windows on ARM)
winapp run .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64

# x64
winapp run .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch x64
```

### Generate Icon Assets from SVG (Optional)

```powershell
winapp manifest update-assets .\src\Doorking.WinUI\Assets\icon.svg --manifest .\src\Doorking.WinUI\Package.appxmanifest
```

### Create a Locally Signed MSIX Package (`winapp package`)

```powershell
winapp cert generate --manifest .\src\Doorking.WinUI\Package.appxmanifest
winapp cert install .\devcert.pfx
winapp package .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64 --cert .\devcert.pfx
```

---

## Architecture

`Doorking.Core` holds everything that has no Windows dependency: API/SSE client, models, view models, deep-link parsing, and the bridge protocols (`BridgeLanClient`, `Sec2Client`, `BridgeBleProtocol`, `BridgeAdminHelpers`). `Doorking.WinUI` holds the XAML views and Windows-only services. The Bluetooth wire protocol (`BridgeBleProtocol`) lives in Core and is unit-tested on Linux; `WinRtBridgeBleClient` in WinUI only handles WinRT GATT transport. `OverlayHostService` hosts the full-window overlays.

```text
doorking-win/
├── src/
│   ├── Doorking.Core/        # Cross-platform models, API/SSE client, auth, domain helpers, ViewModels
│   └── Doorking.WinUI/       # WinUI 3 app, DPAPI/Hello/Media services, XAML pages, MSIX manifest
├── tests/
│   └── Doorking.Core.Tests/  # Unit tests (run on Linux and Windows)
└── .github/workflows/
    └── build.yml             # CI: Linux core tests + Windows ARM64 & x64 MSIX/portable builds
```

---

### Manifest Capabilities

`src/Doorking.WinUI/Package.appxmanifest` declares `internetClient`, `privateNetworkClientServer` (LAN bridge access and DNS-SD discovery), `runFullTrust`, and the `bluetooth` device capability (BLE provisioning and OTA). The portable build is unpackaged and does not use the manifest.

---

## CI & Release Packaging

GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml)) runs on every push, pull request, and `v*` release tag:

1. **Cross-Platform Core Tests:** Runs `Doorking.Core.Tests` on `ubuntu-latest`.
2. **ARM64 & x64 WinUI Compilation:** Builds `Doorking.WinUI` on `windows-latest` for both `ARM64` and `x64`, including XAML compilation, ReadyToRun (`PublishReadyToRun=true`), and `WinUIAnalyzer` checks.
3. **Dual Packaging Tracks & Code Signing:**
   - **Direct / GitHub Release track:** Packages `DoorkingGate-win-{arm64,x64}.msix` and self-contained `DoorkingGate-win-{arm64,x64}-portable.zip` archives, then Authenticode-signs the portable binaries, `.msix` installers, and `DoorkingGate-win.msixbundle` via Certum Open Source Code Signing (`.github/scripts/certum-sign.ps1`, SimplySign Cloud HSM + `signtool.exe` with RFC 3161 timestamping).
   - **Microsoft Store track:** Packages unsigned `DoorkingGate-store-{arm64,x64}.msix` with portable `.appxsym` debug symbols, bundles `DoorkingGate-store.msixupload`, and submits to the Microsoft Store via `msstore publish` when Partner Center credentials are configured.
4. **GitHub Release Publishing:** Attaches the `.msix`, `.msixbundle`, `.msixupload`, and `-portable.zip` artifacts to a GitHub Release whenever a `v*` tag is pushed.

---

## Related Repositories

| Repository | Description |
| --- | --- |
| [`rouing/doorking-api`](https://github.com/rouing/doorking-api) | Headless Fastify REST API, DKS Cloud sync engine, Dahua P2P camera capture, and PostgreSQL backend |
| [`rouing/doorking-webui`](https://github.com/rouing/doorking-webui) | React 19 + Material UI 9 Progressive Web App for staff administration and the Resident Self-Service Portal |
| [`rouing/doorking-mcp`](https://github.com/rouing/doorking-mcp) | Model Context Protocol (MCP) server for AI assistants (`stdio` and Streamable HTTP with OAuth 2.1) |
| [`rouing/doorking-android`](https://github.com/rouing/doorking-android) | Native Android app (Jetpack Compose, Glance home-screen widgets, Wear OS companion, Android Auto) |
| [`rouing/doorking-win`](https://github.com/rouing/doorking-win) | Native Windows 11 desktop client (WinUI 3, Windows App SDK, .NET 10 for ARM64 and x64) |
| [`rouing/doorking-docker`](https://github.com/rouing/doorking-docker) | Prebuilt multi-arch Docker Compose stack with PostgreSQL 18 and Caddy On-Demand TLS |
| [`rouing/doorking-docker-dev`](https://github.com/rouing/doorking-docker-dev) | Source-build Docker Compose stack with Git submodules and customizable frontend build arguments |

---

## Contributing

Issues and pull requests are welcome. Before opening a pull request, verify that cross-platform core tests pass:

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
```

---

## Disclaimer

DoorKing Gate Manager is an independent open-source project and is not affiliated with, endorsed by, or supported by DoorKing, Inc.

## License

Licensed under the **MIT License**. See [LICENSE](LICENSE) for details.
