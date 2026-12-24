# Motion in the app

When the dashboard animates, the motion styles, and how to check motion without watching it. The design reference with sources is [design/motion.md](design/motion.md).

[Back to the documentation index](README.md) · [Project README](../README.md)

## Motion

The rules are in `src/PcTuner.App/Motion.cs`: everything that changes moves together, briefly, then rests;
nothing is continuous except the fans and wires of the Cockpit, which Customize can slow or stop (see [The Cockpit's pace](#the-cockpits-pace)); and every transition starts from what is on screen. With the default style an ordinary
sample's motion is over in about a quarter of a second, the heartbeat ring included. A finding entering takes
about half a second (the others make room, then it fades in), and so does the all-clear tick. Contact sheets
of the main transitions are in `docs/motion/`.

When animations play is a setting (the gear at the top right), saved in `%LOCALAPPDATA%\PcTuner\settings.json`:

- **Only while this window is focused** (default). In the background, changes snap into place.
- **Always.** For a second monitor you watch while playing; see the cost below.
- **Off.**

Whatever is chosen, animations are off when Windows' animation effects are off, on battery power and in a
remote session. And while nobody can see the window nothing is drawn at all, not even one picture per
reading: when it is minimised, on another virtual desktop, when the display is off or the session locked.
Readings are still taken and the history lines stay complete; the newest reading is shown the moment the
window can be seen again (within a second). The window looks for itself once with every reading, and every
two seconds while it is hidden (`MainWindow.Presence.cs`; the rule is `Presence` in `FramePacing.cs`).

A window completely covered by other windows is treated nearly the same: nothing moves, and one reading in
five is shown. Covered is worked out from the outlines and styles of the windows above, and a window can
be see-through without saying so, so it is never taken as proof: if PcTuner is wrong about it, the picture
is at most five seconds old. Only windows known to be opaque count as covering it: ordinary ones, and the
frames of Chrome, Edge and apps built with Electron. A see-through or click-through window hides nothing,
and neither does one that another kind of app composes itself (Windows Terminal and other WinUI apps, for
example), because nothing says whether it is see-through; the dashboard goes on drawing behind those.

Two more things keep a window someone is looking at from standing still. The pointer or the keyboard used
inside the window means it is seen, whatever Windows or the outlines said, and a "display off" or "locked"
that was never taken back is forgotten at that moment. And in a remote session the display that is off is
the one on the desk, not the one being looked at, so it is not counted.

## The Cockpit's pace

The exploded drawing is the one thing that moves continuously, and every picture of it costs the same
whatever changed in it. So what the Cockpit costs is how many pictures are made in a second, and that is one
rule in one place (`FramePacing.cs`), set in Customize under MOVEMENT, "How smoothly":

| Pace | In the focused window | In the background | While you turn or zoom it |
|---|---|---|---|
| Calm (default) | 16 pictures a second | 8 | as fast as the display |
| Full | as fast as the display (60; about 60 measured on a 144 Hz display too) | 32 | as fast as the display |
| Still | one finished picture per reading | the same | as fast as the display |

"In the background" applies only when something is allowed to move there: "Fans and wires move" set to
Always, or animations set to Always. With the defaults an unfocused Cockpit is one finished picture per
reading. A reading settling (bars, tiles, colours on their way) takes the same pace for under half a
second. Pulling the machine apart and a change of view count as turning it: they are smooth at every pace,
for as long as they last. So is the opening, which Still leaves out.

At a calm pace a frame is four to nine times as long, and a busy fan would pass the place of the next blade
between two pictures and seem to stand still or run backwards. So a fan's step, and the step of the marks on
a wire, is held under half the way to the next one (`FramePacing.Step`): at Calm a fan at full load turns
slower than it does at Full, and none ever turns the wrong way.

The low paces run on a timer, so the app is woken only for the pictures it makes; Windows' timer ticks every
15.6 ms, which is why they are 16, 8 and 32 and not 20, 10 and 30. The measured cost of each is in
[overhead.md](overhead.md#the-cockpit-by-pace).

**Not judged by eye.** The paces were chosen from measurements and checked for frames per second, not
watched by a person: whether 16 pictures a second is calm or merely choppy is for whoever looks at it to say.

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
