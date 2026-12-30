<p align="center">
  <img src="docs/assets/app-logo.png" alt="Antigravity Quota Monitor Logo" width="88" />
</p>

<h1 align="center">Antigravity Quota Monitor</h1>

<p align="center">
  <strong>Live 5-hour &amp; weekly Antigravity quota monitoring right on your Windows 10/11 taskbar.</strong><br />
  Free &amp; open-source · v1.5.0 · Windows 10/11 (x64) · .NET 10 Bundled · SLSA-Attested · VirusTotal Verified
</p>

<p align="center">
  <a href="https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest"><strong>Download Latest (v1.5.0)</strong></a>
  ·
  <a href="#features">Features</a>
  ·
  <a href="#requirements">Requirements</a>
  ·
  <a href="#privacy-trust--verification">Privacy &amp; Verification</a>
</p>

---

## Overview

Stop opening a terminal just to check how much Antigravity quota you have left. **Antigravity Quota Monitor** lives quietly in your Windows system tray and optionally docks a compact pill directly on your taskbar — giving you instant visibility into your **5-hour** and **weekly** usage limits, burn-rate pace, reset countdowns, and network/CLI health without ever touching your credentials.

## Screenshots

<p align="center">
  <strong>Docked Taskbar Pill (5h &amp; Weekly)</strong><br />
  <img src="docs/screenshots/taskbar-pill.png" alt="Antigravity Quota Monitor Docked Taskbar Pill" width="210" />
</p>

<table align="center">
  <tr>
    <td align="center"><strong>Dark Mode</strong></td>
    <td align="center"><strong>Light Mode</strong></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/flyout-dark.png" alt="Antigravity Quota Monitor Dark Mode" width="320" /></td>
    <td><img src="docs/screenshots/flyout-light.png" alt="Antigravity Quota Monitor Light Mode" width="320" /></td>
  </tr>
  <tr>
    <td align="center"><strong>Inline Settings</strong></td>
    <td align="center"><strong>Offline &amp; Error Handling</strong></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/flyout-settings.png" alt="Antigravity Quota Monitor Inline Settings" width="320" /></td>
    <td><img src="docs/screenshots/flyout-error-handling.png" alt="Antigravity Quota Monitor Error Banner with Cached Data" width="320" /></td>
  </tr>
</table>

## Features

- **Docked Windows 11 taskbar pill:** Shows live **5h** and **Wk** percentages with color-coded micro health bars right next to your tray (`Near Tray` or `Left`). Left-click to open the flyout, right-click for quick actions, and it automatically hides for fullscreen apps and auto-hidden taskbars.
- **1-click flyout with burn-rate analytics & sparklines:** Inspect **5-Hour Limit** and **Weekly Limit** breakdowns for both **Gemini** and **Claude/GPT** model groups with `Healthy` / `Low` / `Critical` bars, local reset countdowns, **burn-rate pace & depletion ETAs**, and **7-day rolling usage sparklines**.
- **Remaining % or Used % mode:** Switch anytime between **Remaining %** (`100% → 0%`) and **Used %** (`0% → 100%`) across the flyout, taskbar pill, tray icon, and tooltip.
- **Adaptive monitoring & proactive alerts:** Refreshes automatically when you finish an `agy` turn (passive activity watcher), right when a reset window expires, on wake-from-sleep, or when opening the flyout. **Smart (Auto)** cadence speeds up to `1m` during active use and backs off when idle or on battery. Includes one-time balloon alerts for **Low** (`20%`/`10%`), **Critical** (`10%`/`5%`), and **Quota Reset** recovery.
- **Resilient offline & error handling (10 handlers):** Performs an instant local network pre-flight check before spawning `agy.exe`, auto-recovers on reconnect, detects the Antigravity Desktop App when `agy.exe` is missing (auto-watching for installation with safe setup actions), and classifies failures cleanly across the tray icon (`OFF` / status dot), taskbar pill, and amber/red flyout banners — covering **Offline**, **No CLI** (`Install CLI` / `Copy Install Cmd`), **Bad path**, **Sign in** (`Open 'agy login'` / `Copy 'agy login'`), **Server unavailable**, **Rate limited**, **Timeout**, **Launch error**, **Parse error**, and **Unknown** — always preserving your last cached snapshot with `Copy Details`.
- **Local `status.json` export:** Writes machine-readable `%LOCALAPPDATA%\AgyQuotaMonitor\status.json` (including `status`, `errorKind`, and per-bucket analytics) for shell prompts, Stream Deck, or OBS without spawning `agy.exe`.
- **Native Fluent 2 UI & tray styles:** Follow Windows **System**, **Light**, or **Dark** themes automatically with slim scrollbars, animated toggle switches, **Badge** or **240° Radial Fuel Gauge** tray icons, optional **Start with Windows**, passive GitHub update checks, and full keyboard navigation (`F5`/`Ctrl+R`, `Esc`, `Tab`).

## Quick Install

### Option 1: Windows Setup Installer (Recommended)
1. Download **`AgyQuotaMonitor-Setup-v1.5.0.exe`** from [GitHub Releases (Latest)](https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest).
2. Run the installer. It installs per-user into `%LOCALAPPDATA%\Programs\AgyQuotaMonitor\` — no administrator prompt required.
3. Keep **"Start Antigravity Quota Monitor automatically when Windows starts"** checked so it runs quietly on login.
4. Uninstall anytime via **Windows Settings > Apps > Installed apps**.

### Option 2: Portable ZIP (No Installer)
Download **`AgyQuotaMonitor-v1.5.0-win-x64.zip`**, extract it anywhere, and run `AgyQuotaMonitor.exe`. The .NET 10 runtime is bundled inside.

## Requirements

- **OS:** Windows 10 or Windows 11 (64-bit / `x64`)
- **CLI:** [Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy login`)
- **Runtime:** None required (.NET 10 is self-contained inside both downloads)
- **Permissions:** Standard user account (no Admin / UAC prompt)

## Privacy, Trust & Verification

- **Zero credential access:** Never reads Antigravity tokens, cookies, or session files. It runs your own local `agy.exe usage --json` silently inside a headless Windows Pseudo Console (`ConPTY`) with Job Object child cleanup — zero flashing terminals and zero lingering processes.
- **Local storage only:** Preferences (`settings.json`), cached snapshot (`cache.json`), 7-day rolling history (`history.json`), and optional `status.json` stay strictly under `%LOCALAPPDATA%\AgyQuotaMonitor\`.
- **CI-built, SLSA-attested & VirusTotal scanned:**

| Artifact | Size | SHA-256 | VirusTotal |
| --- | --- | --- | --- |
| `AgyQuotaMonitor-Setup-v1.5.0.exe` | 67.7 MB | `AA03B817ACB02FECCACFA8EFCCE7A90E648DF3AB2988846420608CB7A0A9D88C` | **`0/69`** (`0` malicious, `0` suspicious, `1` timeout) — [View Report](https://www.virustotal.com/gui/file/aa03b817acb02feccacfa8efcce7a90e648df3ab2988846420608cb7a0a9d88c) |
| `AgyQuotaMonitor-v1.5.0-win-x64.zip` | 68.2 MB | `6D98A183E7DA6CF2F2097906918839C1F3733E8ADE0B0943AC8418E442BDD8A8` | **`0/59`** (`0` malicious, `0` suspicious, `1` timeout) — [View Report](https://www.virustotal.com/gui/file/6d98a183e7da6cf2f2097906918839c1f3733e8ade0b0943ac8418e442bdd8a8) |

Verify locally against the BOM-less `SHA256SUMS.txt` attached to the release or with `gh attestation verify`.

## Architecture & Stack

- **`src/AgyQuotaMonitor.Core` (`net10.0`):** `agy usage --json` parser, burn-rate analytics, formatting, taskbar geometry, adaptive cadence, network connectivity probe, structured error classifier, and headless ConPTY + Job Object runner — tested by `tests/AgyQuotaMonitor.Core.Tests`.
- **`src/AgyQuotaMonitor.App` (`net10.0-windows`, WPF + WinForms tray interop):** Docked taskbar pill, Light/Dark Fluent 2 flyout, theme-aware tray context menu, Badge/240° Radial Gauge renderer, and DWM/taskbar interop — tested by `tests/AgyQuotaMonitor.App.Tests`.
- **`installer/AgyQuotaMonitor.iss` & `.github/workflows/ci-release.yml`:** Per-user Inno Setup installer (`zip` non-solid compression) and SHA-pinned, least-privilege self-contained `win-x64` CI/release pipeline.

## Build & Test From Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
dotnet build AgyQuotaMonitor.slnx -c Release
dotnet test AgyQuotaMonitor.slnx -c Release
```

Run from build output:

```powershell
Start-Process src\AgyQuotaMonitor.App\bin\Release\net10.0-windows\AgyQuotaMonitor.exe -ArgumentList "--show"
```

## FAQ

### Why do I need the `agy` CLI if I already have the Antigravity Desktop App?
The Antigravity Desktop App does not bundle `agy.exe` or expose a documented local quota API. For your privacy and Google Antigravity ToS compliance, **Antigravity Quota Monitor never reads app credentials, cookies, or session files** — it only runs the official `agy.exe usage --json` command locally. Installing `agy` once (`irm https://antigravity.google/cli/install.ps1 | iex`) and running `agy login` with the same Google account tracks your shared quota across both the Desktop App and CLI. Starting in **v1.5.0**, the app automatically detects the Desktop App, offers quick setup actions (`Install CLI`, `Copy Install Cmd`, `Open 'agy login'`), and switches to live monitoring as soon as `agy.exe` is installed.

### Does it work on all Antigravity plans (Free, Plus, Pro, Ultra, Team)?
Yes. The monitor does not hardcode plan tiers or credit caps — it dynamically displays whatever model groups, remaining/used percentages, and reset timers your local `agy usage --json` reports for your signed-in account.

## Quick Troubleshooting

- **Seeing `Sign in`?** Open a terminal, run `agy login`, then click **Retry Now** in the flyout.
- **Seeing `Offline`?** Your cached quota stays visible and refreshes automatically once your connection returns.
- **Can't find the tray icon?** Click the `^` chevron near the Windows clock (you can drag it onto the main taskbar for permanent visibility).

## License

[MIT](LICENSE)
