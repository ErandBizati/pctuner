# Overhead

What PcTuner itself costs, measured. The dashboard's footer shows the collector's cost live.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Overhead budget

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
