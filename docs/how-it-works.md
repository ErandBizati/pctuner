# How it works

The projects, how findings are decided, the long-term checks, how to read the figures, and what happens when something goes wrong.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Layout

| Project | Role |
|---|---|
| `src/PcTuner.Core` | Snapshot model, samplers, `Analysis/` (workload detection and rules), `Frames/` (frame timing), `Machine/` (setup audit), `Health/`, `Store/` (safe files, the record, history) and `Fixes/` (the change engine and its catalog). |
| `src/PcTuner.Service` | Collector process. Publishes snapshots on the named pipe `pctuner.snapshots`. Console-hosted for now; meant to become a Windows service. Microsoft's documentation says a low-privilege service account can run ordinary traces, so it may not need to be highly privileged (untested). Once it is a service, `rules.json` beside the binary and logs in the user's folder have to move. |
| `src/PcTuner.App` | WPF dashboard. Unprivileged; reads the pipe. |
| `tests/PcTuner.Tests` | 1,787 tests: rules, workload, long-term checks, storage, the record, history, frame windows, the setup audit's judgements, the fix engine against a pretend PC, health rules, spikes, the drive map, leftovers and their guard, the sound and device watch, guided fixes, plus the dashboard's spring maths and table ordering. On synthetic data and fakes; the few that touch the real PC are listed in [building.md](building.md#tests-that-touch-the-real-pc). |
| `docs/design` | The motion design reference (`motion.md`: principles, published values and sources) and the motion primer (`motion-primer.html`: the same ideas as demos you can play, each with its evidence). Open the primer in a browser; it needs no server. |
| `reports`, `research_notes` | Research behind the design and the feature list, with the notes it was written from. |

## How findings are decided

- **Primary app.** The analysis centres on the app that is rendering and either holds 1 GB or more of VRAM or
  is the window in front. Focus alone is not used, because people alt-tab away from a running game. A light
  app that got the role by being in front gives it up when a heavy one appears.
- **Live coverage.** Only the two background-app rules have fired on real data so far. The other twelve are
  covered by unit tests on synthetic snapshots. (That count is from the first build, which had 14 rules.
  There are 24 now; [status.md](status.md) says which of the later ones have been seen on real data.)
- **Rules** look at 10-second averages. A finding must hold for 3 samples to appear and be gone for 6 to clear,
  so a value hovering at a threshold does not make a card blink.
- **Thresholds** live in `rules.json` next to the collector. Edit and restart; no rebuild.
- **One-thread limit** is read from the primary app's own threads, not from per-core load: Windows moves a
  busy thread between cores, so per-core figures hide it.

## Long-term checks

Five checks look at minutes of history for every process, not just the heavy ones, to catch what a
top-consumers list never shows. They report what was measured and where to confirm it; none says a process
is malicious, and none offers to end one.

| Finding | Fires when | Stays quiet for |
|---|---|---|
| Writing constantly | A program wrote at least 0.5 MB/s over 20 minutes, in most of those minutes, while the disks recorded at least half as much | A burst (an install, a download); output the disks never saw; the kernel's own cache flushing |
| Busy in the background | One process averaged 80% of a core for 10 minutes, with no game running and without being in front | A scan or update that finishes; whatever you are working in; many small processes sharing a name; anything while a game runs |
| GPU busy in the background | The same, for 30% of a GPU engine, with no game running | Anything while a game runs (the background-GPU finding covers that) |
| Memory keeps growing | A process's private memory rose at least 512 MB over 30 minutes, in every third of the window, giving none back | A level load; a start-up ramp that plateaus; a garbage-collected sawtooth; a single jump; the primary app |
| Unusual number of handles | A process holds 50,000 or more, or gained 5,000 steadily over 30 minutes | Ordinary counts that fluctuate |

Limits to know:

- **The thresholds are judgement.** The windows and limits above were chosen for this project, informed by
  the research but not taken from it: no source gives a number for "too many handles" or "writing too much".
  They are in `rules.json` to be tuned. The background-GPU check and handle growth are unit-tested only.
- **The NVIDIA note is half first-hand.** The collector attaches a note to a constant-writer finding for
  `NVDisplay.Container.exe`. The fix is from NVIDIA's own support answer 5940: hotfix driver 621.35 addresses
  excessive background writes to a driver log file. The affected versions (621.14 and 621.24) come from press
  reports; NVIDIA's page does not name them, and some users on those drivers reported no writes. Hotfix
  drivers are withdrawn once a later official driver carries the fix, so this note has a short shelf life.
- **The Instant Replay note is first-hand.** On 2026-11-22 the check flagged `nvcontainer.exe` on the
  development PC at 1.8 MB/s, averaged over 20 minutes of which it wrote in 18. NVIDIA's own capture log
  confirmed the cause: Instant Replay had been recording for 4 hours 24 minutes at 17.5 Mbit/s (about
  2.1 MB/s) into a 375-second buffer in the temp folder on the SSD, started when the Xbox app came to the
  front and stopped when it left, a few minutes before the finding was read. The process had written about 127 GB in the 3.7 days
  it had been running. The note says this is the usual cause, not the only one: `nvcontainer.exe` hosts other
  plugins, and the check adds up every process with that name. One PC, one occasion.
- **Notes need the shipped file.** `rules.json` replaces the built-in notes, so a note has to be in both; a
  test now looks one up through the shipped file. Names in the file match in any case.
- **The commit limit can move.** With a system-managed page file Windows raises the limit as it fills: on the
  development PC it read 42.4 GB on 2026-11-22 and 52.5 GB on 2026-11-30. The commit finding reads the setting
  and words itself accordingly; if it cannot be read, it assumes a fixed limit. Until 2026-11-30 its "Largest" list also added up only the trimmed process list, which left out
  programs made of many small processes (Chrome, at 8.5 GB).
- **Only what it has watched.** History starts when the collector starts and is not saved. The dashboard says
  how many minutes it has until the slowest check (30) is active.
- **Writes are not attributed to disk.** Without administrator tracing, Windows reports everything a process
  wrote through any handle: files, pipes and network together. The finding says so and points to Resource
  Monitor's Disk tab to confirm. On the development PC it flagged a chat application at 2 MB/s, which may
  be pipes.
- **Checked live** with stand-in processes and windows shortened to 3 minutes: a 2 MB/s disk writer, a
  process spinning one core and a process leaking memory were each found. The handle check found a real
  vendor service holding about 91,000 handles.

## Reading the numbers

- **VRAM** includes memory the driver reserves for itself, so it reads about 200 MiB higher than `nvidia-smi` on the test card. The two agree exactly once that is added back.
- **Hard faults** are fault events summed over processes. They include memory-mapped file reads, so a high figure alone does not mean the machine is short of memory, and no rule fires on them. The total ran a little below Windows' `Page Reads/sec` in a quiet 10 s comparison (1 against 6) and has not been checked under heavy paging.
- **Per-process VRAM** is blank for processes Windows over-reports (the desktop compositor showed 14 GB on an 8 GB card).
- **Per-process GPU** is the busiest rendering or compute engine. Video decode is left out; video encode is tracked separately to identify what is capturing.
- **CPU percentages** are time-based. Whether Task Manager agrees depends on the Windows build. Microsoft moved Task Manager to a time-based figure in an optional update of August 2025 (Windows 11 24H2, build 26100.5074), rolled out gradually, and kept the old clock-scaled value as a hidden "CPU Utility" column. On earlier builds and on Windows 10 Task Manager shows the clock-scaled figure and the two can differ. The dashboard has not been compared with Task Manager's window on the development PC.
- **Disk "busy"** is the share of time a disk had work in progress. That is a limit for a hard disk or SATA drive; an NVMe drive can read 100% and still have room, which is why the finding says "busy", not "saturated".
- **Sleep.** The first sample after the PC wakes (or after any gap over 10 seconds) only restarts the rate counters and is not shown or analysed. The long-term history carries on across the gap, counting minutes watched, not minutes passed.

## Robustness

- **Isolation.** A sampler that throws costs that reading, not the collector; after five failures in a row it
  is switched off. Analysis is isolated the same way.
- **No leftovers.** The collector notices that the dashboard that started it is gone, however it went, saves
  its files, closes its trace session and stops itself. If a collector is killed outright, its trace session
  ("PcTuner.Frames", at most 1 MB of buffers) stays until the next collector starts and takes it over. A collector started
  by hand has no dashboard to follow and runs until it is stopped. Exercised: a forced end, the screenshot
  run's own exit, a hand-started collector and a dashboard id that does not exist. Not exercised: the window's
  close button, a real crash, the five-second fallback for a stuck sampler, and two dashboards on one
  collector (it follows the one that started it; the other starts its own, with empty history).
- **Hostile input.** The pipe is two-way: a dashboard may send commands, and the collector treats each one
  as untrusted (size, rate, shape and text limits, all before anything acts on it). The dashboard checks who
  is serving the pipe before reading from it. Data files and the `PCTUNER_DATA` override are checked for links
  and foreign folders. What this does and does not defend against is in [docs/security.md](security.md).
- **Bad input.** A line from the collector that is not a snapshot is skipped and logged. A snapshot from a
  different build still reads: unknown fields are ignored and missing ones take defaults.
- **Logs.** `%LOCALAPPDATA%\PcTuner\logs\collector.log` and `dashboard.log`, capped at 1 MB each. Started
  from inside a Store-packaged app, a program writes to that app's private copy instead (under
  `%LOCALAPPDATA%\Packages\<app>\LocalCache\Local\PcTuner`), and from inside that app a private file hides
  the real one of the same name. A development tool can therefore read a stale log without knowing it.
- **Soak.** 25 minutes with motion always on: the collector's private memory stayed at 44-45 MB and the
  dashboard's between 103 and 113 MB. Handles crept up by 18 (collector) and about 50 (dashboard) over the
  run, which is too small to call either way; a run of hours is needed and has not been done. That run used
  the build from before the long-term checks, the spring engine and logging were added. The longest run of
  the current collector is 262 seconds.
- **One overnight run.** The published program ran for 5.8 hours on 2026-11-21 and 22, unfocused for most of
  it, through 4 hours 24 minutes of NVIDIA recording. Read once at the end: collector 70 MB private, 464
  handles, 473 s of CPU time (0.14% of 16 threads); dashboard 173 MB private, 745 handles, 64 s of CPU time.
  The logs of that run were not checked: the ones read at the time were a stale private copy (see Logs). The
  dashboard's memory is higher than in short runs: 175 MB working set
  against 138-144 MB, and 173 MB private against 103-113 MB in the 25-minute soak of an older build. It is a
  single reading at the end, not a series, so it cannot tell a leak from a plateau.
- **Springs at rest.** That the spring engine stops requesting frames once everything settles follows from
  the code and is covered by unit tests of the maths; it has not been measured in the running app.
- **Not tested:** minimise and restore; focus changing mid-run; an elevated collector; any hardware other than
  the development PC. The GPU figures
are 10 spot readings each and too noisy to rank the two motion rows against each other.

Because the dashboard is not exempt from its own rules, set to "Always" it can appear in the "background apps
are using the GPU" finding while a game runs.

Frame pacing is inconclusive. It was only measured with a game holding the GPU at 95-98%, over 32-second
runs on the 144 Hz display:

- One run with motion on had a median gap of 6.9 ms (144 fps), with 230 of 2,980 frames taking more than
  twice that.
- Later runs had a median of 13.9 ms (72 fps) with motion on and off alike.
- Gaps over 50 ms, which are visible hitches, numbered 12 to 15 with motion on against 4 with it off.

Applying a sample takes under 1 ms on the UI thread, so the hitches are in layout, rendering or GPU
contention; which one is not known. Nothing has been measured on an idle machine.

Minimise and restore is written (motion stops, the last sample is applied on restore) but has not been tested.

Only CPU time was measured for the collector. Each sample takes tens of milliseconds of wall time, part of it
inside GPU driver calls, and whether that disturbs a game's frame times is unknown until frame capture exists.

Re-measure after adding a sampler. One slow driver call (the NVIDIA throttle query, about 13 ms of CPU) is
polled every 5 s for this reason.
