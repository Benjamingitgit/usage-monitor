# Usage Monitor

<img src="icon-preview.png" width="96" align="right" alt="">

A small Windows taskbar strip for the numbers you actually check:

- **AI plan limits**: Claude, ChatGPT (via the Codex login) and Gemini (via the Antigravity login). Each shows the 5-hour and weekly limits with time until reset.
- **Battery power** like HWiNFO: watts now plus the **session average, minimum and maximum**, a **session stopwatch**, and **battery life left** projected from the session average. Reset the session anytime (right-click → Reset). The panel adds voltage, capacity, energy used and min/max/average for everything.
- **Mouse and keyboard battery** with hours of use left, read straight from the USB receiver (Logitech devices, and mice on Compx receivers such as the QPAD Mark Model 5). Times marked `~` come from the maker's rated life until your own drain has been measured.
- **CPU, memory, GPU, disk, network**, plus a Task Manager–style process list with each app's estimated share of battery draw.
- **GPU temperature and fan (%)**, read from the display driver with no admin rights (the fan reading needs an AMD card). CPU temperature and motherboard (CPU and case) fans, shown as one average percentage, are [optional](#cpu-temperature-and-board-fans) and show *Not available* until set up. All of them can go on the taskbar strip (Settings → Layout).

It runs natively on ARM64 (Snapdragon) and x64. It's plain .NET Framework 4.8, so it builds with the C# compiler already in Windows, with nothing to download.

## Install

1. Get the code: **Code → Download ZIP** and unzip it, or `git clone` it.
2. In that folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This builds the app into `%LOCALAPPDATA%\Programs\UsageMonitor`, starts it, and sets it to start when you sign in. Run it again after pulling changes to update.

To remove it, run `powershell -ExecutionPolicy Bypass -File .\uninstall.ps1`. Add `-Settings` to delete your settings too.

## CPU temperature and board fans

Windows only exposes these through a kernel driver. To add them (x64 only), open PowerShell **as administrator** in this folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install-sensors.ps1
```

It installs the [PawnIO](https://pawnio.eu/) driver, downloads [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) from nuget.org, and builds a small helper into `Program Files\UsageMonitorSensor` that runs elevated at sign-in. Usage Monitor itself stays unelevated and only reads the helper's output. Remove it with `uninstall-sensors.ps1`.

## Designs

Right-click the strip → **Settings**. There's a live preview at the top. **Save** applies your changes and keeps the window open.

| Design | Looks like |
|---|---|
| Segments | blocky meters, like a battery indicator (the default) |
| Pills | smooth, thin progress bars |
| Rings | small circular gauges |
| Dots | five-dot meters |
| Cards | each group on its own soft tile |
| Minimal | numbers only |
| Neon | glowing light bars |
| Terminal | text-mode bars in green monospace |
| Sparklines | tiny live graphs of the last minute (CPU, memory, GPU, disk, temperatures, network) |
| Dials | half-circle speedometers with a needle |
| Equalizer | rising bars that warm up as they fill |
| Glass | frosted capsules with glossy bars |
| Badges | each number on a chip tinted by load |
| Spectrum | live graphs coloured blue → red by height, and a cool-to-hot scale with a marker for AI limits |
| LCD | amber calculator screen with ghost digits |
| Underline | big numbers with a live graph beside them and a thin level line under each |

To switch quickly, right-click the strip → **Design** and pick one.

Every design can be combined with:
- **Colours**: brand (each AI in its own colour), monochrome, or traffic light (green → amber → red as a limit fills).
- **Text size**: small, normal or large.
- **Size & spacing** sliders: gauge length, space between groups, row spacing. Plus for Cards: card height, inner padding, corner roundness, tile strength and outline.
- Gauges on system metrics.
- A dark backing behind the strip.

**Layout**: choose which items show and in what order. Single-line items stack two to a column. If the taskbar runs out of room, reset times are hidden and gauges narrowed first, then items drop off from the end of the list.

**Pin it**: after installing, search for Usage Monitor in the Start menu, right-click it and choose **Pin to taskbar**. Clicking the pinned icon opens the details panel.

**AI usage** options:
- Show **used** or **remaining**.
- Reset time as a **countdown** (`3h`), **clock time** (`21:10`) or hidden.
- Show **both limits**, the **5-hour** only, or **weekly** only. With one limit, each AI fits on a single line.
- Number of segments in the Segments design.

## Using it

- **Click** the strip for the details panel (Overview / Processes). **Reset** clears min/max/average. **📌** keeps the panel open.
- **Drag** the strip along the taskbar to move it, also onto another screen's taskbar (or right-click → **Move to the other screen**). Settings → General → **Reset position** puts it back next to the clock.
- **Free up memory** (Settings → General, or right-click the strip) does what RAMMap's *Empty Standby List* and *Empty Working Sets* do, then shows how much was freed. Windows asks for admin permission each time.
- Settings are saved in `%APPDATA%\UsageMonitor\settings.ini` when you save them, and again on exit.

## What the AI limits read

All of these are opt-in under Settings → Accounts. Requests go straight to each provider and nothing is sent anywhere else. The approach follows [CodeZeno's Claude Code Usage Monitor](https://github.com/CodeZeno/Claude-Code-Usage-Monitor).

| Source | Login it uses | Asks |
|---|---|---|
| Claude | Claude Code's `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` |
| ChatGPT | Codex's `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage` |
| Gemini | Antigravity's CLI: runs `agy usage --json`, the same numbers the Antigravity app shows | nothing extra; agy talks to Google itself. Without agy it falls back to the Antigravity login in Credential Manager. |

## Build by hand

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`UsageMonitor.exe --snapshot <folder>` renders the strip in every design, the panel and each Settings page to PNGs, then exits. It's handy for checking changes.
