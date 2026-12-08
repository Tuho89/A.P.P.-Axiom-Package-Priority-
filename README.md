# Axiom Package Priority (A.P.P.)

A.P.P. is a small Windows 10/11 tray program (C#, .NET 10) that gives games the best CPU threads and moves everything else out of their way. It also gives games memory, disk and GPU priority over background programs, reads and tunes NVIDIA graphics cards per game, and shows a report after each game session. It starts elevated, sits in the tray, and runs without any input from you.

![A.P.P. session report of a Warframe session](docs/session-report.png)

## Download

1. Download **A.P.P.-0.1.0-win-x64.zip** from [Releases](https://github.com/Tuho89/A.P.P.-Axiom-Package-Priority-/releases/latest) and unzip it into a folder of its own: A.P.P. keeps its settings and session files next to the program.
2. Install the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) if it is not installed yet, then run **AxiomPackagePriority.exe**. There is no installer.
3. Windows asks for administrator rights. A.P.P. needs them to move other programs to other CPU cores, change their priorities, read program launch events and set the graphics card.
4. The exe is not code-signed, so SmartScreen may show "Windows protected your PC": click **More info**, then **Run anyway**.

A.P.P. is open source: the whole program is in [src](src), and the release is built from it. To build it yourself, install the .NET 10 SDK and run:

```
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

## What it does

- **Reads the CPU layout from Windows:** physical cores, SMT siblings, P- and E-cores, and the L3 cache of each CCD.
- **Watches every program start,** through Windows launch events and a check every second.
- **Programs you list as "single"** start on the fastest threads (25% by default), and every other process is moved to the rest. **Programs listed as "multi"** start on 75%, and everything else gets the slowest 25%. A single program wins when both run. Both lists start empty: games found by "Detect" do not need them.
- **Games:** A.P.P. finds the installed games of Steam, Epic, GOG, Ubisoft, Battle.net, EA, Xbox and Rockstar by itself: it checks all launchers at every start, and checks a launcher again as soon as a program starts from one of its game folders (next to a game it already knows) that is not on its list, so a newly installed game counts from its first start. A game counts only when its name matches a video game in an online database (Wikidata); Steam games are matched by their Steam id, and Battle.net games also by the product name of their program. Games already on the list keep their state; only new and unanswered ones are looked up. In Settings, "Detect" looks up all of one launcher's games again.
- **Live adjustment:** every second A.P.P. reads how much CPU the prioritized program or game uses. It gets one core more (the next fastest) when it keeps 80% of its threads busy for 5 seconds, and gives one core back when, over 30 seconds, its load would keep one core fewer at most 60% busy. It never goes below 3 cores (all cores on a CPU with fewer), and a starting layout smaller than that begins on 3 cores.
- **Learning per game:** A.P.P. finds out which starting layout and which GPU profile give that game the most frames per second. Over 12 cycles of at least one hour of play each it tests 4 CPU starts (fastest 25%, fastest 50%, 75%, and no change) and 3 GPU profiles at the same time: cycle k runs CPU start k mod 4 with GPU profile k mod 3, so the 12 cycles try every pair once. When a cycle ends while the game runs, the next cycle's start and GPU profile take over at once, so every hour of play counts; an analysis session changes nothing on the GPU, so it counts for cycle 1 only. Frames are counted from Windows' DirectX present events, the same source PresentMon uses. After the 12th cycle the game keeps the winning start, and the winning GPU profile when every cycle could run its profile.
- **Priorities:** while a game or listed program runs, it gets normal memory and disk (I/O) priority and high GPU priority; other programs get low memory and disk priority and below-normal GPU priority. Windows' own processes (everything in the Windows folder), dwm and excluded programs are never changed, and everything is set back when the game closes.
- **Memory:** the Memory page shows the RAM in use, modified, standby and free, commit and paging, and the 12 programs with the largest working sets. If you allow it at the first start, A.P.P. trims the largest idle background program while a game runs and less than 10% of the memory is available (at most one every 10 seconds, the same program at most once every 5 minutes).
- **Memory leaks:** at the first start you choose **Show list of programs** or **Automatic management**. When you close a program's window (A.P.P. must have seen the window open), A.P.P. checks whether it moved to the tray. A program moved to the tray if Windows lists it among the programs that have shown a tray icon (HKCU\Control Panel\NotifyIconSettings), or if its parent process lives in the same folder and is listed (Steam's window belongs to steamwebhelper.exe, its tray icon to steam.exe; a confirmed game is checked on its own). A program that moved to the tray is left alone. Otherwise A.P.P. waits 120 seconds; if the program still runs, it still holds its memory. With the list, a pop-up says "Applications below were closed by user, but still keep memory reserved. These are commonly known as Memory-leak. Wish to exclude or close them?" with Exclude and Close for each program; it never takes the focus and closes by itself after 120 seconds without doing anything. A list left unanswered during a game shows again after the game, saying the programs held memory hostage. With automatic management A.P.P. closes such programs itself. A.P.P. also counts how often you press Close for each program: once you have closed a program 2 times, A.P.P. closes it itself every time it holds memory again, without the pop-up (excluding the program forgets its count). Every step goes to the Memory Leak Log, and the total RAM and video memory in use before and 2 seconds after a close are written down. Windows' own processes, A.P.P. itself and excluded programs are never listed or closed. The video memory of each program is not shown (see Limits).
- **Memory Leak Log page:** the mode (switch at any time), the programs holding memory now (Exclude, Close), the exclusions (exclude any running program from a list like Task Manager's, or remove one; every program not excluded is monitored) and the last 200 log entries.
- **GPU readings (NVIDIA):** the GPU page shows the card's clocks, load, video memory, power and its limits, temperature, fan, performance state, what limits the clock, the clock offsets and the voltage/frequency curve (through NVIDIA's NVML and NvAPI), the GPU load of each program, and whether hardware-accelerated GPU scheduling and Game Mode are on.
- **Session reports:** while a game runs, A.P.P. records one row per second: FPS, the GPU readings, the game's CPU load and live cores, and memory. When the game closes, a report window shows one chart with FPS, GPU struggle, CPU struggle, ease and RAM pressure together, then one chart per line. Zoom with the mouse wheel, drag to pan, double-click for the whole session, and hover to see every value at that second (clocks, power, temperature, FPS...). Dips, spikes and events are marked, and a summary and suggestions follow. Buttons 1 to 12 show the session in which each learning cycle ended (the running cycle shows its newest session), and Export saves the report shown as a PDF where you choose, named after the game, the session, its date, its lowest and highest FPS and today's date. Below the overview the PDF explains the lines, markers and shares, and its last part lists what A.P.P. measured, its suggestions and every dip, spike and event with its time. The last 5 sessions of each game are kept, plus every session in which a learning cycle ended (tray menu: Session report).
- **GPU tuning per game:** the first session of a game is analysis only. After it, the report window offers **Report per run** (each session runs the GPU profile its learning cycle tests, and a report follows it), **Live adjustment** (the power limit follows the game while it runs: one step of 5% of the card's default limit up after 5 s GPU-bound at the power limit, one step down after 30 s under 90% load while it draws at most 85% of the lower limit) and **Reset** (forgets the game's GPU data, profiles and learning cycles). The 3 profiles are: as found (no change); efficient (the power limit lowered to the most the game drew in sessions without changes, plus an undervolt within the safe core offset); performance (the card's maximum power limit and the core and memory offsets at the safe limits). In both modes a session moves to the next cycle's profile as soon as a learning cycle ends while the game runs. The settings found when the game starts are written back when it closes, and after a crash of A.P.P. at its next start.
- **Safe limits:** at the first start you choose a **stability scan** (about 30 minutes with your games closed, again after each driver update: the core offset rises in 15 MHz steps and then the memory offset in 100 MHz steps, 60 seconds of GPU stress each at the maximum power limit, and A.P.P. keeps 30 MHz and 100 MHz below the last steps that passed) or **learn while I play** (the offsets rise 15 MHz and 50 MHz after each clean session of at least 30 minutes and fall back two steps after a crash). If a game crashes more than 5 times, A.P.P. says what the cause could be and which settings were safe.
- **MSI Afterburner:** two programs cannot control the card at once. While Afterburner runs and you have not chosen, A.P.P. changes nothing on the graphics card and asks which program should control it; if you keep Afterburner, A.P.P. only makes reports.
- **Self-resetting programs:** programs that keep putting their own affinity back are remembered and left alone. Protected system processes (System, csrss, Defender...) cannot be changed; each is skipped.
- **Restore:** when the game or program closes, every moved process gets its earlier affinity and priorities back. Exiting A.P.P. restores everything.
- **Core parking:** keeps all cores unparked while it runs. It sets the active power plan's minimum unparked cores to 100% and writes the earlier value back at exit.
- **Window:** an always-on-top window that never takes focus from the game, resizable from a compact view to the full dashboard. It shows CPU and GPU load, the prioritized program with its live core count and load (and for games the GPU profile and a CPU and a GPU learning bar, the GPU bar counting only time that ran with its cycle's GPU profile; once the 12 cycles are done, a "Performance solidified" pill replaces the bars and opens the report of the session in which learning ended, or the last session report), the assigned, free and parked threads, and the GPU, Memory, Memory Leak Log, Settings, Games and About pages.
- **Games page:** one tile per game played or added by hand, in columns, with its progress (learning cycle, the scores of the CPU starts and GPU profiles), its profile (the CPU start and GPU profile it runs now, or the learned ones), its fine-tuning (the 3 GPU profiles and their settings, the power it needs, clean sessions and crashes) and its last session. Each tile starts collapsed to its top part (name, GPU mode, learning cycle and the CPU and GPU learning bars, or the "Performance solidified" pill once learning is done); click that part to expand or collapse that tile alone (the other column does not move), and click the expanded part for the game's last session report. **Add game** opens a pop-up with two tabs: the programs not on the games list yet from the launchers' game folders, Windows' installed apps, Windows Game Bar's games and the programs running now, or Browse for any .exe.
- **Tray menu:** Status, Window, Session report, Memory leaks, Settings, Reload settings, Start at logon, Exit.

## Measured results

A.P.P.'s own numbers from normal play on one PC (Ryzen 9 7900X3D, GeForce RTX 5070 Ti). Each learning cycle is one hour of play, and its score is the median FPS of its minutes.

| Cycle | CPU start | GPU profile | Warframe | World of Warcraft | No Asteroids |
|---|---|---|---|---|---|
| 1 | fastest 25% | as found | 187.8 | 163.5 | 22.8 |
| 2 | fastest 50% | efficient | 242.7 | 128.4 | 20.8 |
| 3 | 75% | performance | 233.1 | 122.5 | 165.7 |
| 4 | no change | as found | 236.0 | 40.9 | 163.6 |
| 5 | fastest 25% | efficient | | 40.8 | 165.9 |
| 6 | fastest 50% | performance | | 89.5 | |

Cycle 4 is the "before": A.P.P. leaves the game's cores alone and the graphics card as found. No game has finished its 12 cycles yet, so A.P.P. has not picked a winner for any of them. One hour per setting is not a benchmark: World of Warcraft ran at 163.5 and at 40.8 FPS with the same CPU start (cycles 1 and 5), and No Asteroids at 20.8 and at 165.9 FPS with the same GPU profile (cycles 2 and 5). The same setting can give very different FPS in different hours, which is why A.P.P. tests every pair over 12 hours before it decides.

![A.P.P. Games page with the learning progress of each game](docs/games-page.png)

Two full session reports, exported by A.P.P. as PDFs: [Warframe](docs/samples/warframe-session-report.pdf), [World of Warcraft](docs/samples/world-of-warcraft-session-report.pdf).

## Files next to the program

| File | What it holds |
|---|---|
| settings.json | percentage, single / multi / exclude lists, the memory leak exclusions, detected launchers and games, and games added by hand |
| learned.json | learning progress per game (CPU starts and GPU profiles, and when each cycle ended), the remembered self-resetting programs, and how many times you pressed Close for each program holding memory |
| gpu.json | your answers to the first-start questions (including the memory leak mode), the card's safe limits, and each game's GPU mode, profiles and crash records |
| leaks.json | the last 200 entries of the memory leak log |
| Sessions\ | the last 5 recorded sessions of each game, plus each session in which a learning cycle ended |

## Limits

- Hardware interrupts are not moved.
- Protected and anti-cheat-protected processes cannot be moved.
- At most 64 logical processors (one processor group) are supported.
- GPU readings and tuning need an NVIDIA graphics card. The video memory of each program is not shown: Windows' counter for it can give impossible values, and nvidia-smi does not always give a value per program.
- The tray check uses Windows' list of programs that have ever shown a tray icon, not the icons showing right now: Windows 11 gives other programs no way to read the current tray.
- Closing a program ends its processes at once; anything unsaved in it is lost.

## Third-party code

The voltage/frequency curve access is ported from Green Curve (MIT license); see THIRD-PARTY-NOTICES.md.
