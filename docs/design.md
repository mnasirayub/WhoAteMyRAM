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
- `Updates.cs`: Update Watch, the record of versions and the comparison
- `Advisor.cs`: finds unused services, programs and startup entries from an allow list and from evidence; `Tray.cs`: the tray panel and the Optimize page
- `Notice.cs`: the notifications, drawn by the app itself so that each one can show its evidence. They never take the focus, and wait while a full-screen program or "Do not disturb" is on
- `setup/Setup.cs`: the setup program; it unpacks the files and runs `install.ps1`
- `Services.cs`: lists services; stops or starts one through a short-lived elevated PowerShell. Names are checked against an allow list before they reach its command line, and it uses .NET only, so no module from a user folder is loaded with administrator rights
- `Ui.cs`, `Pages.cs`: one control that draws everything, and only when something changed

Ubuntu, in `src/` and `web/`: the same parts in JavaScript, reading /proc, with a loopback HTTP server (one-use launch key, strict cookie, Host and Origin checks) and the interface in a browser window. `notice.js` decides what is worth a notification; the desktop itself shows it, because on Wayland a program cannot place a window of its own in the corner. `tray.py` shows the icon with GTK, passes notifications on, and talks to the engine over its input and output. If no icon can be shown, closing the window ends the engine, unless the user chose otherwise.

## Leak verdict
Split a series into 8 windows and take each window's *minimum*. Garbage collection makes totals saw-tooth, but a leak raises the floor.
A leak needs: enough growth, floors rising in at least 6 of 7 steps, no single jump holding over 60% of growth, and growth that has not levelled off.
5 minutes of evidence gives "suspected", 30 minutes gives "likely".

## Update Watch
Every 5 minutes each program with at least 30 MB that has run for 10 minutes gets one reading: version, reserved memory, number of processes. Reserved memory is used because memory in RAM also falls when other programs need room. Today keeps all readings, a past day only its median. 60 days are kept in `updates.txt`, about 150 KB for 60 programs.
- **Version**: Windows reads the file version, or the folder name of a Store app. A file newer than its process is skipped, because the process still runs the old one. Ubuntu asks the snap, the Flatpak or dpkg, and skips deleted files for the same reason.
- **Comparison**: up to 14 days on each side of every version change, by medians. The step must be 50 MB and 15%, 90% of all pairs of days must agree, and at least half of the step must appear right at the change, which rules out slow growth. The clearest step wins, so a later update does not take the blame.
- **Firm** needs 7 days on both sides, 95% agreement and a similar number of processes. Otherwise it says "maybe".
- **Checked** with simulated programs (4,000 each, day-to-day noise of 10%, 30% and 60% with memory from one day to the next): without a real step, at most 2% got a firm "heavier". A real step of 40% was found firmly in 92 to 98% at 10% noise, but only in 11 to 23% at 30% noise. It prefers to miss a change over blaming an update wrongly.

## Interface
- **Idea**: memory as geology. The overview is a cross-section (time runs left to right) ending in a core sample of now. Deepest is what can never leave RAM, on top is what is free. The "Taken" line separates memory in use from memory that is available.
- **Colour**: each kind of memory has a fixed colour, checked for colour-blind readers in stacking order, plus its own texture and a direct label. Programs share one hue in two steps, because their names are on the labels.
- **Type**: Segoe UI Variable on Windows (already in memory there), Archivo on Ubuntu.
- **Layers**: 180 moments, the 16 largest programs each.
- The page is redrawn with each reading, but never while a mouse button is down, because that would swallow the click.
