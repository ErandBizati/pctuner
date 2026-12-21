# Motion in the app

When the dashboard animates, the motion styles, and how to check motion without watching it. The design reference with sources is [design/motion.md](design/motion.md).

[Back to the documentation index](README.md) · [Project README](../README.md)

## Motion

The rules are in `src/PcTuner.App/Motion.cs`: everything that changes moves together, briefly, then rests;
nothing is continuous except the fans and wires of the Cockpit, which Customize can stop; and every transition starts from what is on screen. With the default style an ordinary
sample's motion is over in about a quarter of a second, the heartbeat ring included. A finding entering takes
about half a second (the others make room, then it fades in), and so does the all-clear tick. Contact sheets
of the main transitions are in `docs/motion/`.

When animations play is a setting (the gear at the top right), saved in `%LOCALAPPDATA%\PcTuner\settings.json`:

- **Only while this window is focused** (default). In the background, changes snap into place.
- **Always.** For a second monitor you watch while playing; see the cost below.
- **Off.**

Whatever is chosen, animations are off when Windows' animation effects are off or the window is minimised.

**Motion style** is also in settings. Six drafts were built and compared; two remain, and two were added
with the 3D views:

| Style | Idea | Values from |
|---|---|---|
| Research (default) | Numbers change at once, meters glide on a no-bounce spring, rows ease in and out of their places, 167/250 ms | The research report's recommended spec |
| Depth | Research, plus changes of view that turn the old view away in 3D, and 3D scenes that settle into place on a slower spring | Judgement; no published spec covers 3D in a monitoring tool |
| Showcase | Depth, plus a slow constant sway of the 3D scenes | Judgement. It breaks the "nothing continuous" rule on purpose and costs the most (see [Overhead](overhead.md)) |
| Still | No sliding or counting, only short fades | Reduced-motion guidance |

The 3D views draw in every style; the style only decides whether they move. In Still the Cockpit is one finished
picture per sample. A contact sheet of the 3D change
of view is `docs/motion/view-turn.png`.

The four that were dropped (Instrument, Windows, Spring, Lively) are recorded value by value in
`docs/design/motion.md`, with a contact sheet of each in `docs/motion/styles/`, so any of them can be rebuilt.
A saved setting that names one of them falls back to Research.

What the default does beyond its timings:

- **Process bars keep a steady scale.** A full bar means 2, 5, 10, 25, 50 or 100% of the CPU. The scale rises
  at once when a bar would not fit and falls only after a smaller one has been enough for 30 seconds, so a
  bar moves when its own process changes, not when the busiest one does. The price is that most bars are
  short: most processes use under 1%.
- **Colour changes are quick.** A finding changing severity and a button under the pointer both blend over the
  shortest step (167 ms).
- **A new finding waits for room.** The cards below finish moving out of the way before it fades in.

Numbers and meters never overshoot. Meters and fades run on a per-frame spring (`Springs.cs`) that solves the
spring equation exactly for the time elapsed, stops when what is left of the move is too small to see, and
then stops asking for frames. The design reference behind all of this, with sources, is
`docs/design/motion.md`; the full research report is in `reports/`.

To check motion without watching it:

```powershell
dotnet run -c Release --project src/PcTuner.App -- --demo --burst out 11 8 30 1018,66,392,560
```

saves 8 frames, 30 ms apart, starting when sample 11 lands, cropped to the findings column, plus a contact
sheet. The other development flags are listed at the top of `MainWindow.Diagnostics.cs`.
