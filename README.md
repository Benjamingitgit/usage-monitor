# Usage Monitor

<img src="icon-preview.png" width="96" align="right" alt="">

A small Windows taskbar strip for the numbers you actually check:

- **AI plan limits**: Claude, ChatGPT (via the Codex login) and Gemini (via the Antigravity login). Each shows the 5-hour and weekly limits with time until reset.
- **Battery power** like HWiNFO: charge rate (W), voltage, capacity and level, with **current / min / max / average** since a point you can reset. Also energy used and time left.
- **CPU, memory, GPU, disk, network**, plus a Task Manager–style process list with each app's estimated share of battery draw.

It runs natively on ARM64 (Snapdragon) and x64. It's plain .NET Framework 4.8, so it builds with the C# compiler already in Windows, with nothing to download.

## Install

1. Get the code: **Code → Download ZIP** and unzip it, or `git clone` it.
2. In that folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This builds the app into `%LOCALAPPDATA%\Programs\UsageMonitor`, starts it, and sets it to start when you sign in. Run it again after pulling changes to update.

To remove it, run `powershell -ExecutionPolicy Bypass -File .\uninstall.ps1`. Add `-Settings` to delete your settings too.

## Designs

Right-click the strip → **Settings**. There's a live preview at the top, and nothing changes until you press Save.

| Design | Looks like |
|---|---|
| Segments | blocky meters, like a battery indicator (the default) |
| Pills | smooth, thin progress bars |
| Rings | small circular gauges |
| Dots | five-dot meters |
| Cards | each group on its own soft tile |
| Minimal | numbers only |

Every design can be combined with:
- **Colours**: brand (each AI in its own colour), monochrome, or traffic light (green → amber → red as a limit fills).
- **Text size**: small, normal or large.
- Gauges on system metrics.
- A dark backing behind the strip.

**Layout**: choose which items show and in what order. Single-line items stack two to a column. If the taskbar runs out of room, reset times are hidden and gauges narrowed first, then items drop off from the end of the list.

**AI usage** options:
- Show **used** or **remaining**.
- Reset time as a **countdown** (`3h`), **clock time** (`21:10`) or hidden.
- Show **both limits**, the **5-hour** only, or **weekly** only. With one limit, each AI fits on a single line.
- Number of segments in the Segments design.

## Using it

- **Click** the strip for the details panel (Overview / Processes). **Reset** clears min/max/average. **📌** keeps the panel open.
- **Drag** the strip along the taskbar to move it. Settings → General → *Put the strip back next to the tray* undoes that.
- Settings are saved in `%APPDATA%\UsageMonitor\settings.ini` when you save them, and again on exit.

## What the AI limits read

All of these are opt-in under Settings → Accounts. Requests go straight to each provider and nothing is sent anywhere else. The approach follows [CodeZeno's Claude Code Usage Monitor](https://github.com/CodeZeno/Claude-Code-Usage-Monitor).

| Source | Login it uses | Asks |
|---|---|---|
| Claude | Claude Code's `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` |
| ChatGPT | Codex's `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage` |
| Gemini | Antigravity's login in Windows Credential Manager (`gemini:antigravity`) | Google's Cloud Code quota service. When the login needs renewing, it uses the app keys built into the installed Antigravity. |

## Build by hand

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`UsageMonitor.exe --snapshot <folder>` renders the strip in every design, the panel and each Settings page to PNGs, then exits. It's handy for checking changes.
