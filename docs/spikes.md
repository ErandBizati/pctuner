# Spikes

What counts as a spike, how it is tied to a program, and what it cannot say.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Spikes

The collector looks at every sample for a moment when the processor as a whole, one logical processor or
an NVIDIA graphics card rises well above its usual level (a rolling average of about 30 seconds). Defaults,
all in `rules.json`:

| Reading | A spike starts when it is |
|---|---|
| The processor | 20 points above its usual level and above 50% |
| One logical processor | above 90%, when its usual level was below 50% |
| A graphics card | 25 points above its usual level and above 60% |

It ends when the reading falls back halfway to its usual level. A rise that lasts more than 60 seconds is
recorded as far as it went and then taken as the new level, so a game loading is one entry, not an endless
spike. Nothing is judged for the first 10 seconds after the collector starts or the PC wakes. When the
processor and its logical processors rise together that is one spike; several logical processors rising at
once are one spike that lists them.

**How it is attributed.** Every process is added up by program (file name), and each program has its own
usual level. A program that is not running uses nothing, so its usual level falls towards 0 while it is gone,
at the same pace as any other; one that comes back after a while is measured against that, not against what it
did before it left. Every reading (the processor, each logical processor, each card) warms up on its own, so
one that was missing from a sample and comes back is not judged for 10 seconds. During a spike the programs
whose use rose the most over their own level are listed (up to 5) with their rise, and whether each was the
app in front (or the game PcTuner is centred on), started during the spike or in the 5 seconds before it, or in
the background. A process started by the app in front, or by a process it started (two generations down), is
not in the background either; it is listed as "started by the app in front": an editor that builds in a compiler
server it started is doing its own work. A parent
counts only if it is not younger than its child, because Windows gives the number of an exited process to new
ones. With Explorer in front this is not done (it started most programs on the PC), only Explorer itself is in
front. If the first one accounts for at least half
of the rise, the spike is put down to it; if not, it says no program accounts for most of it. Drivers' share
of the processor (DPC plus interrupt time) is given beside it, and said to have risen when it rose 3 points
or more. Repeats of the same cause (the same kind of reading and the same program) within a minute are one
entry with a count. A program that accounts for 3 spikes of the processor or graphics card within an hour while in the background
gets a note on its record ("Had repeated bursts in the background"); one-processor spikes never count towards
it, because they are tied to a program by time alone, and nor does a spike in which the app in front itself rose
by 2 points or more (a helper whose parent has exited may have been doing its work; the sentence then says "in
the background while the app in front also rose"). `dwm.exe`, `System` and the other kernel names are
listed but never noted. A program counts as newly started only when its oldest process is: a browser that
opens one more helper during a spike is still in the background.

**What it cannot say.**

- Windows does not tell an unelevated program which program ran on which logical processor; that needs an
  administrator's trace. For a one-processor spike the programs listed are the ones whose use rose at the same
  moment, and the sentence says so. A program's rise is converted to one core's worth for comparison (on a
  16-thread processor, 6% of the whole is 96% of one core); it may have been spread over several.
- A program's graphics use is not split by card, so with two cards it cannot say which one a program used.
- Only NVIDIA cards report a load the collector reads, so graphics spikes are only seen on them.
- It is a correlation in time, from one reading a second. Something shorter than a second, or a program that
  started and ended between two samples, can be missed or shown as nobody.
- The words are facts: what rose, from what to what, for how long, and whose use rose with it. It never says
  why a program did it.

Cost: it uses only what the collector has already read (the untrimmed process list, per-processor load,
graphics load, DPC and interrupt time) and asks Windows which window is in front only while a spike is open.
About 40 microseconds a sample with 300 processes on the development PC, nothing allocated outside a spike.
Twenty-sample dumps before and after it was added could not be told apart (median 18 to 20 ms a sample and
0.2 to 0.3% CPU either way, on a PC also running other work).

Checked: 57 unit tests (among them: a program gone for 100 s that comes back is blamed for its rise; a compiler
server started by the editor in front, directly or through a build process, is in front; a reused parent number,
three generations down and Explorer in front are not; a background rise while the app in front rose is never
noted; cores and cards missing for one sample warm up again; the sampler reads a child process's parent as the
test itself), and live runs in a scratch folder. In the last one, 14 short busy-loop
PowerShell processes took the processor from 31% to 100% for 8 seconds and it was put down to
`powershell.exe`, in the background (other PowerShell processes were already running, so it did not count as
newly started); a second spike in the same run, from 31% to 61%, was put down to the compiler server another
build had started. `spikes.json` was read back on the next start. Not checked: a game, a real driver storm,
more than one graphics card, or a run of days. On a busy desktop one-processor spikes may be frequent, so the
newest 300 entries can cover less than a week.

**Where it is shown.** In the History view, beside the sessions: one card for each spike (the newest 60),
newest first, with what rose ("Processor 31% → 100%", "Logical processor 7 at 98%"), when and for how long,
how many times when repeats were joined, the collector's sentence, the first three programs as bars of
their share of the rise with their rise and whether each was in focus, had just started or was in the
background, and drivers' share when it rose. A filter shows all of them, the processor, one logical
processor or the graphics card. The day chart has a thin tick at each spike in the last 24 hours, in the
processor's or the graphics card's colour; pointing at one shows its sentence. In the Cockpit, the
inspector of the processor, a logical processor's tile or the graphics card lists that part's last three
spikes with the first program (for a logical processor, only that its use rose at the same moment);
clicking one opens it in the History view. The cards are built when the journal changes, not each second.
A short live run (14 busy PowerShell loops for 8 seconds, in a scratch folder) showed one card, "Processor
31% → 100%", put down to `powershell.exe` in the background, a tick at its minute, and the same spike in the
processor's inspector after a restart.
