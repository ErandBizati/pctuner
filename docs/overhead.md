# Overhead

What PcTuner itself costs, measured. The dashboard's footer shows it live: the collector's processor share,
memory and time per sample, and the window's own share of the processor and the graphics card (read by the
collector with the same Windows counters it uses for every other process, and steadied over five seconds
like the figures in the "what is using it" panels, so it is the same number as PcTuner's row there; left
out in the demo).

[Back to the documentation index](README.md) · [Project README](../README.md)

## The Cockpit by pace

Measured 24 December 2026 on the development PC: Ryzen 7 3700X (16 threads), RTX 2070 SUPER, four 1920 x 1080
monitors at 144, 75, 60 and 60 Hz, Windows 11. GPU is the sum of the process's 3D engines in Windows'
`GPU Engine` counters, read once a second for 12 to 20 seconds per row, which is the figure Task Manager shows.
CPU is the process's share of all 16 threads. Demo data unless a row says live. One run per row, on a desktop
in use (the owner's own PcTuner, an animated wallpaper and other apps were running throughout), so small
differences mean little.

**What was wrong.** The report was Task Manager showing PcTuner at 20% GPU on an idle desktop. That window
was maximized on the 75 Hz monitor, with "Fans and wires move" set to Always, and another window had the
focus. Three things multiplied:

1. Every picture of the exploded drawing costs the same, whatever changed in it: 0.12 to 0.2% of the 3D
   engine and about 0.03% of the processor. It did not get cheaper with a smaller window (1180 x 700: 7.6%,
   1600 x 900: 8.7%, 1920 x 1040: 9.4%, all at about 64 pictures a second), without the grid (8.6%), without
   the text (7.9%), without the programs (8.3%), without anti-aliasing (7.8%) or without the viewport's clip
   (8.4%). It is the 3D pass itself, 239 models, drawn afresh.
2. It was drawn 64 to 72 times a second whenever it moved, in the background as well, and exactly as often
   when another window covered it completely (8.5% covered, 8.5% visible).
3. WPF draws a window once for every monitor its rectangle touches, and a maximized window is larger than its
   monitor by its resize border, 8 pixels on every side. On a desk with several monitors that touches the
   neighbours: the same 1600 x 900 window cost 8.7% inside one monitor and 17.6% across two; placed as a
   maximized window is, it cost 19.5% on the 75 Hz monitor (touching two) and 35.9% on the main one
   (touching all four).

**What changed.** The drawing has a pace (Calm by default: 16 pictures a second, 8 in the background; see
[motion.md](motion.md#the-cockpits-pace)); nothing is drawn while nobody can see the window; and a maximized
PcTuner stops one row of pixels short of the taskbar, which keeps it on one monitor (exactly the working
area does not: Windows adds the border back).

| Cockpit | Before: GPU | CPU | pictures/s | After: GPU | CPU | pictures/s |
|---|---|---|---|---|---|---|
| The reported case: maximized on the 75 Hz monitor, fans Always, another window focused | 19.5% | 4.8% | 69 | 1.9% | 1.3% | 8 |
| The same on live data | not measured | | | 1.6% | 1.2% | 8 |
| The same at the Full pace | | | | 5.2% | 1.8% | 32 |
| The same at Still | | | | 0.3% | 1.1% | one per reading |
| Default settings, focused, maximized on the 144 Hz monitor | 35.8% | 5.9% | 70 | 3.2% | 1.4% | 16 |
| The same at the Full pace | 35.8% | 5.9% | 70 | 7.4% | 2.9% | 59 |
| Default settings, focused, 1600 x 900 inside one monitor | 8.7% | 3.7% | 64 | 3.1% | 1.2% | 16 |
| Default settings, another window focused (one picture per reading) | 0.2% | 0.5% | one per reading | 0.3% | 0.7% | one per reading |
| Fans Always, 1600 x 900 across two monitors, another window focused | 17.6% | 4.6% | 66 | 2.9% | 1.3% | 8 |
| Fans Always, completely covered by another window | 8.5% | 2.9% | 64 | 0.0% | 0.04% | 0 |
| Covered, as it is now: one reading in five is still shown (see below) | | | | 0.05% | not measured | one per five readings |
| Minimised | 0.0% | 0.05% | 0 | 0.0% | 0.04% | 0 |

The other pages (Details, Explore, Watch, Memory, Storage, Health, History, Record, Setup) with another
window focused: 0.04 to 0.09% GPU and 0.7 to 1.3% CPU each, no pictures of the drawing. With animations set
to Always the same pages measured 2.1 to 2.4% GPU and 1.1 to 1.4% CPU
before the change, and Details 2.3% and 1.1% after: those pages were not touched, and capping their
animations at 60 or 30 frames a second made no difference (2.2% and 2.0%).

What these numbers do and do not say:

- **The "before" figures for the focused rows were measured with fans Always**, which ran the same loop as a
  focused window did. A run meant to measure the old default while focused lost the focus as measuring
  began and is not used. "Before" rows of the reported case used a window placed where a maximized one
  stands, and the look of the reported case (liquid cooler, three-fan card); the "after" default rows use
  the default look. A picture costs the same either way, to within what one run can show.
- **Covered was measured under one plain opaque window.** Which windows count as covering is in
  [motion.md](motion.md#motion); behind a see-through one, or a WinUI app's, PcTuner goes on drawing.
- **A covered window is no longer quite free.** Covered cannot be proved from outside, so one reading in
  five is shown all the same, and a stale picture is at most five seconds old. Measured afterwards on live
  data under one opaque window: 0.00% between those pictures and 0.17 to 0.28% in the second that has one,
  0.05% on average over 21 seconds. Minimised, another desktop, display off and locked still draw nothing.
- **Measured again after the two changes were put together** (live data, 1600 x 900 inside one 60 Hz
  monitor, default look, 20 seconds each, the owner's own PcTuner and an animated wallpaper running): 2.8%
  focused at Calm, with the footer reading 2.7 to 2.9% at the same moments; 0.2% with another window focused
  (one picture per reading); 1.3% with fans Always and another window focused (8 pictures a second). At the
  Still pace: 0.2% with another window focused and 1.1% focused (12 to 15 seconds each), both one picture
  per reading; the difference was not taken apart, and the panels' own movement, which plays only in the
  focused window, is the likely part. The
  processor figures of that run are not used: reading the footer from outside every second cost the
  window processor time of its own.
- **Maximizing one row short was tried on four monitors of the same size and scale.** Monitors of mixed
  sizes or scaling were not available. Where it does not hold, the window touches its neighbours again and
  costs as before; the layout follows the real overhang either way. On a monitor larger than the primary
  one it is not attempted: Windows reads the size an app asks for against the primary monitor and adds the
  difference, so a size one row short could not be asked for there, and Windows' own maximized size is
  kept. That is reasoned from Windows' documented rule and tested as a rule, not tried on such a desk.
  Twenty rounds of maximize and restore on each of two monitors left the restored window exactly where it
  was, and the maximized one inside its monitor (1920 x 1031 on a 1920 x 1032 working area).
- **The floor.** With the defaults and the Cockpit in the focused window the cost is about 3% of the graphics
  card, at or just over the 3% aimed for; it is under 2% in the background with fans Always, 0.3% in the
  background with the defaults, 0.05% when the window seems covered, and nothing when it is minimised. Going lower while fans still turn
  means fewer pictures or a cheaper picture. Fewer was not tried below 8. Cheaper would need the drawing
  split so that what stands still is not drawn again, which WPF's 3D does not offer short of drawing it by
  other means.
- **A window that really lies across two monitors still costs twice.** Only the maximized overhang was removed.
- **The processor budget is still exceeded with the Cockpit open**: 1.2 to 1.4% for the window alone at Calm
  against a budget of 1% for window and collector together. Showing one reading costs about 0.7% by itself
  (the pages measured the same with nothing moving). That was so before and was not worked on here.
- **The desktop compositor's share could not be told apart.** `dwm.exe` read 15 to 20% in every run, with the
  test window open, covered, minimised or not there at all (19.2%), so nothing is claimed about it.
- **Percentages are of the card as it was running**, on an idle desktop. They were not converted to time and
  not repeated under a game.
- Not checked: a display that is switched off, a locked session, another virtual desktop, battery power and
  a remote session. The rules for them are tested (`FramePacingTests`); the Windows notices that feed them
  were not exercised. Covered and minimised were measured, above.

To measure it again: `--cost-log <file>` writes how many pictures were made each second without changing
anything else about the run, `--at x,y` puts the window on a chosen monitor, and `--look pace=full,spin=always`
sets the choices for one run (see the top of `MainWindow.Diagnostics.cs`).

## Overhead budget

The tables from here on were measured before the Cockpit had a pace, when it drew 72 pictures a second on a
144 Hz display whenever it moved. They are kept as the record of what was measured then.

Target: under 1% of total CPU for collector and dashboard together. Measured over 60 s on a Ryzen 7 3700X
(16 threads) with a 144 Hz display, while a game held the system at 80-90% CPU and the GPU at about 95%:

| Process | CPU (share of all threads) | GPU (busiest engine) | Working set |
|---|---|---|---|
| Collector | 0.26% | – | 76 MB |
| Dashboard, motion off | 0.28% | 0.5% | 138 MB |
| Dashboard, motion on at 60 fps | 0.87% | about 14% | 144 MB |
| Dashboard, motion on at 144 fps | 1.16% | about 11% | 140 MB |

The table above is the first-pass scene. The exploded drawing, measured for 14 seconds in each style on demo
data, maximized on a 1920 x 1080, 144 Hz display, animations always on and the window in the background
(Ryzen 7 3700X, RTX 2070 SUPER), beside whatever else the PC was doing:

| Style | CPU (share of all threads) | GPU (3D engine) |
|---|---|---|
| Research, the default | 2.1% | 4.6% |
| Depth | 3.1% | 8.8% |
| Showcase | 2.6% | 8.7% |
| Still | 0.7% | 0.8% |

The drawing itself runs at 72 frames a second there (median; 95th percentile 20.8 ms between frames), the same
on demo data and on this PC's own. It draws every second frame of a 144 Hz display on purpose. Its cost beside
a running game is not measured. The collector with the recorder, watches and holds attached showed
0.19% CPU, 116 MB and 26 ms a sample in one short run on an idle desktop (its own readout, not an outside measurement).

**With motion on, the total is over budget**, and the dashboard takes GPU time from the game. That is why the
default only animates while the dashboard is the focused window. Measured in that default with the window
unfocused, the dashboard used 0.16% CPU and 0.1% of a GPU engine, and the collector 0.14%; no game was
running for that measurement (system CPU 18%), so it is not directly comparable with the table. The 60 fps
row used a development flag; there is no setting for it.

Switching focus away and back while the app is running has not been exercised: each check started focused
or unfocused and stayed that way.

The table above was measured with the first motion style (Instrument), whose heartbeat ring animated for 700 ms
of every second. It has not been repeated under a game with the current default.

By style, measured the same way with motion always on and no game running (system CPU 23-36%):

| Style | CPU | GPU (busiest engine) |
|---|---|---|
| Research, the default | 0.52% | 1.6% |
| Still | 0.22% | 0.5% |
| Instrument (dropped) | 1.07% | 4.2% |
| Spring (dropped) | 1.00% | 4.5% |

The Cockpit as it is now, maximized at 1920 x 1048 on the demo data, one 14-second run each (the same PC):

| Research style, Cockpit | CPU | GPU (3D engine) |
|---|---|---|
| Fans and wires always moving | 3.8% | 9.7% |
| Fans and wires moving with each reading | 2.1% | 5.1% |

That is the price of fans that turn, paid by default only while the window is in front. The window itself ran at a median of 144 fps,
with 1 frame in 20 taking longer than 21 ms.

With the first 3D views (since replaced), one 15-second run each on the demo data (a scripted game at 97% CPU), motion always on,
window in the background, same PC. These are CPU only; GPU was not measured, and the demo redraws more than
a quiet desktop does, so read them against each other, not against the table above:

| View and style | CPU (share of all threads) |
|---|---|
| Overview, Research | 1.3% |
| Live 3D, Research | 1.5% |
| Live 3D, Depth | 1.4% |
| Live 3D, Showcase | 3.5% |
| Live 3D, Showcase, default "only while focused", unfocused | 0.4% |
| Live 3D, Still | 0.9% |
| Record, Showcase | 3.0% |
| History, Depth | 1.0% |

Showcase's constant movement roughly doubles the cost and is over budget whenever it is allowed to run; it
stops when the window is unfocused (in the default setting) or minimised. The collector with everything new
switched on (frame capture idle, counters, record, history, the ten-minute audit) measured 0.11% over 30
seconds on an idle desktop with no dashboard attached, and about 100 MB working set against 76 MB before.
The cost of frame capture while a game presents has not been measured in a game: on a 144 fps browser view
it was under 0.5% of one thread on the consumer side.

**The sound and device watch**, measured with `PcTuner.Service.exe --dump 60`, three runs each with the
watch on and off, interleaved, on a desktop in ordinary use with nothing playing: the collector's CPU rose
from 0.24% to 0.25% of all threads (means of 0.244, 0.238, 0.230 % off and 0.255, 0.253, 0.244 % on), its
working set from 94-95 MB to 100-101 MB, and the median sample took 18.8 to 20.2 ms off and 20.3 to 20.5 ms
on. The Windows audio engine (`audiodg`) used the same processor time either way: 2.13, 2.42 and 2.47 s per
63-second run with the watch off, 2.16, 2.59 and 2.19 s with it on. Not measured with sound playing. See
[device-watch.md](device-watch.md#cost).

Research costs about half of what Instrument did, and Still under half of Research. The likely reasons are
the shorter heartbeat (250 ms in Research, 100 ms in Still, against 700 ms) and numbers that do not count,
but the parts were not measured separately. Before its heartbeat was shortened from 400 ms, Still measured
0.46% and 2.5%. Each figure is one 60-second run, so small differences mean little.
