# Building and running

From a clone to a running dashboard, the demo, the tests and the standalone build.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Run

Needs the .NET 10 SDK.

```powershell
dotnet run -c Release --project src/PcTuner.App
```

The app starts the collector itself if one is not already running. A collector it started stops by itself
when the window closes, after saving its files.

To try a build beside an installed copy without the two sharing anything, give it its own name and folder:

```powershell
$env:PCTUNER_INSTANCE = "test"; $env:PCTUNER_DATA = "$env:TEMP\PcTunerTest"; dotnet run -c Release --project src/PcTuner.App
```

```powershell
dotnet run -c Release --project src/PcTuner.App -- --demo
```

`--demo` replaces the collector with a 30-second scripted loop in which findings appear, trade places and
clear. It is the quickest way to see every transition.

```powershell
dotnet test
```

To build the standalone program:

```powershell
.\publish.ps1
```

This writes `publish\PcTuner`: `PcTuner.App.exe` (run this one), `PcTuner.Service.exe` (the collector it
starts), `rules.json` (the thresholds), a start-here note and the licences. `.\publish.ps1 -Zip` also makes the
release zip and its SHA-256; the version is in `Directory.Build.props`. Both programs carry their own copy of .NET, so the
folder runs on any 64-bit Windows 10 or 11 PC with nothing installed; keep the files together. It is
not code-signed, so Windows SmartScreen will warn the first time it runs on another PC. The folder is not
committed.

## Tests that touch the real PC

Almost every test runs on synthetic data or on fakes of the registry, the file system and the process list.
The few below use the real PC. Each one works in a new folder under the temp folder (or under a registry key
it makes and removes itself), and each one returns early, passing, where the PC cannot do what it needs.

| Tests | What they use | Passes without it when |
|---|---|---|
| Junction and link tests (`CleanupTests`, `ControlTests`, `StorageTests`, `StoreTests`) | `cmd /c mklink /J` in a temp folder | the file system cannot make a junction, or the account may not make symbolic links |
| The change-journal test (`StorageTests`) | the NTFS change journal of the drive that holds the temp folder | that drive is not NTFS |
| "Who has it open?" (`StorageTests`) | Restart Manager, asked about a file the test holds open | |
| The pipe's network-path test (`ControlTests`) | a named pipe opened through `\\localhost` | the PC has no file-sharing client |
| Process tests (`HealthTests`, `MemoryViewTests`, `ParentWatchTests`, `SpikeTests`) | start `ping.exe` or `cmd.exe` as a stand-in program, then end the stand-in they started | |
| Import check (`HealthTests`) | reads `ping.exe` and other files in System32, without running them | |
| A Run value put back (`CleanupTests`) | a key of its own under `HKEY_CURRENT_USER`, removed afterwards | |
| The two Recycle Bin tests (`CleanupTests`, `LeftoversViewTests`) | the real Recycle Bin, with one small file the test made | they do nothing unless `PCTUNER_TEST_RECYCLE=1` is set |
| Reads of this PC (`MachineRulesTests`, `CleanupTests`) | the setup audit, the system counters and the known folders are read once from the real PC, to prove they do not throw and that no account path gets into what is kept. Nothing is written | |
| The account-name checks (`CleanupTests`, `StorageViewTests`, `MachineRulesTests`) | the real account name and user folder, to prove they are replaced in log lines | see the note below |

Several tests wait on real time (a fraction of a second each), so a heavily loaded PC can make one time out;
running the suite again settles it. No test needs a particular drive letter, graphics card or administrator
rights, and none changes your own settings.

**Unusual account names.** On an account whose name is part of the words PcTuner writes in place of it (an
account called `User`, `Profile` or `File`, for example), `CleanupEngine.Scrub` used to replace those
letters inside its own `%USERPROFILE%` marker. That is fixed, with a test that passes such names in. The
suite itself has still only been run on one account, so the checks that read the real account name have
not been tried under such a name.

No test touches the sound devices: the sound watch and the guided fixes are tested on fakes only.
