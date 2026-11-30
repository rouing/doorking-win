# DoorKing Gate Manager for Windows 11

Native Windows 11 desktop client for DoorKing Gate Manager, built with **WinUI 3**, **Windows App SDK 2.7**, and **.NET 10** for **ARM64** (Snapdragon / Windows on ARM) and **x64**.

## Features

- **Native Fluent Design:** Mica backdrop, extended custom title bar, Light/Dark/High Contrast theme support, and Windows 11 system tray quick-buzz menu.
- **Single-Instance Protocol Handling:** Registers `doorking://` (`doorking://sso/callback` and `doorking://invite`) and routes callbacks directly to the running window.
- **Security:** DPAPI (`CurrentUser`) encrypted session storage, optional Windows Hello app unlock, and step-up password confirmation for sensitive actions.
- **Resident Portal:** One-tap gate buzz with live status/cooldown, auto-remasking entry code with copy/reroll/PDF export, activity feed with native H.265 video & snapshot viewer, and support requests.
- **Staff Administration:** Resident directory with search, safe code generation, add/edit/delete dialogs, CSV export, transaction log with media viewer, live relay pulse/hold/cancel controls, controller diff preview/send/pull/reset, and real-time job logs.
- **Account & Security Settings:** Theme switcher, Windows Hello lock toggle, passkey/biometric key inventory, connected AI client revocation, and password updates.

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
