# Antigravity Quota Monitor (`AgyQuotaMonitor`)

A lightweight Windows background tray utility that monitors your active Antigravity account's **5-Hour** and **Weekly** remaining quota via the official `agy usage --json` CLI.

## Features
- **Background Tray Integration:** Runs silently in the Windows taskbar hidden icon overflow menu (`^`) with a live percentage badge and hover summary tooltip.
- **Auto-Start on Reboot:** Installer optionally registers `Start with Windows` (per-user, no admin required) so monitoring resumes automatically after every restart.
- **Anchored Flyout:** Left-click the tray icon to open a compact flyout showing Gemini and Claude/GPT 5-hour and weekly limits, status (`Healthy`, `Low`, `Critical`), and local reset countdowns.
- **Keyboard & Accessibility:** `F5` or `Ctrl+R` refreshes, `Esc` dismisses, `Tab` navigates controls, and all interactive elements expose UIA names.
- **Configurable:** Auto-refresh interval (`Manual`, `1m`, `5m`, `15m`, `30m`), `System / Light / Dark` themes, low-quota balloon alerts (`Off / 20% / 10%`), and optional `Start with Windows`.

## Prerequisites
- Windows 10 or Windows 11 (x64)
- [Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy login`)
- Self-contained releases include the .NET 10 runtime (no separate .NET install needed). If building from source, install the [.NET 10 SDK](https://dotnet.microsoft.com/download).

## Install (Recommended)

1. Download **`AgyQuotaMonitor-Setup-v1.0.0.exe`** from [GitHub Releases](https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest).
2. Run the installer (per-user install into `%LOCALAPPDATA%\Programs\AgyQuotaMonitor\`, no administrator prompt required).
3. Keep **"Start Antigravity Quota Monitor automatically when Windows starts"** checked so it auto-starts on boot and stays in your taskbar hidden icons menu (`^`).
4. To uninstall anytime, open **Windows Settings > Apps > Installed apps** and uninstall **Antigravity Quota Monitor**.

### Portable Option (No Install)
Download **`AgyQuotaMonitor-v1.0.0-win-x64.zip`**, extract it, and run `AgyQuotaMonitor.exe`. You can toggle **Start with Windows** from the tray right-click menu or the in-app Settings drawer.

## Build & Run from Source

```powershell
dotnet build AgyQuotaMonitor.slnx -c Release
```

Launch in the background (appears in the taskbar `^` hidden icons menu):

```powershell
Start-Process src\AgyQuotaMonitor.App\bin\Release\net10.0-windows\AgyQuotaMonitor.exe
```

Launch and open the flyout immediately:

```powershell
Start-Process src\AgyQuotaMonitor.App\bin\Release\net10.0-windows\AgyQuotaMonitor.exe -ArgumentList "--show"
```

## Run Tests

```powershell
dotnet test AgyQuotaMonitor.slnx -c Release
```

## Security, Privacy & Verification
- **Official CLI only:** Calls `agy.exe usage --json` in a hidden process. Never reads or accesses login credentials, tokens, cookies, or session files.
- **Local storage:** Saves only your preferences (`settings.json`) and last quota snapshot (`cache.json`) under `%LOCALAPPDATA%\AgyQuotaMonitor\`.
- **VirusTotal Verification (`v1.0.0`):**
  - **Portable ZIP** (`AgyQuotaMonitor-v1.0.0-win-x64.zip`, `0/63` detections): [VirusTotal Report](https://www.virustotal.com/gui/file/30cdad4e776aab1f75ffb36f4d9b90b36ffe7de4253a479db4bb71238fcbf271)
    - SHA-256: `30CDAD4E776AAB1F75FFB36F4D9B90B36FFE7DE4253A479DB4BB71238FCBF271`
  - **Windows Setup Installer** (`AgyQuotaMonitor-Setup-v1.0.0.exe`, `1/68` - single generic ML flag from DeepInstinct on unsigned installer, 66 undetected): [VirusTotal Report](https://www.virustotal.com/gui/file/7f13deabdeef90c83f19d6134effda4a45b32d30c7dbf2b5c6d1bcd5b0c68b4a)
    - SHA-256: `7F13DEABDEEF90C83F19D6134EFFDA4A45B32D30C7DBF2B5C6D1BCD5B0C68B4A`

## Troubleshooting
- **Not signed in:** Run `agy login` in your terminal, then click **Retry Now** in the flyout.
- **Tray icon hidden in `^` menu:** Click the `^` arrow on the Windows taskbar. Drag the icon onto the taskbar if you want it permanently visible.
