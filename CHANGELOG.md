# Changelog

What changed, in plain words, newest first. Dates are when the work was done.

## 0.9.0

The first ready-made build: a zip with the program, its licence and the licences of the .NET runtime inside
it. It is 0.9 and not 1.0 because PcTuner has only run on one PC so far; [docs/status.md](docs/status.md) says how
far each part has been proven.

### 24 December 2026: what the window itself costs

- **The Cockpit no longer takes a fifth of the graphics card.** Task Manager showed PcTuner at 20% GPU on an
  idle desktop. Measured on the development PC, the same case is now 1.9%, and the default settings in the
  focused window about 3% (it was 36% maximized on a four-monitor desk). Three causes: every picture of the
  drawing costs the same and it was drawn 64 to 72 times a second, in the background too; a covered window
  was drawn as often as a visible one; and a maximized window overhangs the monitors beside it by its
  resize border, and WPF draws a window once per monitor it touches. The table is in
  [docs/overhead.md](docs/overhead.md#the-cockpit-by-pace).
- **How smoothly** (Customize, MOVEMENT): Calm, the default, draws 16 pictures a second and 8 in the
  background; Full draws as fast as the display; Still one picture per reading. Turning and zooming stay
  smooth at every pace. See [docs/motion.md](docs/motion.md#the-cockpits-pace).
- **Nothing is drawn while nobody can see the window**: minimised, on another virtual desktop, display off,
  session locked. On battery power and in a remote session animations are off. A window that other windows
  seem to cover completely still shows one reading in five, because covered is worked out from the other
  windows' outlines and cannot be proved; the pointer or the keyboard used inside the window always counts
  as seen; and while hidden the window looks again every two seconds, readings or no readings.
- **A maximized PcTuner stops one row of pixels short of the taskbar**, which keeps it on one monitor.
  On a monitor larger than the primary one Windows' own maximized size is kept: Windows would add the
  difference between the two monitors to the size asked for. That case follows Windows' documented rule and
  was not tried on such a desk.
- **The footer shows the window's own share** of the processor and the graphics card beside the collector's.
  It is the same figure as PcTuner's row in the graphics card's and the processor's panels: one pass over
  the processes, steadied over the same few seconds.
- **Saving waits out a file that is held for a moment.** A scanner or the search indexer opening one of
  PcTuner's files just as it is replaced made the save fail at once; it is now tried for about a third of a
  second first. A refusal that will not pass (a file marked read-only) still fails at once.
- **A picture taken with `--screenshot` waits until the reading is fully shown.** At a calm pace the app is
  idle between two pictures, and a capture could be half the old reading and half the new; the docs
  pictures of the Cockpit and the three panels were taken again.
- **Measured again with the "what is using it" panels in the same build** (live data, 20 seconds each):
  2.8% of the card focused at Calm, 0.2% with another window focused, 1.3% in the background with fans
  Always, 0.05% covered; at the Still pace 0.2% unfocused and 1.1% focused. The collector's time per sample is unchanged against the build before both changes:
  medians of 14.3 to 14.6 ms before and 14.4 to 16.6 ms after over three alternating runs of `--dump 30`.
- Not checked on a real case: display off, lock, another desktop, battery, a remote session, and the
  pointer overruling a wrong "covered". Whether Calm looks calm has not been judged by a person.

### 24 December 2026: what is using it, and why

- **What is using it, why, and what you can do.** Clicking the processor, the graphics card or the memory
  in the Cockpit now fills the panel with the programs using it (grouped, ranked, with small bars), a
  plain line on why for each, and suggestions tied to what was measured, above the chart and spikes that
  were there before. For the graphics card each program's share comes from Windows' engine counters, with
  the engine it is on (3D, video decode, video encode, copy, compute) and the card memory it holds; the
  driver's own load figure is shown as a separate count. Memory says what is in use, what is only cached
  and what is free. See [docs/why-panels.md](docs/why-panels.md).
- **Busy with nothing demanding running.** Three new findings name who is using the graphics card, the
  processor or memory when no game is detected, each with a step-by-step fix you perform yourself. Use by
  the window in front is not counted, unless that window is PcTuner's own, and then the finding says how
  much PcTuner's own share is. Levels are in `rules.json`.
- **PcTuner's own window is a suggestion only when its share is notable** (5% of the card or more, which
  the default pace does not reach). It then points at the setting: Customize, MOVEMENT, "How smoothly".
- **The words are data.** The "why" lines and suggestions live in `why-catalog.json`; a test refuses
  judging words and advice to end processes or edit the registry. A program that is not on the list gets a
  plain line that says so.
- **Checked.** On the development PC, per-program graphics shares matched Windows' counters read
  separately over the same 30 seconds to within 0.2 of a point for the four busiest programs. The time to
  take one sample did not measurably change: four alternating runs of `--dump 30` gave medians of 14.2 to
  15.0 ms before and 13.1 to 16.3 ms after (the runs differ more among themselves than the two builds do),
  with the collector's processor use at about 0.19% and 0.20%; a sample is about 1.5 KB larger. Only
  checked on one PC with an NVIDIA card; the "why" lines are a catalog, not a diagnosis.
- `--demo-idle` plays a quiet desktop with a busy graphics card, for trying the new panels.

### 21 December 2026: sound and device watch, guided fixes

- **Sound and device watch.** The collector flags signs that a sound device has dropped or stopped taking
  audio: the default output or microphone going away while in use, a device that keeps dropping out, an
  audio service that is not running, the audio engine restarting mid-playback, and a device that is still
  listed but no longer plays (checked with a short silent test stream, only after sound went exactly
  silent). USB devices that keep reconnecting are noted. A journal (`devices.json`) keeps what happened
  for 30 days, without device names. It has not yet caught a real failure on the development PC. See
  [docs/device-watch.md](docs/device-watch.md).
- **Guided fixes.** Six step-by-step fixes you perform yourself; PcTuner only opens the right Windows page
  and checks again afterwards, and remembers which step helped (`guided-fixes.json`). The fixes are data,
  so adding one needs no code. See [docs/guided-fixes.md](docs/guided-fixes.md).
- **Review of both.** The watch no longer depends on Windows reporting a device leaving (it asks directly
  when the default device changes); a stall that can no longer be tested ends and says so; a sign that the
  audio service did not answer can no longer stay up for good; moving to a remote screen is not counted;
  a check says "cannot tell" when no readings are arriving; pages are opened by full path.
- The log scrubber no longer rewrites its own `%USERPROFILE%` marker on an account called `User`,
  `Profile` or `File`. The demo's drive map uses made-up game names.

### 20 December 2026: getting ready to be public

- The README became a short front page; the detail moved into `docs/`.
- Licence, contribution guide, code of conduct, security policy, issue forms and a build-and-test workflow.
- The tree was checked for private details; a helper script for one PC moved out of the repository.

### 15 to 16 December 2026: spikes, storage and leftovers

- **Spikes.** The collector notices when the processor, one logical processor or an NVIDIA graphics card
  rises well above its usual level, and lists the programs whose use rose with it. Shown in History, on the
  day chart and in the Cockpit's inspector; kept for a week.
- **Storage page.** A map of each fixed drive, made only when asked by a separate low-priority process, drawn
  as nested blocks by folder or by age. "Writing now" shows files changed in the last five minutes from the
  drive's change journal, beside the programs writing most.
- **Leftovers.** Lists what programs no longer installed left behind, with the evidence for each item. One
  item at a time, two presses, to the Recycle Bin; a start-up entry can be put back. A file or folder picked
  on the drive map can be moved the same way. Games from the Store or Xbox app, virtual machines and system
  folders are refused on every drive.
- A program's own folders are never offered, and everything is read again just before the second press.

### 15 December 2026: the Cockpit, Explore, Watch and Hold

- **Cockpit.** The opening view became the PC as an exploded technical drawing with every side drawn: the
  processor and memory slots the PC really has, a model for every graphics card in the list, air and liquid
  coolers, four themes and a program icon. It went from 13 to 72 frames a second along the way.
- **Every figure is recorded**, a point a second for the recent past and a point a minute for a week.
  **Explore** searches them and compares up to eight on one chart.
- **Timed watches** measure one program for 5 minutes to 4 hours and write a report. **Alerts** turn any
  figure crossing a value into a finding.
- **Hold** pauses every process of a program and takes its memory out of RAM until released.
- The dashboard can now ask the collector for things over a two-way pipe, with limits on size, rate and
  shape, and a check of who is on the other end.
- The window has its own title bar. Ctrl+K searches every figure, program and page.

### 14 December 2026: frame timing, the record, history and the Setup view

- **Frame timing** for the app in focus, from the events Windows' own graphics libraries write: frame rate,
  1% low, percentiles and hitches.
- **Setup audit**: Game Mode, recording, graphics scheduling, memory integrity, power plan, driver, memory
  speed, page file, drive health and what starts with Windows, read every ten minutes.
- **The change mechanism**: a change is previewed, logged with the value before, written, read back, and can
  be undone. Two changes exist; neither has been applied to a real PC.
- **The record** of what each program has been caught doing, a day of **history** with play sessions, and
  files that are written safely (new file, flush, swap, checksum, backup).
- More faults put into words in Health: hardware errors by component, devices that fail to start, firmware
  limiting the processor, Defender detections.
- First 3D views, and the History, Record and Setup pages.

### 1 December 2026: Memory and Health

- **Memory view**: where the commit has gone, by program, with each program's processes and what they are for.
- **Health view**: a notebook of faults from Windows' logs, services, devices, programs that keep restarting
  (with the cause worked out from their files), and slow leaks.
- The collector stops by itself when the dashboard that started it is gone.

### 21 to 22 November 2026: the first build

- The collector and the live dashboard: processor, NVIDIA graphics card, memory, disks and processes, once a
  second, without administrator rights.
- Workload detection, the rule engine and the findings panel; long-term checks that watch every process over
  minutes (constant writing, background load, memory that keeps growing, unusual numbers of handles).
- The motion design, from published research, and the research reports behind the feature list.
- `publish.ps1` builds the standalone program.
