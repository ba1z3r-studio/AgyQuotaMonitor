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
- **Local `status.json` export:** Writes machine-readable `%LOCALAPPDATA%\AgyQuotaMonitor\status.json` on each refresh for shell prompts, Stream Deck, or OBS without spawning `agy.exe`.
- **Starts with Windows & keyboard friendly:** Keep startup enabled during install (or toggle it anytime), follow Windows Light/Dark theme automatically, and press `F5`/`Ctrl+R` to refresh, `Esc` to close, or `Tab` to move through every control.

## Quick Install (Windows 10 / 11)

1. Download **`AgyQuotaMonitor-Setup-v1.2.0.exe`** from [GitHub Releases](https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest).
2. Run the installer. It installs per-user into `%LOCALAPPDATA%\Programs\AgyQuotaMonitor\` (no admin prompt required).
3. Leave **"Start Antigravity Quota Monitor automatically when Windows starts"** checked so it runs in the background after restarts.
4. Need to remove it later? Uninstall **Antigravity Quota Monitor** anytime from **Windows Settings > Apps > Installed apps**.

### Portable Option (No Installer)

Prefer not to install anything? Download **`AgyQuotaMonitor-v1.2.0-win-x64.zip`**, unzip it anywhere, and run `AgyQuotaMonitor.exe`. The .NET 10 runtime is already bundled inside.

### Requirements

- Windows 10 or Windows 11 (x64)
- [Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy login`)

## Privacy & Trust (VirusTotal Verified)

- **No password or token access:** The app never reads Antigravity credential, cookie, or session files. It runs your own local `agy.exe usage --json` silently inside a headless Windows Pseudo Console (`ConPTY`) with Job Object child cleanup — zero flashing terminal windows, zero Admin/UAC prompts, and zero lingering background processes.
- **Local storage only:** Your preferences (`settings.json`), last quota snapshot (`cache.json`), 7-day rolling history (`history.json`), and optional status export (`status.json`) stay on your PC under `%LOCALAPPDATA%\AgyQuotaMonitor\`.
- **Open source & scanned:** Every release is built from this public source code and scanned on VirusTotal:
  - **Portable ZIP** (`AgyQuotaMonitor-v1.2.0-win-x64.zip`, `0/65` detections): [View VirusTotal Report](https://www.virustotal.com/gui/file/e8a9f498ebb7ffe6cfcf82e2f1b4d9ddf2d86d84250e745774d48d7c24f2d819)
    - SHA-256: `E8A9F498EBB7FFE6CFCF82E2F1B4D9DDF2D86D84250E745774D48D7C24F2D819`
  - **Windows Setup Installer** (`AgyQuotaMonitor-Setup-v1.2.0.exe`, `0/68` detections): [View VirusTotal Report](https://www.virustotal.com/gui/file/8b1bf93c0128e3ee7962ee15d0987bd403c595ae2416ead252b7ec1b0009389b)
    - SHA-256: `8B1BF93C0128E3EE7962EE15D0987BD403C595AE2416EAD252B7EC1B0009389B`

## Architecture & Stack

- **`src/AgyQuotaMonitor.Core` (`net10.0`):** Pure core library handling `agy usage --json` parsing, burn-rate analytics, formatting, taskbar layout geometry, and adaptive polling services — verified by `tests/AgyQuotaMonitor.Core.Tests`.
- **`src/AgyQuotaMonitor.App` (`net10.0-windows`, WPF + WinForms tray interop):** Docked Windows 11 taskbar pill, Light/Dark flyout UI, 240° radial fuel gauge renderer, and headless ConPTY + Job Object runner (`Interop/`).
- **`installer/AgyQuotaMonitor.iss` & `.github/workflows/ci-release.yml`:** Per-user Inno Setup installer and self-contained portable `win-x64` release pipeline.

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
