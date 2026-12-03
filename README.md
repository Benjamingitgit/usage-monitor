# PulseBar

A small Windows taskbar widget that shows:

- **CPU, memory, GPU, disk**, **network** down/up
- **Battery power** like HWiNFO: charge rate (W), voltage, capacity, level, with **current / min / max / average** since a resettable point, energy used, time left
- **Processes** like Task Manager, with an estimated share of battery draw per app and service names for `svchost`
- **AI plan limits**: Claude (5-hour / weekly), ChatGPT via the Codex login, and Gemini via the Antigravity login, in the style of [CodeZeno's Claude Code Usage Monitor](https://github.com/CodeZeno/Claude-Code-Usage-Monitor)

Works on ARM64 (Snapdragon) and x64. It is plain .NET Framework 4.8, so it builds with the C# compiler already in Windows. Nothing to download.

## Install

1. Download this repository (**Code → Download ZIP**) and unzip it, or `git clone` it.
2. In the folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

It builds PulseBar into `%LOCALAPPDATA%\Programs\PulseBar`, starts it, and sets it to start when you sign in.
Run the same command again to update after pulling new changes.

To remove it: `powershell -ExecutionPolicy Bypass -File .\uninstall.ps1` (add `-Settings` to also delete your settings).

## Use

- **Click** the strip for the details panel (Overview / Processes). **Reset** clears min/max/average; **📌** keeps the panel open.
- **Right-click** for Settings: which items to show, refresh rate, start with Windows, and the AI limit sources.
- **Drag** the strip along the taskbar to move it; right-click → *Put back next to the tray* to undo.

Settings are saved in `%APPDATA%\PulseBar\settings.ini` as soon as you change them.

## AI limits: what it reads

All opt-in, in Settings. Requests go straight to each provider; nothing else is sent anywhere.

| Source | Login it uses | Asks |
|---|---|---|
| Claude | Claude Code's `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` |
| ChatGPT | Codex's `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage` |
| Gemini | Antigravity's login in Windows Credential Manager (`gemini:antigravity`) | Google's Cloud Code quota service. When the login needs renewing it uses the app keys built into the installed Antigravity. |

The "Claude Code tokens today" figure only reads local Claude Code history files.

## Build by hand

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`PulseBar.exe --snapshot <folder>` renders the strip and panel to PNGs and exits (handy for checking changes).
