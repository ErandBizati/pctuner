# Step-by-step fixes

Some findings have a "Fix this step by step" button. It opens a short list of things to try, in order,
with the least disruptive first. You do the steps; PcTuner follows along.

![A step-by-step fix in the findings column (demo data)](guided-fix.png)

## How it works

1. Press **Fix this step by step** on a finding. For sound there is also a link at the foot of the
   findings column, "Sound not working? Fix it step by step", for when you notice a problem that PcTuner
   did not flag.
2. PcTuner looks once before anything is tried and says what it sees right now.
3. Do the step that is highlighted. If the step has an **Open …** button, it opens the Windows page the
   step is about. That is all the button does.
4. Press **I did this: check again**. PcTuner reads the signal again and says one of three things:
   - **Fixed.** The signal says the problem is gone. The step is remembered as the one that helped.
   - **Still happening.** The next step is highlighted.
   - **Cannot tell yet.** Either it needs more time (it says how many seconds, and looks again by itself)
     or it needs you to do something first ("play something and check again").
5. **Skip** moves on without doing a step. **It works now** ends the walk on your word, for the cases
   where you can hear that it is fixed and the PC cannot. **Close** stops; what was tried is still kept.

The next time the same problem comes up, the panel starts with what happened before: "Last time (12 Dec),
'Unplug the sound device and plug it back in' fixed this." Once the same step has fixed it twice, the
panel also says what that points to. A fault that replugging fixes every time is the device or its USB
connection, and the thing to do is change the port, the cable or the driver, not to keep replugging.

## What it does and does not do

- PcTuner **never performs a step**. It does not change a setting, restart a service, switch a device,
  touch a volume or end a program. Steps that need administrator rights are described, come last, and say
  so.
- An **Open** button can only open a page from a fixed list built into the program (Sound settings, the
  volume mixer, Device Manager, Services, Power Options and a few more). The list of fixes cannot add to it.
- A **check** only reads. The sound check opens a silent test stream on the default output for about a
  second, to see whether the device takes audio; what it plays is silence, and it runs only when you
  open the sound fix (the first look) and when you press "check again". Unlike the watch's own test, this
  one also runs on a device nothing is playing to, so a device that was asleep is woken by it (some click
  when they wake).
- A check never says "fixed" on no evidence. If the dashboard is not getting readings from its collector,
  a finding that is "not in the list" proves nothing, and the check says it cannot tell.
- "Fixed" means the signals are right. For sound that is: an output device exists, the audio services run,
  the device takes a test stream, it is not muted, and sound is going out to it. Whether you hear it is
  yours to say; the wording says "if you can hear it".
- The history is kept in `guided-fixes.json` in PcTuner's data folder, up to 200 walks, and nowhere else.
  It holds the fix, the steps tried, the step that helped and what the checks read. It holds no device
  names.

The sound fix has not yet been walked through during a real sound failure on the development PC. The
checks are tested against fakes, and the sound check was not run against a broken device.

## The fixes that exist

| Fix | Offered on | Check |
|---|---|---|
| Get sound back | the sound device stopped taking audio, the output or microphone went away, an audio service or the audio engine stopped; also by hand | a live look at sound |
| Stop a device from dropping out | the output keeps dropping out, a USB device keeps reconnecting | no new drop for 2 minutes |
| Leave the Power saver plan | the power-saver finding | the active power plan |
| Run the display at its top refresh rate | the refresh-rate finding | the display's mode |
| Free up memory | commit nearly full | the finding clears |
| Quiet the background apps | background processor or graphics load | the finding clears |
| Find what keeps the graphics card busy | the graphics card is busy with nothing demanding running | the share used by programs other than the window in front |
| Find what keeps the processor busy | the processor is busy in the background | the same, for the processor |
| Find what is holding memory | memory is mostly in use with no game detected | the share of RAM in use |

## How to add a guided fix

The fixes are data: `src/PcTuner.Core/Guided/guided-fixes.json`. Adding one needs no code unless it needs
a new kind of check or a new page to open.

```jsonc
{
  "id": "my-fix",                      // lower-case words joined by hyphens
  "title": "Say what the walk achieves",
  "findings": ["some-finding-id"],     // the rule ids that show the button; see Rules.All in Analysis/Rules.cs
  "offer": "",                         // optional question for the foot of the findings column
  "intro": "One or two sentences on how to use the list and what PcTuner looks at after each step.",
  "check": "finding-cleared",          // one of the checks below
  "steps": [
    {
      "id": "first-thing",
      "title": "Short, an instruction",
      "do": "What to do, in full sentences, for someone who has not done it before.",
      "open": "sound-settings",        // optional: a page id from the list below
      "pointsTo": "What it means if this step keeps being the one that helps."
    }
  ],
  "ifNothingHelped": "Where to go next when no step fixed it."
}
```

Rules, all enforced by a test (`GuidedFixTests`) that prints what is wrong:

- Order the steps from least to most disruptive. Checking a setting comes before unplugging something,
  which comes before restarting a program.
- Every step is something the person does. Do not write a step that PcTuner would have to perform.
- A step that needs administrator rights sets `"needsAdministrator": true`, goes after every step that
  does not, and its text must say that PcTuner only describes it.
- No registry edits, no "debloat" scripts, no "disable services" lists, no downloads of tools. The test
  refuses a handful of such words.
- A finding belongs to one fix.
- Reuse the wording of the finding's own advice where it already says the right thing.

**Checks** (`Guided/GuidedChecks.cs`):

| Id | Says "fixed" when |
|---|---|
| `finding-cleared` | the finding is no longer in the list (it waits 20 s after a step, because findings are steadied) |
| `sound-output` | a live look at sound finds the device taking audio and sound going out |
| `no-new-drop` | the device has not dropped again for 2 minutes after the step |
| `power-plan` | Windows is no longer on the Power saver plan |
| `refresh-rate` | every display runs at its top rate for its resolution |
| `graphics-idle` | programs other than the window in front use clearly less of the card than the level the finding is raised at (it waits 15 s after a step for the figure to settle) |
| `processor-idle` | the same, for the processor |
| `memory-idle` | clearly less of RAM is in use than the level the finding is raised at |

`finding-cleared` works for any finding, so most new fixes need nothing else. A new check is one pure
function from what was read to a verdict, added to the table in `GuidedChecks.All`, with tests. It must
never change anything, and it must say "cannot tell yet" where it would otherwise guess.

**Pages** (`OpenTargets` in `Guided/GuidedFix.cs`): `sound-settings`, `volume-mixer`,
`sound-control-panel`, `bluetooth`, `device-manager`, `services`, `power-options`, `power-settings`,
`display-advanced`, `startup-apps`. A new page is a line in that list: a `ms-settings:` address, or a
program in the Windows system folder with a fixed argument (both are started by their full path in that
folder, so a file of the same name elsewhere is never opened). Nothing else can be started.

If the list itself cannot be read, or one fix in it could not be walked (no steps, a check or a page that
does not exist), the program leaves that out and carries on: no fix is offered rather than a broken one.
The test still fails the build for it.

To see a fix without the problem: `PcTuner.App.exe --demo` shows a sound finding with its fix for a few
seconds of every loop, and `--demo --demo-sound` keeps it up. In the demo nothing is opened, the check is
scripted, and the "last time" line is made up.
