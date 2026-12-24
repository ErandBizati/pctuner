# The views

What each page of the dashboard shows, and what the drawing of the machine is made from. Every picture is the built-in demo data, not a real PC.

[Back to the documentation index](README.md) · [Project README](../README.md)

## The views

| View | What it shows |
|---|---|
| Cockpit | The PC as an exploded drawing (see [Status](status.md)). Click any part or program for its numbers, chart and actions. Clicking the processor, the graphics card or the memory also lists what is using it, why, and what you can do ([why-panels.md](why-panels.md)). |
| Details | The meters, per-thread bars, top processes and findings (the old Overview). |
| Explore | Search every recorded figure and compare up to eight on one chart, 5 minutes to 7 days. |
| Watch | Timed watches and their reports, your alerts, and programs on hold. |
| Memory, Health | As before. |
| Storage | Map: each fixed drive with its size, free space and when its map was made; the map as nested blocks by folder or by age, the largest items here, and the item picked with Open in Explorer and Copy path. Writing now: files changed in the last 5 minutes, the programs writing most and each disk's write rate. Leftovers: what programs no longer installed left behind, grouped (saved data folded), each item with its kind, size, last change, signs and what can be done; a side panel with the evidence and the two presses; a box to find everything left by one program; the removal history with Put it back. |
| History | The last 24 hours, a point a minute, with play sessions as bands, findings as marks and spikes as ticks; then each session with its averages, peaks and what was found during it, and beside them the spikes of the last week. |
| Record | Programs that have been caught at something (a leak, constant writing, background load, crashes, hangs, restart loops, use far outside their own usual range, repeated bursts in the background), as columns over the last 30 days and as a list scored by how many days, kinds and episodes. |
| Setup | The audit on the left, the changes on the right. |

Findings appear in the column on the right of the Cockpit and of Details. A finding that has a guided fix
carries a "Fix this step by step" button, which puts the steps in that column until the walk is closed; for
sound there is also a "Sound not working?" link at the foot of the column. Guided fixes are step-by-step
fixes you perform yourself; PcTuner only opens the right Windows page and checks again afterwards. See
[guided-fixes.md](guided-fixes.md).

The sound findings come from the sound and device watch, which flags signs that a sound device has dropped
or stopped taking audio. It has not yet caught a real failure on the development PC. See
[device-watch.md](device-watch.md).

![Explore](explore.png)

![Watch](watch.png)

![Storage, with demo data](storage.png)

![A guided fix in the findings column, with demo data](guided-fix.png)

![A held program in the inspector](cockpit-inspector.png)

![Search](search.png)

![Record](record.png)

![History](history.png)

![Setup](setup.png)

All of these are the built-in demo data. No other monitoring tool surveyed draws the machine in 3D (searched,
none found; see the December 2026 section of the report), so there was nothing to compare these against.

The record says what was measured and how often. It never says a program is malicious or broken, and nothing
in the app ends a process. Hold stops one and lets it go again; that is the only thing PcTuner does to a
program, and only when asked.

## Memory view

The **Memory** tab (or a click on the overview's memory card) shows where the commit has gone.

![Memory view with demo data](memory.png)

- **The bar** splits the commit into the three largest programs, all other programs, and the part no program
  owns: the kernel's pools, and shared memory (including some GPU memory) that Windows does not assign to
  anyone. Each program keeps its colour while it is in the top three.
- **The list** is the twenty largest programs, each added up over all its processes: commit, what is in RAM,
  how the commit changed over the last ten minutes, handles, and what it is doing (CPU, GPU, reading or
  writing, growing). Click a program for its six largest processes and what each is for ("page or tab",
  "graphics", "Claude Code session", "runs server.js"). Windows services (svchost) show only a process
  number: they run under other accounts, so their command lines cannot be read without administrator rights.
- **Limits.** "In RAM" counts pages shared between a program's processes once for each, so it can exceed the
  commit. Change is only known since the collector started. The "doing" figures are smoothed over about five
  seconds. Roles come from each process's command line, read only for programs you open and never for the
  app the analysis is centred on (anti-cheat software watches who opens a game); only the role is kept, never
  the command line, which can hold passwords. Nothing here closes a program.
- **The commit limit** can rise when Windows sizes the page file; the view and the commit finding both say so,
  and the finding is then a warning rather than critical.
- **Checked** against Windows' own counters on the development PC: commit, limit, kernel pools, page file and
  the sum of private bytes agree to within the moment between readings. Dashboard cost with this view open:
  0.18% CPU in the background and 0.45% with motion always on, against 0.18% and 0.82% for the overview
  (single runs of 40 to 60 seconds, the PC idle). Clicking through it was checked with UI automation and
  demo data, not by hand.

## Health view

The **Health** tab lists things that are not working as they should, including ones Windows records and never
shows. It is a notebook: each fault is one entry with how often and when, kept for 45 days in
`%LOCALAPPDATA%\PcTuner\health.json`. One finding on the overview points to it when something serious was seen
in the last 24 hours.

![Health view with demo data](health.png)

| What is looked at | How | Catches, for example |
|---|---|---|
| The System and Application logs | Every 30 s, and the last 14 days the first time | Crashes, error boxes, shell restarts, failed services, drive, graphics driver and hardware errors, unclean shutdowns, running out of memory or network ports |
| Services and devices | Every 10 min | An automatic service stopped with an error; a device Windows could not start |
| Programs that keep restarting | The process list read every 40 ms for 8 s, every 3 min | A helper that fails within a tenth of a second, which a list read once a second never shows |
| Why such a program fails | Its files are read, not run: which libraries it needs, which copy Windows would pick from the PATH, and whether that copy has what is asked for | An old copy of a shared library listed before the right one, with the fix |
| Slow leaks | Every 15 min, over 3 hours | 50 handles a minute, or a third of a megabyte a minute, with nothing ever given back |
| The displays | Every 5 s, as a note only | What was rearranged just before something else broke |
| Device set-up and Defender logs (added December 2026) | With the other logs, by event number only | A device that failed to start or set up, or reconnects four times in ten minutes; corrected and uncorrected hardware errors by component, with a rate per day; firmware limiting the processor (a note); Defender detecting something, failing to act, or being switched off. Only "a device had a problem starting" has fired on real data |

Notes:

- **Known events have their own wording. An unknown error is still noted** as "other errors from X"; unknown
  warnings are not. Events that healthy PCs log are dropped; the list, with reasons, is in `EventRules.cs`.
- **"Shortly before"** is order in time within five minutes, and claims nothing more.
- **Everything is read-only and unelevated**, and nothing leaves the PC. Account names in event texts are
  replaced before they are kept.
- **Tested against real faults.** On 2026-12-01 it found, unprompted, the Explorer errors of the two days before,
  daily network port exhaustion nobody had noticed, and LuminalShine's display helper failing 12 times a minute,
  which it traced to `C:\mingw64\bin` being ahead of LuminalShine's folder in the PATH. The helper's own log
  agreed on the rate. The two Corsair leaks are unit-tested with their measured rates; they have not been
  caught live, which takes three hours.
- **Cost:** the collector measured 0.18% CPU and 59 MB over four minutes with all of it on, no different from
  before. A burst uses about a sixth of one core for 8 seconds, at the lowest priority.
- **Limits.** Faults no log records (a program quietly doing nothing, a web service that is down) are not seen.
  Restart loops and slow leaks are only seen while PcTuner runs. Scripts, browsers, build tools and Windows' own
  helpers are left out of the restart check, so a loop among those is missed. Failing scheduled tasks and other
  programs' log files are not read. The wording and the lists of harmless events come from one PC.
- `PcTuner.Service --health [minutes]` prints all of it once, without saving anything.

## Customize

![Customize](customize.png)

The button under the drawing opens a panel; every choice shows at once and is kept in `settings.json`. A word
in that file that this build does not know counts as the default and costs nothing else in the file.

- **Theme**: four themes (Bizati, Carbon, Blueprint, Workshop), which dress every page, and an accent colour.
- **The machine**: an air cooler or a 240 or 360 mm liquid cooler, the graphics card and its fans, the colours of
  the board, card, cooler and fan blades, light rings on the fans. Windows does not say which processor cooler
  is fitted, so that is yours to pick; pump speed and liquid temperature are not readable and not shown.
- **Movement**: fans and wires while the window is in front (default), always, or with each reading; their
  speed; a turntable; whether the drawing comes apart on opening.
- **The drawing**: how far it is pulled apart, line weight, grid, labels, centre lines, the program list, and the view it
  opens with.

Fonts: Plus Jakarta Sans comes with the app under the SIL Open Font License (`Fonts/OFL.txt`); static weights
made from the variable font, with figures of one width and a wider space.

## Processor and memory

`ProcessorCatalogue.cs` tells from the processor's name which socket it belongs to: AM3 to AM5, Threadripper and
EPYC, LGA775 to LGA1851 and the large Intel ones, or soldered into a laptop. That gives the size of the package,
pins, pads or solder, and the shape of the lid. How many dies carry cores, which threads are on which, which two
share a core and which cores are the efficient kind comes from Windows' own list, so a Ryzen 7 3700X has one die of
cores beside its I/O die and a 5950X two. The dies are drawn larger than life, or their tiles could not be read, and
the server packages smaller, to fit. Above 64 threads Windows splits its list, and the dies are then assumed.

The slots come from the firmware (SMBIOS): how many, which are filled, with what, and whether they are sticks, laptop
sticks lying flat or soldered chips. They count outwards from the processor, A1, A2, B1, B2, by the channel and
number in their names, or in the firmware's order where the names do not say. A DDR4 stick's notch sits where the
standard has it, nearer the expansion slots, and its front looks at the processor, as in the manual of the board
this was developed on.

Assumed, not confirmed: that the firmware's "DIMM 0" is the slot nearer the processor (the usual case); the notch's
exact place in DDR3, DDR5 and laptop sticks; which side of a Threadripper or X299 board holds which channels; the
exact sizes of the oldest and the laptop packages; and at which end of its side a single Ryzen core die lies.

## Graphics cards

`CardCatalogue.cs` holds 74 GeForce models from the GTX 600 to the RTX 50, one card for each Radeon generation
from the HD 7000 to the RX 9000, and one each for Arc, workstation cards, laptops and graphics inside a processor. A model is one line
of measures (length, height, slots, fans, power sockets, memory chips, plate, finish); there are no model files.

Each follows the card its chip's maker sold. Where models differed only in their lettering (GTX 1070 and 1080,
RTX 4080 and 4090) the drawings differ only in what is on the board, and the label beside the card tells them apart. Where no such
card was sold (GTX 950, 960, 1050, the GTX 16 series, RTX 3050, 3060, 4060, 4070 Ti, 5060, 5070 Ti, RX 9000) it
is a usual one. Short cards are drawn a little long, so that the chip and memory stay readable. Measures come
from makers' pages and reviews; some details could not be confirmed, such as the Titan Z's shroud and the plates of the oldest cards.

Windows knows the chip and who built the board, not its cooler: a card from a board maker is drawn as the
original, and *Its fans* in Customize gives it one, two or three instead. A model that is not in the list is
drawn as the nearest one that is, and the panel says so. With several cards, the one whose readings are shown is drawn.
Only NVIDIA's driver is asked for readings; a card of another maker is drawn and named, with its figures "not read".

The icon is drawn by `tools/make-icon.py` (Python with Pillow), each size for itself.
