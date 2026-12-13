# Antigravity Quota Monitor

Stop opening a terminal just to check how much Antigravity quota you have left. **Antigravity Quota Monitor** puts a tiny, quiet meter in your Windows taskbar hidden icons menu (`^`) so you can check your **5-hour** and **weekly** limits in one click.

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

- **Lives quietly in your taskbar tray:** Sits inside the hidden icons menu (`^`) with a live percentage badge (and you can drag it onto the main taskbar if you want it always visible).
- **1-click quota breakdown:** Click the tray icon to see your **5-Hour Limit** and **Weekly Limit** for both Gemini and Claude/GPT models, color-coded health status (`Healthy`, `Low`, `Critical`), and local reset countdowns.
- **Hover tooltip summary:** Hover your mouse over the tray icon for a quick glance without even opening the flyout.
- **Starts with Windows:** Keep it enabled during install (or toggle it anytime) so monitoring resumes automatically after every reboot.
- **Adapts to your setup:** Follows your Windows Light/Dark theme automatically (or switch manually), lets you pick your refresh interval (`Manual`, `1m`, `5m`, `15m`, `30m`), and sends a one-time alert if your quota drops below `20%` or `10%`.
- **Keyboard friendly:** Press `F5` or `Ctrl+R` to refresh, `Esc` to close, and `Tab` to move through every control.

## Quick Install (Windows 10 / 11)

1. Download **`AgyQuotaMonitor-Setup-v1.0.1.exe`** from [GitHub Releases](https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/latest).
2. Run the installer. It installs per-user into `%LOCALAPPDATA%\Programs\AgyQuotaMonitor\` (no admin prompt required).
3. Leave **"Start Antigravity Quota Monitor automatically when Windows starts"** checked so it runs in the background after restarts.
4. Need to remove it later? Uninstall **Antigravity Quota Monitor** anytime from **Windows Settings > Apps > Installed apps**.

### Portable Option (No Installer)

Prefer not to install anything? Download **`AgyQuotaMonitor-v1.0.1-win-x64.zip`**, unzip it anywhere, and run `AgyQuotaMonitor.exe`. The .NET 10 runtime is already bundled inside.

### Requirements

- Windows 10 or Windows 11 (x64)
- [Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy login`)

## Privacy & Trust (VirusTotal Verified)

- **No password or token access:** The app never reads Antigravity credential, cookie, or session files. It runs your own local `agy.exe usage --json` silently inside a headless Windows Pseudo Console (`ConPTY`) with Job Object child cleanup — zero flashing terminal windows, zero Admin/UAC prompts, and zero lingering background processes.
- **Local storage only:** Your preferences (`settings.json`) and last quota snapshot (`cache.json`) stay on your PC under `%LOCALAPPDATA%\AgyQuotaMonitor\`.
- **Open source & scanned:** Every release is built from this public source code and scanned on VirusTotal:
  - **Portable ZIP** (`AgyQuotaMonitor-v1.0.1-win-x64.zip`, `0/64` detections): [View VirusTotal Report](https://www.virustotal.com/gui/file/fb8e349b847951b8dfa22a9259653dc5070c89677a7192a0b9107b207321b934)
    - SHA-256: `FB8E349B847951B8DFA22A9259653DC5070C89677A7192A0B9107B207321B934`
  - **Windows Setup Installer** (`AgyQuotaMonitor-Setup-v1.0.1.exe`, `0/68` detections): [View VirusTotal Report](https://www.virustotal.com/gui/file/7fd9a8c2dcb7512716e6df2790e16612b304fccac0dd85f4a7379112cab6595e)
    - SHA-256: `7FD9A8C2DCB7512716E6DF2790E16612B304FCCAC0DD85F4A7379112CAB6595E`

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
