# DoorKing Gate Manager for Windows 11

Native Windows 11 desktop client for DoorKing Gate Manager, built with **WinUI 3**, **Windows App SDK 2.7**, and **.NET 10** for **ARM64** (Snapdragon / Windows on ARM) and **x64**.

## Features

- **Native Fluent Design:** Mica backdrop, extended custom title bar, Light/Dark/High Contrast theme support, `Ctrl+K` Quick Jump command palette, and Windows 11 system tray quick-buzz menu.
- **Single-Instance Protocol Handling:** Registers `doorking://` (`doorking://signin?server=...`, `doorking://invite?server=...&token=...`, `doorking://configure?server=...`, and `doorking://sso/callback`) and routes deep links directly to the running window, auto-filling the server URL with no hardcoded default server required.
- **Custom Per-Gate Domains, Branding & Email-First OIDC SSO:** Configure per-gate custom domains (`community.example.org`) with CNAME/A/AAAA and `_doorking-verify` TXT DNS verification in System Settings; displays custom per-gate community display names, logos, and accent colors across sign-in, app headers, and the Resident Portal; dynamically reveals per-gate branding and staff/admin OIDC Single Sign-On buttons as you type your email or username on the login page (`POST /api/auth/lookup`).
- **Security & Native Passkeys:** DPAPI (`CurrentUser`) encrypted session storage, native Windows WebAuthn (`webauthn.dll`) passkey sign-in, passkey registration, and step-up verification, optional Windows Hello app unlock, and password step-up confirmation.
- **Resident Portal:** One-tap gate buzz with live status/cooldown, auto-remasking entry code with copy/reroll/PDF export, activity feed with native H.265 video & snapshot viewer, and support requests.
- **Staff Administration:** Split **Residents** and **Vendors** directory tabs with search, safe code generation, add/edit/delete dialogs, and CSV export; transaction log with media viewer; **Insights** with hourly volume chart, 180-day window, dormant codes, and unknown-card camera snapshots; live relay pulse/hold/cancel controls; **History** with Gate users, Past pulls archive, collapsible **Email Delivery Log**, and revertible Events; broken-out **Board Settings** tabs (Facility Codes, Holidays, Security Levels, Hold Open, Display, Anti-Pass Back, Elevators, Relays, and Gate Settings); **System Settings** with unified **Gate Users** (Create User and Admin Edit User dialogs for role, email, phone, per-user SSO mode (`off` / `optional` / `required`), force password reset, delete MFA, resend invite, and resident portal removal), **Community Branding** (per-gate display name, URL slug, accent color, and logo upload/removal), **Custom Domain** (FQDN binding, CNAME/A/AAAA and `_doorking-verify` TXT DNS verification, one-click copy, and removal warnings), **Single Sign-On (OIDC)** (Google Workspace, Microsoft Entra ID, Okta, and Custom OIDC presets, multi-URI `redirectUris`, inline **Test Discovery**, and **Apply to all staff/admins** bulk enforcement), **Email & Gate Alerts** (extra email recipients, repeated denied entry code alerts, admin audit alerts, and Send test alert), Dahua P2P **Cameras** configuration with true MJPEG live camera streaming, **Gate Configuration**, **Working Copy Files**, Scoped API Keys, and Webhooks; plus controller diff preview/send/pull/reset and real-time job logs.
- **Account & Security Settings:** Theme switcher, per-category Email & Push alert toggles, Windows Hello lock toggle, native WebAuthn passkey registration and revocation, biometric key inventory, SSO identities, device approval code, connected AI client revocation, and password updates.

## Architecture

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

## Prerequisites (Windows 11)

- Windows 11 (or Windows 10 2004 / 19041+) with **Developer Mode** enabled
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [WinApp CLI](https://github.com/microsoft/WinAppCli) 0.7+ (`winget install Microsoft.WinAppCli`)

## Local Build & Run

### Run tests (`Doorking.Core.Tests`)

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
```

### Generate icon assets from SVG (optional)

```powershell
winapp manifest update-assets .\src\Doorking.WinUI\Assets\icon.svg --manifest .\src\Doorking.WinUI\Package.appxmanifest
```

### Build and launch on Windows ARM64 (or x64)

```powershell
# ARM64 (Windows on ARM)
winapp run .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64

# x64
winapp run .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch x64
```

### Create a signed local MSIX package

```powershell
winapp cert generate --manifest .\src\Doorking.WinUI\Package.appxmanifest
winapp cert install .\devcert.pfx
winapp package .\src\Doorking.WinUI\Doorking.WinUI.csproj --arch arm64 --cert .\devcert.pfx
```

## CI & Release Packaging

GitHub Actions (`.github/workflows/build.yml`) automatically:

1. Runs `Doorking.Core.Tests` on `ubuntu-latest`.
2. Builds `Doorking.WinUI` on `windows-latest` for both `ARM64` and `x64` (including XAML compilation and `WinUIAnalyzer` checks).
3. Packages unsigned `.msix` installers via `winapp package --no-sign` and self-contained portable `.zip` archives (`WindowsPackageType=None`).
4. Publishes all four artifacts to a GitHub Release when a `v*` tag is pushed.
