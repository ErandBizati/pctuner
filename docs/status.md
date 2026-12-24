# Status: what is built, and how far each part has been proven

Every part of PcTuner is listed here with what it does and how it has been checked: by unit tests, on demo data, or on a real PC. "The development PC" is the one desktop it was written on; nothing has run on any other.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Status

**Phase 1 (monitor): built.** Samples once a second, without elevation and without a kernel driver:

- CPU: total, per logical processor, effective clock
- GPU (NVIDIA): load, VRAM, temperature, power, clock, fan, encoder and decoder load, throttle reasons
- Memory: in use, commit against its limit, hard faults
- Disks: share of time busy, throughput (queue length is collected but not used; it does not compare across drive types)
- Processes: CPU, memory, hard faults, GPU load and VRAM per process

**Phase 2 (diagnose): built, lightly proven.**

- Workload detection, the rule engine with 32 rules (27 that read the measurements, and the five sound and device findings; one of the 27, threads queuing for the processor, cannot
  fire yet: its counter costs about 5 ms a sample and is left off), the findings panel, and long-term checks that watch
  every process over minutes (see [Long-term checks](how-it-works.md#long-term-checks)).
- **Frame timing**, from the Present events Windows' own graphics libraries write (the same source Intel
  PresentMon reads): frame rate, 1% low, median, 95th and 99th percentile frame time and a count of hitches,
  for the app in focus. No download and no elevation, but Windows only lets administrators and members of
  Performance Log Users start the trace; without that the app says so and carries on. With frame figures the
  "CPU-limited" and "GPU-limited" findings quote the measurement; without them they are still inferred from
  load, and say so. **Not yet run against a game**: on the development PC it measured a 144 fps browser view
  and a 20 fps wallpaper correctly, and nothing else. It is on by default although its cost while a game presents has not been measured in a
  game, which the project's own research asks for first; `"frameCapture": false` in `rules.json` switches it
  off. Vulkan and OpenGL games write no such events. Generated
  frames are not told apart from rendered ones.
- **System counters**: time spent in drivers (DPC and interrupt), Windows' processor performance limit,
  context switches, and the busiest network adapter.
- **Setup audit** (the Setup view): Game Mode, Game Bar recording, GPU scheduling, memory integrity, power
  plan, graphics driver and its date, memory modules and speed, page file, each drive (NVMe wear, spare,
  temperature and hours from the drive's own log), each volume, and what starts with Windows. Read every ten
  minutes, unelevated, nothing written. Run on the development PC and compared with independent reads there
  (see `research_notes/.../machine_checks_dev_pc.md` for the earlier pass); SATA health needs an
  administrator and is reported as not readable.
- **More faults in the Health view**: corrected and uncorrected hardware errors (WHEA) by component with a
  rate, firmware limiting the processor, devices that fail to start or keep reconnecting, and Defender
  detections. Only "a device had a problem starting" has fired on real data; the rest are unit-tested.
- **Memory between runs**: a record of what each program has been caught doing, a day of history and the
  play sessions. See [What is kept](what-is-kept.md).
- **Spikes**: when the processor, one logical processor or the graphics card rises well above its usual
  level, which programs' use rose with it. Kept for a week; shown in the History view and in the Cockpit's
  inspector. See [Spikes](spikes.md#spikes).
- **Storage page**: a map of each fixed drive, made only when asked (the scan runs as its own low-priority
  process, about 1.4 s for W: here and about a minute for C:), drawn as nested blocks you can open folder by
  folder, with the largest items and a details panel; and, while that section is on screen, the files changed in
  the last five minutes from each NTFS drive's change journal beside the programs writing most. See
  [Drive map and live writes](storage.md#drive-map-and-live-writes). Run on the development PC for W: and for live
  changes on C:, P: and W:; C: and P: were not scanned from the page. A file or folder picked on the map can be
  moved to the Recycle Bin in two presses, through the same engine with its own rules (see [Leftovers](storage.md#leftovers)); that
  has run in the demo and in tests on pretend sources, not on a real file from the page.
- **Leftovers** (the third section of the Storage page): what programs no longer installed left behind, in
  groups, each item with its facts and evidence; one item at a time, two presses, only to the Recycle Bin.
  Looked at on the development PC (238 items) with the first press only; nothing was removed.
- **Sound and device watch**: the collector flags signs that a sound device has dropped or stopped taking
  audio (the default output or microphone going away while in use, a device that keeps dropping out, an
  audio service not running, the audio engine restarting mid-playback, a device still listed that no longer
  plays), notes USB devices that keep reconnecting, and keeps a journal without device names. It **has not
  yet caught a real failure on the development PC**: it ran there without a false finding, every rule is
  tested on fakes, and neither a lost device nor a stalled one has happened while it watched. Windows'
  device-change reports have never been seen arriving, so the watch polls and does not depend on them. See
  [device-watch.md](device-watch.md).
- **What is using it, and why**: clicking the processor, the graphics card or the memory in the Cockpit
  lists the programs using it (grouped, with the graphics engine each is on), a line on why taken from a
  small catalog, and suggestions tied to what was measured. Three findings say when the graphics card, the
  processor or memory is busy with no game running, and name who is using it. Per-program graphics shares
  were compared on the development PC with Windows' own counters read separately over the same 30 seconds
  and agreed to within 0.2 of a point for the four busiest programs; the graphics finding has fired there
  on a quiet desktop. Not checked: an AMD or Intel card, two graphics cards, a game, and the processor and
  memory findings on real data. The "why" lines are a catalog, not a diagnosis. See
  [why-panels.md](why-panels.md).
- **Guided fixes**: nine step-by-step fixes you perform yourself; PcTuner only opens the right Windows page
  and checks again afterwards, says "fixed", "still happening" or "cannot tell yet", and remembers which
  step helped. Tried in the demo and in tests; the sound fix has not been walked through during a real
  sound failure, and its check has not been run against a broken device. See
  [guided-fixes.md](guided-fixes.md).

**Phase 3 (act): mechanism built, never used on a real PC.** The Setup view lists what PcTuner could change,
what it only advises, and what it will not do, each with the research's reason. Two changes can be made
(turn Game Mode back on when it was switched off; leave the Power saver plan), both per-user or
documented-default restores. A change takes two presses: the first runs it dry and shows exactly what would
be written; the second saves the before-values to a log, writes, reads back, and rolls back on any surprise.
Undo puts a value back only if it is still what PcTuner wrote. Exercised end to end against a pretend PC
(preview, change, preview undo, undo) and by 87 unit tests, including a crash between the log and the write.
**Neither change applied to the development PC, so no real registry write or plan switch has ever run.**
Per-app profiles are not built.

**Second pass (cockpit, explore, watch, hold): built, lightly proven.**

- **Cockpit**: the opening view is the PC as an exploded technical drawing: motherboard, processor, cooler,
  graphics card, memory sticks, drives and network plug, pulled apart along their centre lines. It draws what
  is fitted: the processor with its own package, socket and dies, the memory slots there are with a stick in those
  that are filled (see [Processor and memory](views.md#processor-and-memory)), each drive as a hard disk, SSD or M.2 when
  Windows says which, and the graphics card Windows reports as its own model (see [Graphics cards](views.md#graphics-cards)). It has a back, a top and an underside: drag it round, or use the views at
  the right edge.
  Everything that moves or is coloured is a reading: a tile per thread on the chip (height and colour), the
  memory chips of the card and the sticks light up as they fill, the card's fins take the colour of its
  temperature, a scale beside each drive is how busy it is, marks run along the network cable.
  Programs are blocks on a rail, as tall as their memory, each wired to the part it uses most; a held one is
  lifted off its socket. A part a warning is about is outlined in amber, or red when critical.
  A program counts all its processes, not only the busiest.
  The fans turn while the window is in front (or always, or only with each reading: see
  [Customize](views.md#customize)). Two things to know: the graphics card's fans turn by the speed its driver reports and stand still when it
  reports none, but the *processor cooler's* fan turns by processor load, because its real speed cannot be read
  without a kernel driver. Apart from the socket and the memory slots the board is a standard one, not a model of yours.
  Everything can be clicked for its numbers, a five-minute chart and its actions. "Put together" slides the
  parts home. Drag to turn, wheel to zoom, right-click to go home. Ctrl+K searches every figure, program and page.
- **The window has its own title bar** in the app's style. Dragging, double-click, the system menu, resizing at
  the edges and Windows 11's snap layouts are still Windows' own.
- **Every figure is recorded**: about 50 system figures (more with more cores, cards and disks) plus four
  per tracked program, a point a second for the recent past and a point a minute for seven days, in
  `metrics\<day>.pcm`. The Explore page searches them, charts up to eight together over 5 minutes to 7 days,
  gives lowest, average, highest and now, and for two figures says how closely they moved together.
  A program is only recorded while it is among the heaviest, watched, alerted on or charted (24 at once).
- **Timed watches**: pick a program and 5 minutes to 4 hours. PcTuner measures it for that long, even with
  the window closed, and writes a report: averages, peaks, memory growth, disk writes, time in focus.
- **Alerts**: any figure above or below a value for a number of seconds becomes a finding while it holds.
- **Hold**: stops every process of a program exactly where it is (suspend, not end) and takes its memory out
  of RAM. Release and it carries on: same windows, same tabs. It is released by you, when its time is up,
  when the collector closes normally, or the next time the collector starts after a crash or a kill (that last
  path rests on unit tests and an early prototype; it was not run through the finished collector).
  **What it gives back, measured:** on a 1.5 GB test program about 1.4 GB of RAM came back when the memory
  was ordinary data and only 50 to 150 MB when it was random data, because Windows compresses the pages in
  RAM instead of writing them out. **Page-file commit never moved**: only the program itself can give that
  up (for a browser, its own Memory Saver or tab discarding). A held program does not answer the network, so
  calls, downloads and logged-in sessions inside it can time out.
  Refused outright: Windows and desktop processes, security software, known anti-cheat services, the app in
  focus as the primary workload, PcTuner itself, and anything PcTuner cannot open (elevated programs).
  **Proven only on test programs**: a two-process test program was held, checked frozen, released and seen
  running again through the real collector. Never run on a browser, a game or under real memory pressure.
- **The dashboard can now ask the collector for things** over the same pipe. See `docs/security.md` for what
  guards it. PcTuner still never ends a process and never changes another program's files or settings.

Also not built: CPU temperature (needs a kernel sensor driver; the app must keep working without one) and AMD
or Intel GPU sensors. Per-process GPU figures come from Windows' own counters and should work for any vendor,
but have only been run on NVIDIA. Nothing has run on any PC other than the development one.

## Checked on the development PC

The research left a list of things only a real machine could settle. Those that are plain reads were run
unelevated on the development PC on 2026-11-21; results are in
`research_notes/PcTuner feature gaps and optimization/machine_checks_dev_pc.md`. In short:

- **Readable without elevation:** memory-integrity state, GPU driver version, NVMe health (wear, spare,
  temperature), drive bus type, the graphics kernel's temperature, fan and power figures, CPU core and cache
  layout, and the System, Defender, WMI-Activity, Windows Update and device-configuration logs.
- **Readable but not trustworthy yet:** the PCIe link speed. Windows reported the graphics card's link at its
  slowest speed while NVIDIA's own tool, read at the same moment, reported full speed. Which is right has not
  been established; it needs reading again while a game runs.
- **Not readable:** the Storport and Diagnostics-Performance logs.
- **Caveat:** the development account is an administrator running unelevated and is in the Performance Log
  Users group. A plain standard account has not been tested.
- **Not run:** anything that writes a setting, needs a download or a restart, or needs hardware this PC lacks
  (a laptop, a handheld, more than 64 logical processors).
