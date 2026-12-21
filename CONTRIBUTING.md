# Contributing to PcTuner

Thank you for looking. PcTuner was written and tried on one PC, so the most valuable thing you can bring is
a different one: other hardware, another Windows build, a plain standard account.

## Build and test

You need Windows 10 or 11 (64-bit) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build -c Release
dotnet test -c Release --no-build
```

All tests should pass on any PC; [docs/building.md](docs/building.md#tests-that-touch-the-real-pc) lists
the few that touch the real machine and how they stand aside where they cannot run.

Try your change without touching your own data, and without the real collector:

```powershell
# scripted demo data: every page has something on it
dotnet run -c Release --project src/PcTuner.App -- --demo

# a second copy with its own name and data folder, beside an installed one
$env:PCTUNER_INSTANCE = "dev"; $env:PCTUNER_DATA = "$env:TEMP\PcTunerDev"
dotnet run -c Release --project src/PcTuner.App
```

The dashboard can take its own picture, which is how the screenshots in `docs/` are made:

```powershell
dotnet run -c Release --project src/PcTuner.App -- --demo --no-activate --size 1600,900 --view storage --screenshot out.png
```

The other development flags are listed at the top of `src/PcTuner.App/MainWindow.Diagnostics.cs`.

## The rules the project keeps

These are what make PcTuner what it is. A change that breaks one will be asked to change, however good the
feature.

1. **Unelevated.** Nothing may need administrator rights, a kernel driver or an installed service. Where
   Windows refuses an ordinary account, say so in words on the page; do not work around it. Where only an
   administrator can do something, show the exact steps and let the person do them.
2. **A cost budget.** Collector and dashboard together aim for under 1% of the processor. Measure before and
   after adding a sampler or anything that runs every second, and put the numbers in the pull request.
   Slow calls are polled less often; work that is only needed on one page runs only while that page is shown.
3. **Read first. Change little, and only in two presses.** Anything that writes (a setting, a removal) shows
   exactly what it will do on the first press, re-reads everything on the second, logs the before-value, and
   can be undone where undoing is possible. PcTuner never ends a process, never runs an uninstaller and never
   deletes permanently itself.
4. **The wire format only grows.** The collector and the dashboard may be different builds. Add fields to
   `Snapshot` and its parts; never rename, remove or change the meaning of one. Add enum values last. Unknown
   fields are ignored and missing ones take defaults, and that has to stay true. The same goes for the saved
   files: a file from a newer build is left alone.
5. **Tests run on fakes.** The registry, the file system, the process list and the clock all sit behind
   interfaces so tests never read or change the real PC. A test that must touch the real machine works in a
   new temp folder, cleans up, and returns early where the PC cannot do what it needs. Anything destructive
   is behind an environment variable (see `PCTUNER_TEST_RECYCLE`).
6. **Wording is part of the design.** Say what was measured: what rose, from what to what, for how long. Never
   say why a program did something, and never call a program names: the words "malicious", "virus", "junk",
   "bloat" and their like do not appear, and tests check for them. Say "flags signs of" unless the thing has
   been seen to work on a real PC. Plain words over jargon; if a figure has a catch, the catch is on the page.
7. **Say what was not checked.** Documentation lists what was run on a real PC, what only in tests, and what
   not at all. Keep that up when you add something.
8. **Privacy.** Nothing leaves the PC: no network calls, no telemetry. Kept data uses program file names,
   not paths or command lines, and account names are replaced in event text. Logs follow the same rule.
9. **No new packages without talking first.** The program ships with no third-party package at all. Open an
   issue before adding one.

## Good first contributions

- **AMD and Intel graphics cards.** Card load, temperature and spikes are read from NVIDIA's driver only.
  A sampler for another maker (see `ISampler` and `NvidiaGpuSampler`) is the single most useful addition.
- **A part that is drawn wrong.** Cards, processors and memory are one line of measures each in
  `CardCatalogue.cs` and `ProcessorCatalogue.cs`. If yours is missing or wrong, the issue form asks for what
  is needed, or send the line.
- **More guided fixes.** A guided fix is a list of steps the person performs, with a check that reads the
  signal again afterwards. They are data in `src/PcTuner.Core/Guided/guided-fixes.json`, and most need no
  code at all: see [How to add a guided fix](docs/guided-fixes.md#how-to-add-a-guided-fix). Findings that
  have advice and no walk yet are the place to start.
- **A sound failure caught in the act.** The sound watch has not yet caught a real failure on the
  development PC. If yours loses sound while PcTuner runs, the entry in `devices.json` (it holds no device
  names) shows what the PC saw; an issue with it attached is worth more than any test.
- **Harmless events on your PC.** The Health page's list of events that healthy PCs log comes from one
  machine (`EventRules.cs`). If yours logs something harmless that PcTuner reports, say which.
- **A plain standard account.** The development account is an administrator running unelevated. A run on a
  standard account, saying what read and what did not, would settle an open question.
- **Frame timing in a real game.** Built, never run against one.

## Sending a change

1. For anything larger than a fix, open an issue first so the approach can be agreed.
2. Keep a pull request to one thing. Add tests with it.
3. Run the whole suite. For anything on screen, attach a picture taken with `--demo`.
4. If the change affects cost, give the measurement. If it could not be tried on a real PC, say so.
5. Never include your own data folder, logs with paths, or screenshots of your real PC in an issue or a pull
   request. Use `--demo`.

By contributing you agree that your contribution is under the project's [licence](LICENSE).

Please follow the [code of conduct](CODE_OF_CONDUCT.md).
