<p align="center">
  <img src="docs/images/banner.svg" alt="WhoAteMyRAM. Your RAM is full. Find out who ate it." width="100%">
</p>

<p align="center">
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-2b7fd1">
  <img alt="Ubuntu 24.04 or newer, beta" src="https://img.shields.io/badge/Ubuntu-24.04%2B%20beta-c47a12">
  <img alt="No dependencies" src="https://img.shields.io/badge/dependencies-0-0f9a7a">
  <img alt="No telemetry" src="https://img.shields.io/badge/telemetry-none-0f9a7a">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-8a4fa3"></a>
</p>

<p align="center">
  <a href="#install">Install</a> &nbsp;|&nbsp;
  <a href="#what-it-does">What it does</a> &nbsp;|&nbsp;
  <a href="#how-it-decides">How it decides</a> &nbsp;|&nbsp;
  <a href="#safety-and-privacy">Safety and privacy</a> &nbsp;|&nbsp;
  <a href="#development">Development</a>
</p>

WhoAteMyRAM is a small, native memory monitor. It accounts for all of your physical RAM, names the program that is really behind each process, proves which ones are leaking, notices when an update makes a program heavier, and helps you turn off what you do not use.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/overview-dark.png">
  <img src="docs/images/overview-light.png" alt="The overview: one sentence names the program that holds the most RAM, and a chart shows all memory as layers over time.">
</picture>

<sub>All pictures show the real app with sample data.</sub>

## Install

### Windows 10 or 11

```bat
git clone https://github.com/mnasirayub/WhoAteMyRAM.git
cd WhoAteMyRAM
install.cmd
```

Then open **WhoAteMyRAM** from the Start menu. It needs no administrator rights and nothing else to install: it runs on the Windows PowerShell and .NET that are already part of Windows. Remove it in Settings, Apps.

### Ubuntu 24.04 or newer (beta)

```sh
git clone https://github.com/mnasirayub/WhoAteMyRAM.git
cd WhoAteMyRAM
sudo apt install nodejs npm
npm run build:deb
sudo apt install ./dist/whoatemyram_3.2.0_all.deb
whoatemyram
```

This version has automated tests but has not been tried on many real desktops yet. Reports are welcome.

## What it does

### Finds leaks, with proof

A big number is not a leak. WhoAteMyRAM watches how memory grows and shows its evidence, how fast it grows and what to do about it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/findings-dark.png">
  <img src="docs/images/findings-light.png" alt="Findings: a program that is leaking memory, with the evidence and advice.">
</picture>

### Notices when an update made a program heavier

Programs update themselves, and nobody tells you that the new version needs a third more memory. **Update Watch** compares each program before and after every update and says how sure it is.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/updates-dark.png">
  <img src="docs/images/updates-light.png" alt="Update Watch: programs with one bar for each day before and after an update, and the result, such as 38% heavier.">
</picture>

### Turns off what you do not use

One button for everything you ticked. You see what each item does and what stops working without it. Nothing is deleted, and services can be turned on again on the same page.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/optimize-dark.png">
  <img src="docs/images/optimize-light.png" alt="Optimize: services that are safe to stop, items that are your choice, and programs that have not been opened for a long time.">
</picture>

### Stays out of the way

<table>
<tr>
<td width="320">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/panel-dark.png">
  <img src="docs/images/panel-light.png" width="300" alt="The panel at the tray icon.">
</picture>
</td>
<td>

Close the window and it keeps watching from the tray. Click the icon for the answer, the largest programs and **Optimize**.

Measured on one Windows 11 computer:

| | RAM | CPU, of one core |
|---|---|---|
| In the background | about 27 MB | under 0.1% |
| Window open | about 46 MB | 3 to 4% |

</td>
</tr>
</table>

### And the rest

| Page | What you see |
|---|---|
| **Overview** | The answer in one line, all RAM as layers over time, and who took or gave back memory and when |
| **Programs** | Processes grouped by owner: the project behind `node.exe`, the service behind `svchost.exe`, the app behind a WebView |
| **Services** (Windows) | Each service with its RAM, maker and purpose, and what stops working if you stop it |
| **Findings** | Leaks of memory, handles, threads and graphics objects, dev servers left behind, duplicates, busy CPU |
| **Updates** | Which programs got heavier or lighter with an update, and which are still being compared |
| **Kernel** | Memory held by drivers, which program lists do not show |
| **Startup** | What starts with your computer, and what it costs |
| **Storage** | Where disk space piles up. It only measures |

## How it decides

<details>
<summary><b>What counts as a leak?</b></summary>

<br>

The history of a process is split into 8 periods, and the lowest point of each is compared. Garbage collection makes memory go up and down, but only a leak keeps raising the floor.

- 5 minutes of a rising floor: *possible leak*
- 30 minutes: *leaking*
- Single jumps and warm-up growth do not count

</details>

<details>
<summary><b>When is an update blamed?</b></summary>

<br>

While it runs, WhoAteMyRAM notes the version and the reserved memory of each program every 5 minutes, and keeps one number for each day.

- 4 days of use before and 4 after the update: *maybe*
- 7 and 7 days, at least 95% of all day-by-day comparisons on the same side, and about as many processes as before: *heavier* or *lighter*
- Steps under 50 MB or 15%, and growth that began before the update, do not count

It shows that the change came with the update. It cannot see why, so if you also began to use the program differently that week, keep this in mind. The first result needs at least a week or two. Development runtimes such as Node.js are left out, because their memory depends on your project.

</details>

<details>
<summary><b>What counts as unused?</b></summary>

<br>

- **Services**: only a short list of known ones is ever suggested. Updaters, security, drivers and search are never on it. A service that another one needs is left out, and so is a database with an open connection.
- **Running programs**: idle for 10 minutes and not in front during the last hour. They are asked to close, so they can still offer to save your work.
- **Installed programs**: not opened for 45 days, according to the record Windows keeps and to what WhoAteMyRAM saw itself. If there is no record, the list says so.

</details>

<details>
<summary><b>What is the difference between "In RAM" and "Reserved"?</b></summary>

<br>

- **In RAM** is the physical memory that only this program is using right now. This is what fills your RAM.
- **Reserved** is everything the program has asked for, wherever it is: in RAM, compressed, in the page file, or not used yet. Leaks show here first.

</details>

<details>
<summary><b>Why is there no "RAM booster" button?</b></summary>

<br>

Boosters push memory out to disk so that a number gets smaller. The programs then have to read it back, which makes the computer slower. WhoAteMyRAM gives memory back by turning off things you do not need.

</details>

## Safety and privacy

- **Nothing happens without you.** It never ends or stops anything on its own, and it never deletes your programs or files.
- **No administrator rights.** On Windows the app runs as a normal user. A change to a service runs in a separate, short-lived helper that Windows asks you to allow.
- **Nothing leaves your computer.** No telemetry, no account, no network requests. The Ubuntu version uses a local connection between its engine and its window. History stays in your user folder.

## Development

```sh
npm test                     # Ubuntu version
npm run test:windows         # Windows version, logic
npm run test:windows:live    # Windows version, against the real system
npm run build:exe            # Windows setup program
npm run build:deb            # Ubuntu package
```

| Folder | Contents |
|---|---|
| `windows/` | The Windows app in C#, compiled in memory by Windows PowerShell at each start |
| `src/`, `web/` | The Ubuntu app: a Node.js engine and its interface |
| `test/` | Tests for both |
| `docs/design.md` | How it works inside, and why it was built this way |

The setup program is not signed. Windows can warn about it, and Smart App Control can block it; use `install.cmd` there.

Found a bug or have an idea? [Open an issue](https://github.com/mnasirayub/WhoAteMyRAM/issues). For a wrong finding, add the file from **Findings, Save report**, and remove names you do not want to share first.

## License

[GPL-3.0](LICENSE). The Ubuntu interface uses the [Archivo](https://github.com/Omnibus-Type/Archivo) typeface under the [SIL Open Font License](web/archivo-license.txt).
