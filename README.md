# Antigravity Quota Monitor

Stop opening a terminal just to check how much Antigravity quota you have left. **Antigravity Quota Monitor** puts a tiny, quiet meter in your Windows taskbar hidden icons menu (`^`) so you can check your **5-hour** and **weekly** limits in one click.

<p align="center">
  <strong>Docked Taskbar Pill (5h &amp; Weekly)</strong><br />
  <img src="docs/screenshots/taskbar-pill.png" alt="Antigravity Quota Monitor Docked Taskbar Pill" width="420" />
</p>

<table>
  <tr>
    <td align="center"><strong>Dark Mode</strong></td>
    <td align="center"><strong>Light Mode</strong></td>
    <td align="center"><strong>Inline Settings</strong></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/flyout-dark.png" alt="Antigravity Quota Monitor Dark Mode" width="280" /></td>
    <td><img src="docs/screenshots/flyout-light.png" alt="Antigravity Quota Monitor Light Mode" width="280" /></td>
    <td><img src="docs/screenshots/flyout-settings.png" alt="Antigravity Quota Monitor Settings" width="280" /></td>
  </tr>
</table>

## What It Does

- **Docked Windows 11 taskbar pill (5h &amp; Weekly):** Displays live **5h** and **Wk** percentages with color-coded health micro-bars right next to your system tray (`Near Tray` or `Left`). Left-click to open the flyout above it, right-click for quick actions, and it automatically hides for fullscreen apps and auto-hidden taskbars.
- **Lives quietly in your taskbar tray:** Sits inside the hidden icons menu (`^`) with a live **Badge** or **240° Radial Fuel Gauge** icon (and you can drag it onto the main taskbar if you want it always visible).
- **1-click quota breakdown + burn analytics:** Click the tray icon to see your **5-Hour Limit** and **Weekly Limit** for both Gemini and Claude/GPT models, color-coded health status (`Healthy`, `Low`, `Critical`), local reset countdowns, **burn-rate pace indicators** (`On pace`, `Burning fast`, or depletion ETA), and **mini usage sparklines**.
- **Real-time smart monitoring:** Automatically refreshes when you finish an `agy` turn (via passive directory activity watching), right when a reset window expires, on laptop wake-from-sleep, or when opening the flyout — plus **Smart (Auto)** adaptive cadence that speeds up to `1m` during active use and backs off when idle or on battery.
- **Used or Remaining mode:** Switch anytime between **Remaining %** (`100%` down to `0%`) and **Used %** (`0%` up to `100%`) across the flyout, tray icon, and tooltip.
- **Two-stage & reset alerts:** Get one-time balloon notifications for **Low** (`20%`/`10%`), **Critical** (`10%`/`5%`), and **Quota Reset** recovery, plus a passive check for new GitHub releases.
- **Offline & error resilience:** Detects lost internet connections before spawning `agy.exe`, surfaces clear warning/error states (`Offline`, `No CLI`, `Sign in`, `Server !`, `Limit !`, `Timeout`) across the tray icon, taskbar pill, and flyout with contextual actions, backs off cleanly on failures, and auto-recovers on reconnect.
- **Local `status.json` export:** Writes machine-readable `%LOCALAPPDATA%\AgyQuotaMonitor\status.json` (including `status` and `errorKind`) on each refresh for shell prompts, Stream Deck, or OBS without spawning `agy.exe`.
- **Starts with Windows &amp; modernized Fluent 2 UI:** Keep startup enabled during install (or toggle it anytime), follow Windows Light/Dark theme automatically with slim pill scrollbars, animated toggle switches, and theme-aware tooltips and context menus, and press `F5`/`Ctrl+R` to refresh, `Esc` to close, or `Tab` to move through every control.

## Quick Install (Windows 10 / 11)

1. Download **`AgyQuotaMonitor-Setup-v1.4.1.exe`** from [GitHub Releases](https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest).
2. Run the installer. It installs per-user into `%LOCALAPPDATA%\Programs\AgyQuotaMonitor\` (no admin prompt required).
3. Leave **"Start Antigravity Quota Monitor automatically when Windows starts"** checked so it runs in the background after restarts.
4. Need to remove it later? Uninstall **Antigravity Quota Monitor** anytime from **Windows Settings > Apps > Installed apps**.

### Portable Option (No Installer)

Prefer not to install anything? Download **`AgyQuotaMonitor-v1.4.1-win-x64.zip`**, unzip it anywhere, and run `AgyQuotaMonitor.exe`. The .NET 10 runtime is already bundled inside.

### Requirements

- Windows 10 or Windows 11 (x64)
- [Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy login`)

## Privacy & Trust (VirusTotal Verified)

- **No password or token access:** The app never reads Antigravity credential, cookie, or session files. It runs your own local `agy.exe usage --json` silently inside a headless Windows Pseudo Console (`ConPTY`) with Job Object child cleanup — zero flashing terminal windows, zero Admin/UAC prompts, and zero lingering background processes.
- **Local storage only:** Your preferences (`settings.json`), last quota snapshot (`cache.json`), 7-day rolling history (`history.json`), and optional status export (`status.json`) stay on your PC under `%LOCALAPPDATA%\AgyQuotaMonitor\`.
- **Open source, SLSA-attested & scanned:** Every release is built in GitHub Actions with SLSA build provenance attestations from this public source code and scanned on VirusTotal:
  - **Portable ZIP** (`AgyQuotaMonitor-v1.4.1-win-x64.zip`, `0/66` detections — `0` malicious, `0` suspicious, `2` timeout): [View VirusTotal Report](https://www.virustotal.com/gui/file/c354969102d077d00c42585dbb6ee0772ddc2e3aae9f08b5a120654dd1a6886d)
    - SHA-256: `C354969102D077D00C42585DBB6EE0772DDC2E3AAE9F08B5A120654DD1A6886D`
  - **Windows Setup Installer** (`AgyQuotaMonitor-Setup-v1.4.1.exe`, `0/69` detections — `0` malicious, `0` suspicious, `1` timeout): [View VirusTotal Report](https://www.virustotal.com/gui/file/46726d67b555b191227ca208f3bd29a9fa788cfe87f4a2116460d06044bae976)
    - SHA-256: `46726D67B555B191227CA208F3BD29A9FA788CFE87F4A2116460D06044BAE976`

## Architecture & Stack

- **`src/AgyQuotaMonitor.Core` (`net10.0`):** Pure core library handling `agy usage --json` parsing, burn-rate analytics, formatting, taskbar layout geometry, adaptive polling services, and the headless ConPTY + Job Object process runner (`Services/WindowsHeadlessProcessRunner.cs`) — verified by `tests/AgyQuotaMonitor.Core.Tests`.
- **`src/AgyQuotaMonitor.App` (`net10.0-windows`, WPF + WinForms tray interop):** Docked Windows 11 taskbar pill, Light/Dark flyout UI, theme-aware tray context menu, 240° radial fuel gauge renderer, and DWM/taskbar interop (`Interop/`) — verified by `tests/AgyQuotaMonitor.App.Tests`.
- **`installer/AgyQuotaMonitor.iss` & `.github/workflows/ci-release.yml`:** Per-user Inno Setup installer and SHA-pinned, least-privilege self-contained portable `win-x64` release pipeline.

## Build & Test From Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
dotnet build AgyQuotaMonitor.slnx -c Release
dotnet test AgyQuotaMonitor.slnx -c Release
```

Run from your build output:

```powershell
Start-Process src\AgyQuotaMonitor.App\bin\Release\net10.0-windows\AgyQuotaMonitor.exe -ArgumentList "--show"
```

## Quick Troubleshooting

- **Seeing a sign-in error?** Open a terminal, run `agy login`, then click **Retry Now** in the flyout.
- **Can't find the icon?** Click the `^` arrow near the Windows clock on your taskbar. You can drag the icon onto the taskbar if you want it permanently visible.

## License

[MIT](LICENSE)
