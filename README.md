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

**DoorKing Gate Manager for Windows 11** is a native desktop client for self-hosted [`doorking-api`](https://github.com/rouing/doorking-api) servers. It gives residents a one-tap gate buzz and entry-code portal with Windows 11 system tray access, and gives property managers a full desktop console for directory editing, live relay control, camera playback, board configuration, and DKS Cloud synchronization. It manages three board families: Series 30 (`series30`), Series 4E (`series4e`, labelled `Series 4E (1803PC/1815/1817/1818)`), and DoorKing 1812 (`series1812`). See [Series 4E & Board Profile Support](#series-4e--board-profile-support) and [DoorKing 1812 Board Family Support](#doorking-1812-board-family-support).

---

## Features

### Native Windows 11 Experience & Security
- **Fluent Design:** Mica backdrop, extended custom title bar, Light/Dark/High Contrast theme support, `Ctrl+K` Quick Jump command palette, and Windows 11 system tray quick-buzz menu.
- **Single-Instance Protocol Handling:** Registers `doorking://` (`doorking://signin?server=...`, `doorking://invite?server=...&token=<invite-token>`, `doorking://configure?server=...`, `doorking://sso/callback`, `doorking://social/callback`, and `doorking://approve?code=<code>`) and routes deep links directly to the running window, auto-filling the server URL with no hardcoded default server required.
- **Custom Per-Gate Domains, Branding & Email-First OIDC SSO:** Supports per-gate custom domains (`community.example.org`), custom community display names, logos, and accent colors across sign-in, app headers, and the Resident Portal; dynamically reveals per-gate branding and staff/admin OIDC Single Sign-On buttons as you type your email or username on the login page (`POST /api/auth/lookup`).
- **Resident Social Login:** Residents can sign in or accept community invitations with **Google**, **Microsoft**, **Apple**, **Facebook**, and **LinkedIn** via the system browser and `doorking://social/callback` deep-link relay (`POST /api/social/start` + `POST /api/social/native-exchange`). Social sessions scope access to Resident Portal units, show a `hasHiddenStaffGates` notice on the Gate Picker and Resident Portal when the user also holds staff roles, and lock sensitive security controls (`accountSecurityLocked`) until signed in with a password, passkey, or enterprise SSO.
- **Security & Native Passkeys:** Server URLs require `https://`, with plain `http://` restricted to local loopback addresses (`localhost`, `127.0.0.1`, `::1`). Sessions are encrypted with DPAPI (`CurrentUser`), with native Windows WebAuthn (`webauthn.dll`) passkey sign-in, registration, and step-up verification, optional Windows Hello app unlock, and password step-up confirmation.

### Resident Self-Service Portal
- **One-Tap Gate Buzz:** Trigger authorized gate relays with live status and cooldown tracking from the main window or the system tray menu.
- **Entry Code & Welcome PDF:** Auto-remasking 4-digit keypad entry code (5 digits on DoorKing 1812 gates) with one-click copy, daily-capped code reroll, and printable resident instructions PDF export.
- **Unit Activity & Requests:** Personal gate activity feed with native H.265 video clip and snapshot viewer, unfamiliar-activity reporting, and self-service directory change requests.

### Staff & HOA Administration
- **Directory (`Residents` & `Vendors`):** Split directory tabs with instant search, safe non-colliding entry code generation, add/edit/delete dialogs, conflict resolution, and DoorKing CSV export.
- **Transactions, Cameras & Insights:** Full transaction log with authenticated snapshot and H.265 clip viewer, **Insights** dashboard with hourly volume chart, 180-day activity window, dormant codes, and unknown-card camera snapshots.
- **Live Relays & Controller Sync:** Recognizes all 8 gate connection types: the 7 server-initiated transports (**DKS Cellular** `dks_cellular`, **DKS Data over IP** `dks_data_ip`, **DKS VoIP Voice + Data** `dks_voip`, **IM Server Modem** `im_server_modem`, and server-enabled **Network (TCP)** `network_tcp`, **RS-232 Direct** `rs232`, and **Serial Bridge** `serial_bridge`, plus dual-panel `dksPhone` shared System IDs) alongside client-initiated **Local RS-232 (Web Serial)** (`local_serial`). Honors `capabilities.serverInitiated` (`SupportsServerInitiated`) and `capabilities.liveRelays` (`SupportsLiveRelays`) with capability-aware live relay pulse/hold/cancel controls, field-by-field diff preview before sending working-copy changes to the physical gate controller, pull/reset actions, and real-time Server-Sent Events job progress logs. On `local_serial` gates, server-initiated Pull, Send, and Live Relays controls are disabled with a clear desktop Web Serial hint while **Directory**, working-copy editing, **Transactions**, **Insights**, **History**, **Cameras**, **Board Settings**, and **Resident Portal** entry codes/activity continue working normally.
- **Schedules:** Create, edit, toggle, run, and delete automated schedules; on `local_serial` gates, schedule actions are restricted to server-side camera `snapshots` (`pull_snapshots`) with an inline desktop Web Serial notice.
- **History & Rollback:** Audit trail organized by **Gate users**, **Past pulls** archive, collapsible **Email Delivery Log**, and revertible **Events**.
- **Board Settings:** Dedicated tabs for Facility Codes, Holidays, Security Levels, Hold Open schedules, Display messages, Anti-Pass Back, Elevators, Relays, and Gate Settings on Series-30 and Series 4E gates, with inline Relay 0–2 entry-code range validation and capability-driven hiding of unsupported fields. DoorKing 1812 gates instead get a settings view generated from the server's field metadata (see [DoorKing 1812 Board Family Support](#doorking-1812-board-family-support)).
- **System Settings:**
  - **Gate Users:** **Create or Share Gate Access** and Admin Edit User dialogs covering role, email, phone, per-user SSO mode (`off` / `optional` / `required`), force password reset, delete MFA, resend invite, resident portal removal, and viewing or revoking pending gate share invitations.
  - **Community Branding & Custom Domain:** Per-gate display name, URL slug, accent color, logo upload/removal, FQDN custom domain binding (`community.example.org`), CNAME/A/AAAA and `_doorking-verify` TXT DNS verification, one-click copy buttons, and safe removal warnings.
  - **Single Sign-On (OIDC):** Google Workspace, Microsoft Entra ID, Okta, and Custom OIDC presets, multi-URI `redirectUris` copy buttons, inline **Test Discovery**, and **Apply to all staff/admins** bulk enforcement.
  - **Per-Gate Outbound Email:** Choose between **Platform** default delivery and **Custom SMTP** (BYO SMTP host, port, TLS mode, and AES-256-GCM encrypted credentials), configure a custom sender display name (`From Name`) and `Reply-To` address, reset to platform defaults, and verify delivery with **Send test email**.
  - **Email & Gate Alerts:** Extra alert recipients, repeated denied entry code alert thresholds, admin audit alerts, and **Send test alert**.
  - **Serial Bridge (`serial_bridge`) & Gate-Owned Bridges (`/api/gates/:phone/bridges`):**
    - **Inventory & Claiming:** View all bridges owned by the gate with live online/revoked status, board-variant badges (**P4 PoE Ethernet** `p4-eth` / **P4 Wi-Fi 6 + PoE** `p4-wifi6` / **P4 Nano** `p4-nano`), hardware-key source badges (**ECDSA eFuse** `ecdsa_efuse` / **Software NVS** `nvs_sw`), firmware version, and available update badges (`Update vX.Y.Z`). Claim a pending bridge with its 16-hex `deviceId`, display `name`, and 8-character Crockford Base32 `claimCode` (`XXXX-XXXX`, auto-formatted as you type, with optional immediate assignment to `serial_bridge`), switch a standby bridge to active (`PUT /api/gates/:phone/login`), rename, trigger capability-gated **Identify** (`identify_led`), **Revoke** (step-up), or **Forget** (step-up).
    - **Bridge Admin Overlay:** Each bridge opens a full-window overlay with seven tabs:
      - **Status & Logs:** Live hardware, network, USB serial, and LoRa radio status (Wi-Fi SSID/RSSI shown only on `p4-wifi6` and `p4-nano`), **Recover radio**, **Restart bridge**, and live bridge logs.
      - **Network & Server:** Hostname, server host (`serverHost`), IPv4 DHCP/static settings (empty gateway/DNS clears saved static values), Wi-Fi credentials on wireless-capable bridges, and automatic-rollback trial polling.
      - **Device Settings:** Bridge configuration and local Security 2 credentials: issue a one-time local sign-in grant or reveal the offline break-glass user, with a **Hide** button that clears them from view.
      - **Radio & AT:** Configure **SH-L1A (E220)** radio settings (with DoorKing preset), **Waveshare** LoRa radio settings (sends only changed fields, up to 8 per save), or run the **AT console** (1 to 8 commands per batch, within the 20,000 ms bridge timeout budget).
      - **Firmware OTA & Audit:** Check GitHub Releases (`Update vX.Y.Z` badge), import releases in one click, upload gate-scoped custom `.bin` firmware images (4 MiB max; global releases are uploaded from the web UI by server admins with `isServerAdmin`), run or abort board-variant-matched (`p4-eth`, `p4-wifi6`, `p4-nano`) server OTA updates with live progress polling, push local OTA images over LAN or BLE (4 MiB max), and view bridge audit events.
    - **Provision Overlay (LAN & Bluetooth LE):** Discovers bridges on the LAN via DNS-SD (`_dks-bridge._tcp`) or manual private-LAN IPv4/`.local` host, or over Bluetooth LE (WinRT GATT). Supports Protocomm Security 2 (RFC 5054 3072-bit SRP6a + AES-256-GCM) sign-in with a one-time grant or break-glass user, **Save & Claim** in one step, and local `.bin` firmware flashing over LAN or BLE (4 MiB max).
    - **Console Sign-In Approval:** Approves a code-based (`XXXX-XXXX`) USB-C console sign-in from the **Approve console sign-in** button in System Settings or a `doorking://approve` deep link. Deep-linked approvals require confirming **"The code on the bridge console matches"** before submitting.
  - **Cameras, API Keys, Webhooks & Resident Portal:** Dahua/Amcrest P2P camera configuration with live MJPEG camera streaming, **Gate Configuration** (including `serial_bridge` bridge selection, read-only guard `UnknownConnTypeNote` if a future connection type is encountered, and preservation of saved `local_serial` gates and serial baud rate without resetting to `dks_cellular`, while requiring on-site desktop Web Serial verification for `local_serial` master code changes), **Working Copy Files**, Scoped API Keys, signed outbound Webhooks, and per-gate **Allow resident social sign-in** (`allowSocialLogin`) toggle.

### Series 4E & Board Profile Support
A gate belongs to one of three board families reported by the server as `systemFamily`: Series 30 (`series30`, the default), **Series 4E** (`series4e`, labelled `Series 4E (1803PC/1815/1817/1818)`, badge `Series 4E`), or **Series 1812** (`series1812`, badge `Series 1812`). The family is chosen when adding a gate in **Gate Picker** and cannot be changed later.

- **Board profile selectors:** Add Gate (which queries live capabilities from `GET /api/gate-capabilities`) and **System Settings -> Gate Connection** expose **Board model**, **Board revision**, and (on Series 4E) **MemPLUS**. If the server reports a `profileCheck` mismatch, the app shows a non-blocking advisory notice.
- **Recorded relay holds:** Under **System Settings -> Gate Connection**, the **Recorded relay holds** panel lists timed and untimed holds, including `(board)` holds displayed as "Seen held at the gate" with recorded timestamps. Each row has a confirmation-gated **Remove record** button (`DELETE /api/gates/:phone/relays/:relay/hold-record`) that clears the stored record without sending anything to the gate.
- **Out-of-band overwrite protection, send blockers & recovery:** Sends and overwrites pass the preview `diffHash` (a changed preview returns 409 `SEND_PREVIEW_CHANGED`). When the server reports `BOARD_CHANGED_OUT_OF_BAND`, a blocking error `InfoBar` offers **Pull** and gate-admin-only **Overwrite** (using a 4-fact confirmation dialog with conflict-key verification against live job status). Failed jobs surface `recovery` (`overwrite`, `retry`, `repair_in_portal`, `check_pull`). In the send preview, `sendBlockers` prevent confirmation until resolved.
- **DK Cloud Web & revision-checked saves:** Gate login settings prepare opt-in DK Cloud for Series 30 SOAP gates (find entry systems, choose one, or turn it off; pulls and live relays stay on SOAP). Some portal labels still wait for a live check (`CLOUD_APB_LABELS_UNVERIFIED`), so the server refuses real cloud sends until verified. Settings saves send `expectedRevision` (409 `SETTINGS_CHANGED` if another admin saved first), and SSE `gate` events refresh connection, DK Cloud, and capability state.
- **Capabilities, validation & ranges:** Connection types and serial baud rates follow server-published `allowedConnTypes` and `serialBauds`, and live-relay unavailable messages account for board revision (with resident-safe wording on the Resident Portal). Board Settings hides or blocks unsupported fields (`outsideLineDigit`, `holidaysForSecurity`, relay 0, APB, Tracker enable, and adding new cards while still allowing removal of existing cards), validates Relay 0–2 entry-code ranges inline (`relay{0,1,2}EntryCodeRange{From,To}`), and defaults the Device Association **Cards** range to `00000–65405`.

### DoorKing 1812 Board Family Support
Gates on the `series1812` family show a `Series 1812` badge and a board summary (board ID, firmware revision, and compatibility suffix) taken from the server's `boardInfo`.

- **What an 1812 gate has:** 100 directory slots (50 named residents plus 50 device-only slots), 8 relays (numbered 0 to 7), 5-digit entry codes, and per-resident time zones T0 to T6. The server syncs the board as a 6,144-byte image, so sends are much smaller than on Series-30 (about 131 KB).
- **What an 1812 gate does not have:** Tracker expansion relays, elevators, Anti-Pass Back, area codes, directory digits, the hidden-directory option, and security levels. The app hides or blocks these controls on 1812 gates.
- **Supported connection types:** **DKS Cellular** (`dks_cellular`), **IM Server Modem** (`im_server_modem`), **Network (TCP)** (`network_tcp`, default port **1500** on 1812 versus **1040** on Series-30), **RS-232 Direct** (`rs232`), and **Local RS-232 (Web Serial)** (`local_serial`). **DKS Data over IP** (`dks_data_ip`), **DKS VoIP Voice + Data** (`dks_voip`), and **Serial Bridge** (`serial_bridge`) are not offered for 1812 gates, and the server rejects the first two with `400`. Direct connections show a full-image note ("6 KB" instead of "131 KB") in the Gate Picker and in the Send preview.
- **Directory editor:** An 1812 resident/device dialog with slot selection (`01` to `50` and device-only `dev-51` to `dev-100`, showing only vacant slots when adding), a 15-character name, a phone number (only on directory codes 24 to 50, up to 20 characters), device type (**Card**, **Transmitter**, **Access Code**, **Other**) with a range-checked device number, a 5-digit entry code generator that avoids collisions and weak codes, relay mode (momentary or hold), and mutually exclusive time zone toggles T0 to T6. A warning shows when a slot's stored directory code does not match its position.
- **Board Settings:** A schema-driven view with one card per setting. The editor for each card (switch, drop-down, number, time range, day mask, relay mask, date, device, or text) is picked from the setting's `kind`, with `min`/`max`, `options`, and help text supplied by the server, and values are checked before they are saved. Secret values (for example passwords) arrive masked, are never sent back unchanged, and use a password box. Settings that only apply to certain board firmware show a plain-English notice, and a board-level notice appears for firmware revisions with known limits (for example firmware 5 or older limits the SMTP port to 25).
- **Relays:** All 8 relays show with **Hold** and **Release** only (no timed pulse). The relay state **Unknown (comm error)** (code `"2"`) means an expansion relay is not responding. Relay names are edited inline, limited to 15 characters on 1812 (24 on Series-30), and saved as the board settings `relay0Name` to `relay7Name`. Only changed names are sent, and clearing a name sends an empty value rather than "Relay N".
- **Network (TCP) is tap-to-act:** A direct `network_tcp` connection to an 1812 board pauses the board's own transaction emails while connected, so the app never polls relay status in the background. Relays are refreshed manually, an info bar explains why, and schedules that pull over this connection show a note that each pull briefly pauses board emails.
- **Sending is server-gated:** The server flag `DKS_ENABLE_1812_WRITES` (config `dks.enable1812Writes`) defaults to `false`. While it is off (`capabilities.writesEnabled` is `false`), **Send** and the `send` schedule action are disabled with a notice on 1812 gates, and the server answers sends with `409`. You can still edit and save the working copy. 1812 sending has not yet been verified on live hardware, which is why the flag is off by default.
- **Transactions:** Rows show an **Email Sent** badge when the 1812 board emailed that event.
- **Resident Portal:** The portal shows up to 8 relays per 1812 unit (based on the gate's `maxRelays`) and 5-digit entry codes.

### Account & Security Settings
- **Personal Preferences:** Theme switcher (System / Light / Dark), per-category Email & Push alert toggles, and Windows Hello lock toggle.
- **Gate Share Invitations:** Accept or decline pending gate share invitations before access is granted, right from Account Settings (gate admins can view and revoke pending invites in **Gate Users**).
- **Credentials & Sessions:** Native WebAuthn passkey registration and revocation, biometric key inventory, linked enterprise SSO identities, **Linked Social Accounts** (`GET /api/me/social`, `POST /api/me/social/start`, `DELETE /api/me/social/:provider/:subject`) with `accountSecurityLocked` protection during resident social sessions, device approval code entry, **Connected AI & Voice Clients** instant per-client OAuth grant revocation (MCP AI assistants and optional [Amazon Alexa](https://github.com/rouing/doorking-alexa) voice links), password updates, and self-service **Delete Account** (`DELETE /api/me`) with confirmation and last-admin protection.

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
- Running [`doorking-api`](https://github.com/rouing/doorking-api) backend over `https://` (plain `http://` is allowed only on local loopback addresses: `localhost`, `127.0.0.1`, or `::1`)

### Run Unit Tests (`Doorking.Core.Tests`)

`Doorking.Core` and its test suite target cross-platform .NET 10 and run on both Windows and Linux:

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
```

The WinUI project (XAML, WinRT Bluetooth, DNS-SD) is not covered by these tests. XAML compiles only on the `windows-latest` CI runner, so check the build workflow after pushing UI changes. This applies to all of the 1812 UI (the schema settings panel, the 1812 resident editor, relay panel, and Gate Picker family selector).

The suite covers Series 30, Series 4E, 1812, and capability logic in `Doorking.Core`: JSON round-trips through `DoorkingJsonContext` (including fail-closed `GateCapabilities.EmptyRestricted` defaults, `SystemFamilies.Series4e`, `profileCheck`, `sendBlockers`, and `BOARD_CHANGED_OUT_OF_BAND`), API client calls (`GET /api/gate-capabilities` and `DELETE /api/gates/:phone/relays/:relay/hold-record`), domain helpers (`Series1812Helper`, `SettingValue1812`, `Series1812ResidentHelper`, `RelayHelper`, `ConnTypeHelper`, `TransactionHelper`, `DeviceAssociationHelper` default range `00000–65405`, and `BoardFieldCodec.ValidateRelayEntryCodeRanges`), and view models (`SettingsViewModels1812Tests`, `StaffViewModels1812Tests`, `ViewModelsAndDiTests`, and `CoreApiContractTests`), including relay renames sent as changed `relayNNName` keys and server-owned `openableRelays` / Tracker expansion guards.

### Formatting, Static Checks & Compiler Warnings

`Directory.Build.props` enables `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `EnforceCodeStyleInBuild=true`, and `AnalysisLevel=latest-recommended` (NuGet audit warnings `NU1901`–`NU1904` remain non-fatal). Run the CI formatting and static checks locally:

```powershell
# Verify C# formatting (Core and tests run on Linux or Windows)
dotnet format src/Doorking.Core/Doorking.Core.csproj --verify-no-changes
dotnet format tests/Doorking.Core.Tests/Doorking.Core.Tests.csproj --verify-no-changes

# Verify WinUI project formatting (Windows x64 Release)
dotnet format src/Doorking.WinUI/Doorking.WinUI.csproj --no-restore --verify-no-changes

# Verify XAML formatting with XamlStyler (.config/dotnet-tools.json)
dotnet tool restore
dotnet xstyler --directory src --recursive --passive

# Run ast-grep rule tests and scan
npx --yes --package=@ast-grep/cli@0.51.3 -- ast-grep test --skip-snapshot-tests
npx --yes --package=@ast-grep/cli@0.51.3 -- ast-grep scan
```

To skip formatting-only commits in `git blame`:

```powershell
git config blame.ignoreRevsFile .git-blame-ignore-revs
```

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

### DoorKing 1812 Support in the Code

1812 behavior is capability-driven: view models read `systemFamily`, `boardInfo`, and the extended `capabilities` (`maxRelays`, `writesEnabled`, `entryCodeDigits`, `supports*`) from the API and expose them to XAML, so Series-30 gates behave exactly as before. The family-specific logic lives in `Doorking.Core` and is shared by every view:

| Helper | Purpose |
| --- | --- |
| `SystemFamilies`, `ConnTypes.Series1812Allowed` (`Models/ApiModels.cs`) | Wire values for the board family and the connection types an 1812 gate may use |
| `Series1812Helper` (`Domain/`) | 1812 limits (8 relays, 15-character relay names, 6,144-byte image, default port 1500), relay-name patch building (`relay0Name`..`relay7Name`), firmware notices from `boardInfo`, the `Unknown (comm error)` relay label, and the TCP email-pause note |
| `SettingValue1812` (`Domain/`) | Parsers, formatters, and validators for schema setting kinds (booleans, time ranges, day masks, relay masks, dates, device numbers) and the secret-mask guard that stops masked values being sent back |
| `Series1812ResidentHelper` (`ViewModels/`) | Slot keys (`01`..`50`, `dev-51`..`dev-100`), name, phone, device-number and time-zone validation, and 5-digit entry code generation |
| `RelayHelper`, `ConnTypeHelper` (`Domain/`) | Relay display labels and Tracker command badges (relay lists come from server-published `openableRelays`), connection options, default network port, and full-image sync copy |
| `TransactionHelper` (`Domain/`) | The **Email Sent** badge text |

The **Board Settings** pane (`BoardSettingsControl`) switches to schema mode when an 1812 gate returns schema fields. `SchemaSettingsPanelBuilder` (`Views/SchemaSettingsPanel.cs`) builds one WinUI card per `GateSettingRowDto`, choosing the editor from its `Kind` and showing firmware and writes-disabled `InfoBar`s; the same control can be pinned to one settings group when embedded elsewhere.

API JSON uses source-generated `System.Text.Json` (`DoorkingJsonContext`, `Models/DoorkingJsonContext.cs`), so every DTO and collection type that is serialized must have a `[JsonSerializable]` entry. The 1812 additions registered there are `BoardInfoDto`, `GateSettingOptionDto`, and `IReadOnlyList<GateSettingOptionDto>` (the exact collection type used by `GateSettingRowDto.Options`), next to the existing `GateSettingRowDto` and `SettingsReply` entries. Register any new DTO or collection type the same way.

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

1. **Cross-Platform Core Tests & Checks:** Runs `Doorking.Core.Tests` (`-c Release`), `dotnet format --verify-no-changes`, `dotnet xstyler --directory src --recursive --passive`, and `ast-grep` on `ubuntu-latest`.
2. **ARM64 & x64 WinUI Compilation:** Builds `Doorking.WinUI` on `windows-latest` for both `ARM64` and `x64`, including XAML compilation, ReadyToRun (`PublishReadyToRun=true`), and `WinUIAnalyzer` checks.
3. **Dual Packaging Tracks & Code Signing:**
   - **Direct / GitHub Release track:** Packages `DoorkingGate-win-{arm64,x64}.msix` and self-contained `DoorkingGate-win-{arm64,x64}-portable.zip` archives, then Authenticode-signs the portable binaries, `.msix` installers, and `DoorkingGate-win.msixbundle` via Certum Open Source Code Signing (`.github/scripts/certum-sign.ps1`, SimplySign Cloud HSM + `signtool.exe` with RFC 3161 timestamping).
   - **Microsoft Store track:** Packages unsigned `DoorkingGate-store-{arm64,x64}.msix` with portable `.appxsym` debug symbols, bundles `DoorkingGate-store.msixupload`, and submits to the Microsoft Store via `msstore publish` when Partner Center credentials are configured.
4. **GitHub Release Publishing:** Attaches the `.msix`, `.msixbundle`, `.msixupload`, and `-portable.zip` artifacts to a GitHub Release whenever a `v*` tag is pushed.

---

## Related Repositories

| Repository | Description |
|---|---|
| [`rouing/doorking-api`](https://github.com/rouing/doorking-api) | Headless Fastify REST API, PostgreSQL 18 store, DKS Cloud SOAP & direct transports, Series 30 / 4E / 1812 binary codecs, and OpenAPI docs |
| [`rouing/doorking-webui`](https://github.com/rouing/doorking-webui) | React 19 + Material 3 (`floor/material`) + Vite 8 PWA with Web Serial (`local_serial`) and live bridge provisioning |
| [`rouing/doorking-mcp`](https://github.com/rouing/doorking-mcp) | REST-backed MCP server (`@rouing/doorking-mcp`) with stdio & Streamable HTTP, OAuth 2.1, and per-relay scopes |
| [`rouing/doorking-protocol`](https://github.com/rouing/doorking-protocol) | Shared browser-safe TypeScript package (`@rouing/doorking-protocol`) for Series 30/4E & 1812 byte streams, bridge-host helpers, and API contracts |
| [`rouing/doorking-android`](https://github.com/rouing/doorking-android) | Native Kotlin + Jetpack Compose Material 3 app for Android, Wear OS widgets, Android Auto, and AppFunctions |
| **[`rouing/doorking-win`](https://github.com/rouing/doorking-win)** | Native Windows 11 WinUI 3 + Windows App SDK + .NET 10 desktop client (ARM64 & x64) |
| [`rouing/doorking-lora-bridge`](https://github.com/rouing/doorking-lora-bridge) | ESP32-P4 Rev 3.x RS-232/LoRa USB-to-WSS bridge firmware (ESP-IDF v6.1.1; `p4-eth`, `p4-wifi6`, `p4-nano`) |
| [`rouing/doorking-docker`](https://github.com/rouing/doorking-docker) | Public Docker Compose + Caddy On-Demand TLS deployment consuming multi-arch GHCR images |

---

## Contributing

Issues and pull requests are welcome. Before opening a pull request, verify that cross-platform core tests and formatting checks pass:

```powershell
dotnet test .\tests\Doorking.Core.Tests\Doorking.Core.Tests.csproj -c Release
dotnet format src/Doorking.Core/Doorking.Core.csproj --verify-no-changes
dotnet format tests/Doorking.Core.Tests/Doorking.Core.Tests.csproj --verify-no-changes
dotnet tool restore
dotnet xstyler --directory src --recursive --passive
```

---

## Disclaimer

DoorKing Gate Manager is an independent open-source project and is not affiliated with, endorsed by, or sponsored by DoorKing, Inc. (DKS).

## License

Licensed under the [MIT License](LICENSE).

*Last reviewed: 2026-12-29*
