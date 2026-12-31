# WhoAteMyRAM: design

WhoAteMyRAM (called Khoji, then Strata until version 2) shows exactly where a machine's RAM, CPU and disk go, and proves which programs are leaking.

## Goals
- Account for 100% of physical RAM, including what Task Manager hides: kernel pools, drivers, compression, standby cache, GPU shared memory.
- Name the real owner: the project folder behind `node.exe`, the service behind `svchost.exe`, the app behind `msedgewebview2.exe`, the driver behind a pool tag.
- Detect leaks from evidence over time, not from one large number.
- Stay light: a monitor must not be one of the programs it warns about. Runs on Windows and Ubuntu.

## Not goals
- No "RAM booster". Emptying working sets only makes the next access slower.
- Nothing is stopped without the user's agreement, and nothing is ever deleted. No telemetry, no network traffic (the Ubuntu version uses 127.0.0.1 between its engine and window).

## Approaches considered
| Approach | Why / why not |
|---|---|
| Electron | Cross-platform, but the monitor would itself be a top memory user, and its unsigned build is blocked by Smart App Control |
| Go + system webview | The first choice. Small and fast, but Smart App Control blocked the unsigned binary on the target computer, and that protection stays on |
| .NET / WPF | Not for Ubuntu, and also an unsigned binary |
| Node.js + browser window | One codebase, but measured on Windows it needed 10 processes and about 241 MB. Kept for Ubuntu |
| **C# hosted by Windows PowerShell (chosen for Windows)** | One process, nothing to install, already signed. Costs a compile of about a second at each start |

## Parts
Windows, in `windows/`:
- `launch.js`: starts PowerShell without a console and compiles the C# files; `install.ps1`: install and remove
- `Probe.cs`: NtQuerySystemInformation, PDH, VirtualQueryEx; `Space.cs`: disk usage
- `Model.cs`: history, leak verdicts, ownership, layers; `Engine.cs`: rates, findings, saved history
- `Story.cs`: the answer in one line, and who took or gave back memory
- `App.cs`: sampling every 2 s with a window and every 10 s without, deep scan, settings, single instance, tray icon, which stays when the window closes
- `Advisor.cs`: finds unused services, programs and startup entries from an allow list and from evidence; `Tray.cs`: the tray panel and the Optimize page
- `setup/Setup.cs`: the setup program; it unpacks the files and runs `install.ps1`
- `Services.cs`: lists services; stops or starts one through a short-lived elevated PowerShell. Names are checked against an allow list before they reach its command line, and it uses .NET only, so no module from a user folder is loaded with administrator rights
- `Ui.cs`, `Pages.cs`: one control that draws everything, and only when something changed

Ubuntu, in `src/` and `web/`: the same parts in JavaScript, reading /proc, with a loopback HTTP server (one-use launch key, strict cookie, Host and Origin checks) and the interface in a browser window. `tray.py` shows the icon with GTK and talks to the engine over its input and output. If no icon can be shown, closing the window ends the engine, unless the user chose otherwise.

## Leak verdict
Split a series into 8 windows and take each window's *minimum*. Garbage collection makes totals saw-tooth, but a leak raises the floor.
A leak needs: enough growth, floors rising in at least 6 of 7 steps, no single jump holding over 60% of growth, and growth that has not levelled off.
5 minutes of evidence gives "suspected", 30 minutes gives "likely".

## Interface
- **Idea**: memory as geology. The overview is a cross-section (time runs left to right) ending in a core sample of now. Deepest is what can never leave RAM, on top is what is free. The "Taken" line separates memory in use from memory that is available.
- **Colour**: each kind of memory has a fixed colour, checked for colour-blind readers in stacking order, plus its own texture and a direct label. Programs share one hue in two steps, because their names are on the labels.
- **Type**: Segoe UI Variable on Windows (already in memory there), Archivo on Ubuntu.
- **Layers**: 180 moments, the 16 largest programs each.
- The page is redrawn with each reading, but never while a mouse button is down, because that would swallow the click.
