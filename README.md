# PcTuner

**See what is holding your Windows PC back, and why.** PcTuner watches the processor, graphics card, memory,
drives and every program once a second, without administrator rights, and puts what it finds in plain words.
It diagnoses first; the few things it can change are shown before they happen, logged, and can be undone.

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)](#requirements)
[![Build and test](https://github.com/ErandBizati/pctuner/actions/workflows/ci.yml/badge.svg)](https://github.com/ErandBizati/pctuner/actions/workflows/ci.yml)

![The Cockpit: the PC as an exploded drawing, every moving part a live reading](docs/cockpit.png)

Every picture on this page is the built-in demo data (`--demo`), not a real PC.

## What it does

- **Draws your PC and shows it working.** The opening view is the machine as an exploded technical drawing:
  the processor, cooler, graphics card, memory, drives and network plug that Windows reports. A tile for each
  thread, memory that fills, fins that take the colour of the card's temperature, and each program wired to
  the part it uses most. Click anything for its numbers and a chart.
- **Says what is using a part, and why.** Click the processor, the graphics card or the memory: the
  programs using it, a plain line on why, and what you can do about it, with the evidence for each
  ([docs/why-panels.md](docs/why-panels.md)).
- **Says what is the limit right now.** 27 rules read ten-second averages and say, for the game or app in
  front, whether the processor, one thread, the graphics card, memory or a background program is in the way,
  with the measurement behind each sentence.
- **Remembers.** A day of history with play sessions, a week of every figure to search and compare, and a
  record of what each program has been caught doing (growing memory, constant writing, background load,
  restart loops) over the last 30 days.
- **Explains spikes.** When the processor or an NVIDIA graphics card jumps well above its usual level, it
  lists the programs whose use rose at the same moment.
- **Notes faults Windows records and never shows.** Crashes, failed services, devices that did not start,
  hardware errors, programs that keep restarting, and slow leaks, kept in a notebook for 45 days.
- **Maps your drives and finds leftovers.** A map of each drive made only when you ask, the files changing
  right now, and what programs no longer installed left behind, each with the evidence for listing it.
- **Watches sound devices.** It flags signs that a sound device has dropped or stopped taking audio, and
  keeps a journal of devices that come and go. It has not yet caught a real failure on the development PC
  ([docs/device-watch.md](docs/device-watch.md)).
- **Walks you through a fix.** Guided fixes are step-by-step fixes you perform yourself; PcTuner only opens
  the right Windows page and checks again afterwards, and remembers which step helped
  ([docs/guided-fixes.md](docs/guided-fixes.md)).

<table>
  <tr>
    <td width="50%"><img src="docs/explore.png" alt="Explore: every recorded figure, searched and compared on one chart"><br><sub><b>Explore.</b> Every figure on record, up to eight on one chart, 5 minutes to 7 days.</sub></td>
    <td width="50%"><img src="docs/history.png" alt="History: the last 24 hours with sessions and spikes"><br><sub><b>History.</b> The last 24 hours, play sessions, and which programs rose with each spike.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/storage.png" alt="Storage: a drive drawn as nested blocks"><br><sub><b>Storage.</b> A drive as nested blocks, by folder or by age, scanned only when asked.</sub></td>
    <td><img src="docs/leftovers.png" alt="Leftovers: what programs no longer installed left behind"><br><sub><b>Leftovers.</b> One item at a time, with the facts, two presses, to the Recycle Bin.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/health.png" alt="Health: faults noted with how often and when"><br><sub><b>Health.</b> Faults with how often and when, and the cause where the files show it.</sub></td>
    <td><img src="docs/setup.png" alt="Setup: the audit and the changes PcTuner could make"><br><sub><b>Setup.</b> An audit of the settings that matter, and each change shown before it is made.</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/guided-fix.png" alt="A guided fix for sound, followed step by step beside the drawing"><br><sub><b>Guided fix.</b> Step-by-step fixes you perform yourself; PcTuner only opens the right Windows page and checks again afterwards.</sub></td>
  </tr>
</table>

More pictures and what each page shows: [docs/views.md](docs/views.md).

## What makes it different

- **It runs without administrator rights.** No elevation prompt, no kernel driver, no Windows service
  installed. What Windows will not tell an ordinary account, PcTuner says it cannot read, and does not work
  around. One feature needs more: frame timing only works for accounts in the Performance Log Users group (or
  administrators); without that the app says so and carries on.
- **It shows its own cost.** The footer of every page gives the collector's processor share, memory and time
  per sample, and this window's own share of the processor and the graphics card, live. The budget is under
  1% of the processor for collector and dashboard together; the measurements, including the cases that go
  over, are in [docs/overhead.md](docs/overhead.md).
- **It never ends a program.** Nothing in the app closes or ends another program's process. *Hold* pauses a
  program you pick and lets it go again; that is the only thing PcTuner does to a program, and only when asked.
- **It removes only what you pick, to the Recycle Bin, in two presses.** Nothing is selected for you and there
  is no "remove all". The first press shows exactly what would happen; the second reads everything again
  before acting. Two exceptions, both stated on screen: a start-up entry of your own whose program is gone is
  removed from the registry (saved first, with *Put it back*), and if Windows itself asks whether to delete
  something too large for the bin and you say yes, PcTuner reports it as removed permanently.
- **Everything stays on the PC.** There is no telemetry, no account and no update check; the code makes no
  network connections at all. What it keeps is listed file by file in
  [docs/what-is-kept.md](docs/what-is-kept.md), with program names as file names only and account names
  replaced in event text.
- **It says what it measured, not what to think.** The words are facts: what rose, by how much, how often.
  Tests check the sentences the app produces against a list of words it must never use about a program.

What it defends against and what it does not is written down in [docs/security.md](docs/security.md).

## Honest status

PcTuner is young, and it was written and tried on **one PC** (a desktop with an AMD processor and an NVIDIA
card). 1,787 automated tests pass, but tests are not the same as use. What that means in practice:

| Part | Where it stands |
|---|---|
| Monitoring, findings, history, the record, Explore, timed watches, alerts | Built and run on the development PC. Only some of the 27 rules have fired on real data; the rest are covered by tests on synthetic data. One rule (threads queuing for the processor) is switched off, because its counter costs too much to read every second. |
| Frame timing | Built, measured against a browser view and an animated wallpaper. **Not yet run against a game.** DirectX only; Vulkan and OpenGL games write no such events. |
| Spikes | Built, and seen working in live runs with stand-in load; not yet with a game. For one logical processor, programs are tied to the spike **by timing only**: Windows does not tell an unelevated program which program ran on which core. Graphics spikes are **NVIDIA only**. |
| Graphics card readings | NVIDIA only. A card from AMD or Intel is drawn and named, with its figures "not read". Per-program graphics figures come from Windows and should work for any card, but have only been run on NVIDIA. |
| Drive map and live writes | Built and run on real drives. A big system drive takes about a minute, because reading the file table directly needs an administrator. **Which program wrote which file cannot be told** without an administrator, so the two lists are shown side by side and not joined. |
| Leftovers | The look has run on a real PC (read only). **The final "Move it" press has only run in the demo and in tests**, never on a real leftover. |
| Changes in Setup (two of them: Game Mode back on, leave the Power saver plan) | The mechanism is built and tested against a pretend PC. **It has never been used on a real PC.** |
| Hold | Proven on test programs only; never run on a browser or a game. |
| Sound and device watch | Built. It flags signs that a sound device has dropped or stopped taking audio. Every rule is tested on fakes, and it ran on the development PC without a false finding, but it **has not yet caught a real failure on the development PC**: no device was lost and no sound stalled while it watched, and Windows' own device-change reports have never been seen arriving, so it polls as well. |
| Guided fixes | Built: nine fixes, each a list of steps you perform yourself; PcTuner only opens the right Windows page and checks again afterwards. **The sound fix has not been walked through during a real sound failure.** |
| Processor temperature | Not built: it needs a kernel driver, and PcTuner must work without one. |

The long version, with every "checked" and "not checked", is [docs/status.md](docs/status.md).

## Requirements

- Windows 10 or 11, 64-bit. It has only been run on Windows 11 so far.
- To build: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). A published build carries
  its own copy of .NET and needs nothing installed.
- An NVIDIA card for graphics card load, temperature, power and fan readings.

## Download

1. Get `PcTuner-<version>-win-x64.zip` from the [latest release](https://github.com/ErandBizati/pctuner/releases/latest).
2. Right-click it, *Extract All*.
3. Open the extracted folder and run `PcTuner.App.exe`. Nothing needs installing, .NET included.

Builds are not code-signed, so Windows SmartScreen will warn the first time one runs (*More info*, *Run
anyway*). Each release lists the zip's SHA-256, so you can check your download with `Get-FileHash`. If you would
rather not run a stranger's program, build it yourself:

## Build from source

```powershell
git clone https://github.com/ErandBizati/pctuner.git
cd pctuner
dotnet build -c Release
dotnet test -c Release --no-build
dotnet run -c Release --project src/PcTuner.App
```

To look around without measuring anything, run the scripted demo:

```powershell
dotnet run -c Release --project src/PcTuner.App -- --demo
```

`.\publish.ps1` builds the standalone program into `publish\PcTuner`. More, including how to run a second
copy beside an installed one, is in [docs/building.md](docs/building.md).

## First run

1. Start the app. It starts its collector itself and stops it when the window closes.
2. The **Cockpit** opens: your PC, drawn from what Windows reports. Drag to turn it, click a part or a
   program for its numbers. *Customize* (under the drawing) sets the cooler you have and the theme.
3. Play, stream or work as usual, then look at **Findings** at the right: each card says what was measured
   and what it means. No cards means nothing was over a limit.
4. After a while, **History** shows the day and its spikes, **Record** shows which programs keep turning up,
   and **Health** shows what Windows logged.
5. **Setup** lists what in the PC's settings is worth a look. Read the reasons; changing anything is up to you.
6. **Storage** scans nothing until you press *Scan*.

## Documentation

| Page | What is in it |
|---|---|
| [docs/status.md](docs/status.md) | What is built and how far each part has been proven |
| [docs/views.md](docs/views.md) | Every page of the dashboard, and how the machine is drawn |
| [docs/how-it-works.md](docs/how-it-works.md) | The projects, how findings are decided, long-term checks, robustness |
| [docs/spikes.md](docs/spikes.md) | What a spike is, how it is tied to a program, what it cannot say |
| [docs/storage.md](docs/storage.md) | Drive map, live writes, leftovers and the removal rules |
| [docs/what-is-kept.md](docs/what-is-kept.md) | Every file PcTuner writes |
| [docs/overhead.md](docs/overhead.md) | What PcTuner itself costs |
| [docs/security.md](docs/security.md) | What it defends and what it does not |
| [docs/building.md](docs/building.md) | Building, running, the demo and the tests |
| [docs/device-watch.md](docs/device-watch.md) | The sound and device watch: what it flags, what it cannot tell, what has been seen working |
| [docs/guided-fixes.md](docs/guided-fixes.md) | Step-by-step fixes you perform yourself, and how to add one |

The research behind the design, with its sources, is in [`reports/`](reports) and
[`research_notes/`](research_notes).

## Contributing

Contributions are welcome, and the most useful ones are things one PC cannot give: running it on other
hardware and saying what was wrong. Good places to start:

- graphics card readings and spikes for AMD and Intel cards,
- a card, processor or board that is drawn wrong (there is an issue form for that),
- more guided fixes (they are data: see [How to add a guided fix](docs/guided-fixes.md#how-to-add-a-guided-fix)),
- a rule that fired when it should not have, or stayed quiet when it should have fired.

[CONTRIBUTING.md](CONTRIBUTING.md) has the build steps and the rules the project keeps (unelevated, a cost
budget, tests on fakes, careful wording). Security reports: [SECURITY.md](SECURITY.md).

## Licence

[MIT](LICENSE). The bundled font, Plus Jakarta Sans, is under the SIL Open Font License; see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Made by [Bizati Digital](https://bizati.net).
