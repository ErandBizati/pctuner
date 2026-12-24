# What is using it, and why

Click the processor, the graphics card or the memory in the Cockpit and the panel under the findings fills
with four things: the headline figure, **what is using it**, **why**, and **what you can do**. The chart
and the recent spikes that were there before follow underneath.

[Back to the documentation index](README.md) · [Project README](../README.md)

![The graphics card's panel on a quiet desktop (demo data)](why-gpu.png)

The pictures on this page are demo data (`--demo --demo-idle`): a quiet desktop where an animated wallpaper
and the desktop compositor keep the graphics card busy, with PcTuner's own window, at its default pace, a
small third.

## What each part shows

### Graphics card

- **Headline:** how much of the card's busiest engine Windows counts in use, and which engine that is.
- **What is using it:** programs ranked by their share, all processes of a program added together, with
  the engine each is on (3D, video decode, video encode, copy, compute) and the card memory each holds.
  Each row is tagged *in focus*, *in front*, *background* or *on record*. Click a row to open that
  program.
- **The other figure:** the graphics driver's own load number is shown beside it. The two are different
  counts and need not agree (see [Two counts of the same card](#two-counts-of-the-same-card)).
- Clicking the card's **video memory** lists programs by the card memory they hold instead.

### Processor

- Programs ranked by share of the whole processor, with how many processes each runs as.
- How many logical processors are above half busy, and the busiest one. One full logical processor on an
  otherwise quiet processor is called what it is: one busy thread.
- The share taken by drivers (DPC and interrupts), which no program owns.
- What the list leaves out, and what Windows attributes to no program at all.

![The processor's panel (demo data)](why-cpu.png)

### Memory

- What is in use, what is only cached (standby) and what is free. Cached memory is handed over the moment
  a program asks, so it is not counted as use, and the panel says so.
- Compressed memory, memory waiting to be written to disk, commit against its limit, and the page file.
- Programs ranked by what they hold in RAM now, with what they have been promised (commit), how many
  processes, and whether they grew over the last ten minutes. Clicking **commit** ranks by what was
  promised.

![The memory panel (demo data)](why-memory.png)

## Where the numbers come from

| Figure | Source |
|---|---|
| A program's share of the graphics card | Windows' `GPU Engine` counters: one figure per process per engine, which PcTuner already read every second |
| Card memory per program | Windows' `GPU Process Memory` counters |
| A program's share of the processor | Per-process processor time, as in the Details view |
| Memory per program | Private bytes and working set per process, grouped by program |
| Cached, free, waiting to be written | Windows' `Memory` counters for the free and modified page lists, read every 5 seconds |
| Compressed memory | The working set of Windows' "Memory Compression" process |
| Monitors and refresh rates | Asked of Windows once when a part is opened |

The collector adds the per-program totals to each sample (the `use` block), with a five-second average
("now") and a slower one ("about the last minute"). The dashboard turns them into words only while a
part's panel is open. Nothing new is written to disk.

**Cost.** Measured on the development PC with `PcTuner.Service.exe --dump 30`, alternating the build
before this change and the build with it: the time to take one sample stayed inside the run-to-run noise
(see the changelog entry for the figures), and each sample grew by about 1.5 KB.

## Two counts of the same card

Windows counts, for every program, the share of time it kept each *engine* of the card busy. The graphics
driver reports one number for the whole card. On the development PC, at the same moment, the driver said
41% while Windows counted 51% on the 3D engine and 25% on the video decode engine. Neither is wrong; they
measure different things. So:

- A program's figure is its **busiest engine**, which is how Task Manager's GPU column reads. A wallpaper
  decoding video at 25% and drawing at 10% is shown as 25%, not 35%.
- The headline is the busiest engine's total. The other engines are listed under it.
- The driver's figure is shown as the driver's figure. PcTuner does not subtract one from the other.
- When the driver's figure is higher than any engine's total, the panel says that part is **not
  attributed** to a program by Windows.

**Checked against the counters.** On the development PC, PcTuner's per-program figures were compared with
the same Windows counters read separately by PowerShell over the same 30 seconds. The four busiest
programs (an animated wallpaper, PcTuner's own window, Desktop Window Manager and a browser) agreed to
within 0.2 of a percentage point. Task Manager's own column was not read by a program; the comparison is
with the counters it is built on.

## Why: where the words come from

The "why" lines are not a diagnosis. Each one is a sentence from a short list
([`why-catalog.json`](../src/PcTuner.Core/Why/why-catalog.json)) that is shown only when the measurement
it is tied to is there, and each says what it rests on:

- *from PcTuner's list of known programs*: the program's file name is on the list ("Desktop Window Manager
  is the part of Windows that draws every window onto the screen").
- *Windows reports the engine*: the program's time is on the video decode or encode engine, which is what
  playing or recording video uses.
- *by engine and focus*: for example a browser using the 3D engine while it is not the window in front. A
  tab is probably animating; PcTuner cannot see which.

A program that is not on the list gets a plain line saying how much it is using, whether it is the window
in front, and that PcTuner does not know the program. PcTuner says what a program *is using*. It does not
say whether that use is worth it; that is yours to decide.

## What you can do

Suggestions are tied to what was measured, ranked by the share they are about, and at most four are
shown. Each says what to expect ("while it is paused its share (24%) should fall to almost nothing").
Lines that only explain (the compositor's use is normal for three monitors) come after the ones you can
act on.

A suggestion may carry one button:

- **Fix this step by step** opens a [guided fix](guided-fixes.md): steps you perform yourself.
- **Open …** opens one Windows page from the fixed list built into the program.
- **Open the … view** goes to another view of PcTuner (for a program that is on the record, or one whose
  memory is growing).

PcTuner never ends a program and changes nothing itself from this panel.

## Busy with nothing demanding running

Three findings use the same figures (levels in `rules.json`):

| Finding | When |
|---|---|
| The graphics card is busy with nothing demanding running | No game or other heavy graphics program is detected, and programs *other than the window in front* have kept an engine of the card above 30% for a minute |
| The processor is busy in the background | The same, for 25% of the processor |
| Memory is mostly in use with no game detected | No game, and more than 85% of RAM in use for a minute |

Each names the top users with their shares and what they add up to. Use by the window in front is not
counted: watching a video in the browser you are looking at is your own doing. PcTuner's own window is
the exception: when it is the one in front, its share is counted with the rest, because looking at
PcTuner is how you ask the question, and the finding says how much that share is ("its own 3% is counted
with the rest"). At its default pace the Cockpit is a few percent of the card, far from the level, so it
is the other programs that raise the finding. "No game" means none was detected: a game PcTuner does not
recognise, a video call or a recording in a window that is not in front is named like any other program,
and the finding says that this counts and is expected if it is yours. A finding is held for a
minute before it appears and goes only after the level has been clearly lower (below 80% of the level) for
20 seconds, so a figure hovering at the level does not make it come and go. Each has a guided fix:
`graphics-busy-at-idle`, `processor-busy-in-background` and `memory-mostly-in-use`.

They are informational. A busy graphics card on an idle desktop is not a fault; it uses power, makes heat,
and leaves less for a game started on top of it.

## How to add an explanation

Everything said in the panel is data in
[`src/PcTuner.Core/Why/why-catalog.json`](../src/PcTuner.Core/Why/why-catalog.json). Adding to it needs
no code. A test reads the file and fails on anything that breaks the rules below.

**A known program** (the `programs` list):

```json
{
  "id": "my-program",
  "match": [ "myprogram.exe", "myprogram-*.exe" ],
  "label": "My Program",
  "family": "",
  "gpu": "My Program draws its window with the graphics card.",
  "cpu": "",
  "memory": ""
}
```

- `match` is file names only, never a path; one `*` is allowed. A name may belong to one entry.
- Give a line for each part the program is likely to show up on (`gpu`, `cpu`, `memory`); leave the others
  empty.
- `family` ties it to evidence lines and suggestions written for a kind of program (`browser`,
  `wallpaper`, `recorder`, …).

**An evidence line** (the `evidence` list) is tied to a part, and optionally to an engine (`3d`, `decode`,
`encode`, `copy`, `compute`), a focus (`front`, `background`, `primary`) and a family. It must give its
`basis`: what the sentence rests on.

**A suggestion** (the `suggestions` list) is tied to a part and a family or program, with a `minShare`
below which it is not made, a `text`, and an `effect` saying what to expect. It may name one `fix` (a
guided fix's id) or one `open` (a page from the fixed list). `"note": true` marks a line that only explains;
those are shown after the ones a person can act on.

In any text: `{label}` the program's name, `{share}` its figure, `{processes}` "34 processes", `{count}`
the bare number, `{memory}` what it holds, `{engine}` the engine in words, `{displays}` the monitors and
their refresh rates (empty when they could not be read).

**The rules the test holds:**

- Say what a program is using, never what it is worth. A list of judging words is refused.
- No advice to end a process, edit the registry or switch protection off.
- Every evidence line says what it rests on; every suggestion says what to expect.
- Only known placeholders, parts, engines, pages and guided fixes.

## PcTuner's own row

PcTuner's window is listed like any program ("PcTuner (this window)"), and its row is the same figure as
"this window" in the footer: the collector works both out in one pass over the processes and steadies
them over the same five seconds. The row rounds to a whole percent and the footer shows one decimal. With
two PcTuner windows open the row is the two added together, and its small print says so and gives this
window's part ("2 PcTuner windows added up; this one is 2.9%"), which is the footer's figure.

A suggestion about it ("PcTuner's own drawing is using 7.4% …") is made only from 5% of the card up. The
default pace, Calm, measured about 3% on the development PC, so it normally does not appear; at the Full
pace, or with the window lying across two monitors, it does, and points at Customize, MOVEMENT, "How
smoothly".

## Limits

- **Programs are told apart by file name.** Two different programs whose files have the same name
  (`launcher.exe`, `update.exe`) are added together as one.
- **A share is never shown above 100%.** With two graphics cards, or several engines of one kind, the
  counters of one program can add up to more; the figure is held at 100.
- **Engine counters only.** A program's graphics share is what Windows' engine counters attribute to it.
  Work the driver does that Windows ties to no process is shown as not attributed, not guessed at.
- **Some use is never attributed.** Processor time in drivers, and whatever the totals show beyond the
  programs listed, is said as a remainder.
- **The "why" lines are a list, not a diagnosis.** A line from the list of known programs says what that
  program generally is. It is not a reading of what the program is doing at this moment.
- **Per-program memory overlaps.** Memory shared between programs is counted once for each, so the rows
  can add up to more than what is in use; the panel says so.
- **Checked on one PC**, with an NVIDIA card. The engine counters exist for every vendor, but the figures
  have not been compared on an AMD or Intel card, on a laptop with two graphics cards, or in a game.
- **The idle findings have been seen live only for the graphics card**, on the development PC's own quiet
  desktop. The processor and memory ones are covered by tests.
- **Drives and the network have no such panel yet.**
