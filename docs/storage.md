# Storage: drive map, live writes and leftovers

The three sections of the Storage page, and the rules for the only thing PcTuner ever removes.

[Back to the documentation index](README.md) · [Project README](../README.md)

## Drive map and live writes

**Drive map.** A map of one drive, like WizTree's, made only when asked:
`PcTuner.Service.exe --scan C: [--out path] [--parent pid]` runs as a process of its own at idle priority in
background mode (very low I/O and memory priority), walks the drive on one thread, writes `drives\C.map` (or
the `--out` path) and exits. It prints `progress <folders> <files> <bytes>` at most twice a second, then
`done <path>` or `failed <reason>`. Ending the process cancels it and leaves no file. It also stops by itself,
writing nothing (`failed cancelled`, exit code 3), when the process given with `--parent` exits (the dashboard
passes its own id; a number that now belongs to a younger process counts as gone), and when its output is a pipe
nobody reads any more: progress is written with `WriteFile` straight to the output handle, because .NET's console
stream counts a write to a closed pipe as a success. Only one scan writes a given map at a time: it holds
`<map>.lock` open for the whole scan (Windows removes it when the process ends, however it ends), and a second
one says `failed a scan of this drive is already running`. A save that fails removes the new file it wrote.
`--out` and `--parent` follow the drive in either order, each at most once; `--parent` is digits only and above
0. Only fixed local drives are scanned. Each folder is listed through a handle on the folder itself with
`GetFileInformationByHandleEx(FileFullDirectoryInfo)`, 64 KB of entries a call. Junctions, symbolic links and
mount points are recorded with size 0 and not entered, so nothing is counted twice; other reparse points
(OneDrive's cloud files, deduplicated files) are the files themselves and are counted. Folders Windows
refuses to list are recorded and counted (612 on C: here). Hard links are counted once per name. Sizes are
the files' own sizes; the space they take on the disk is kept beside them.

Measured on the development PC through `--scan` (Ryzen 7 3700X, unelevated):

| Drive | What is on it | Time | CPU | Map |
|---|---|---|---|---|
| W: (2 TB HDD) | 10,220 folders, 170k files | 1.6 s (warm) | 1.2 s | 1.6 MB |
| C: (1 TB 970 EVO) | 380k folders, 1.74 million files, 1.1 TB | 64 s | 57 s | 44 MB |
| P: (12 TB HDD) | not scanned to the end: 45k folders and 425k files in 20 s; it is disk-bound | | | |

A scan of P: cancelled after 20 s returned at once (under 10 ms later); a scan process ended by force after
20 s left no map and no partial file. A scan of P: started with `--parent` by a scratch program that exited 5 s
later stopped 0.3 to 2.7 s after it (two runs), with exit code 3 and nothing left in its output folder; one started without
`--parent` whose reader exited stopped at its next progress line (0.01 s after, exit code 3). Memory: scanning C: needs about 200 MB of private memory in the scan
process while it runs (measured in a test program, not in background mode; in background mode the working set
read from outside stayed at 32 MB because Windows trims it), all of it returned when the process exits.
Reading C:'s map back takes about 1.2 s and about 150 MB of managed memory (225 MB private) in the process
that reads it: 380k folders and 768k kept files. A map is kept under 64 MB by moving the smallest kept files
into their folders' remainders; C: (44 MB) did not need it.

**WizTree is faster** because it reads the drive's master file table directly, which needs an administrator.
PcTuner stays unelevated and lists folder by folder like Explorer does, so a full scan of a large system drive
takes about a minute instead of seconds, and folders other accounts own are not seen.

**Live writes.** While the Storage page is on screen, each fixed NTFS drive's change journal is read every
2 s, from the newest record at the moment the page opened. Windows allows this without administrator rights
through a handle on the drive's root folder (`FSCTL_READ_UNPRIVILEGED_USN_JOURNAL`); the records it returns
carry no names, so each changed file is looked up by its id (`OpenFileById`, at most 200 a poll, each id once;
ids already gone are remembered). What is shown for the last five minutes: the file, what happened (created,
written, renamed, deleted, attributes), how many times, when last, and its size now. A file that was gone
before it could be looked up (most temporary files) shows the folder it was in, when that can be found; so
does a file Windows will not open for this account (another account's or the system's), which is shown as
refused, not gone. In 20 s on C: here, 702 files changed: 88 could be named, 606 were already gone and 8 were
refused. Windows returned version 3 records (128-bit ids) when asked for versions 2 to 3. The
journal has no byte counts, and when it wraps around or is made again, reading starts over from the newest
record and the missed stretch is counted. When reading fails 3 polls in a row although the journal still
answers where it stands, the drive says so in words until a read works again. Drives without a journal, or not NTFS, say so in words.

**Which program wrote which file cannot be told without an administrator.** Windows gives that only to a
kernel file trace, which this account is refused. The page shows the files from the journal and, beside them,
which programs are writing how much (from the per-process counters PcTuner already reads); the two lists are
not joined. "Who has it open?" asks Restart Manager about the one file clicked (12 to 65 ms); it often names
nobody, because most programs open a file, write and close it again.

Measured over 60 s on C: with a poll every 2 s while the PC was busy with ordinary work: 966 records,
172 ms of CPU (0.29% of one thread, about 0.02% of all 16), the slowest poll 39 ms, at most 17 lookups in
one poll, 31 MB working set for the whole test program. In a separate run the first poll took 26 ms (it also
loads the code) and the next five 1 to 5 ms. W: and P: opened and polled without a problem. Memory is
bounded: at most 4,000 files followed, 20,000 paths and 20,000 gone ids remembered, 512 KB of journal read
per poll.

Checked: 116 tests (`StorageTests`): roll-up and the largest-file cap on pretend trees, links not entered,
refused folders, the map file's round trip, damaged, cut-short, oversized and newer files, names that would
change a path behind a correct checksum, the size cap (including 30,000 folders whose remainders grow as files are dropped), links refused, a failed save
leaving no new file, `--scan`, `--out` and `--parent` validation, one scan per map, a scan whose parent is already gone, version
2 and 3 journal records from made-up bytes, reasons in words, the lookup budget and every bound, refused and gone files, wrap and a new
journal, reads that keep failing (said after 3 polls in a row, cleared by the next read that works); and for real: a scan of a temp folder holding a junction (recorded, not entered), a file written to
the temp folder found in C:'s journal with its size, and Restart Manager naming the test itself for a file it
holds open. The dashboard's Storage page starts the scan as a child process (`PcTuner.Service.exe --scan W:`
from the app's own folder), shows its progress, can cancel it by ending only that process, and never rescans by
itself; it reads the journals only while Writing now is on screen and the window is not minimised.

## Leftovers

What uninstalled programs leave behind, and every trace of one program you name. The engine is built and
tested (`src/PcTuner.Core/Cleanup`) and shown in the Storage page's Leftovers section. A scan runs only when
"Look for leftovers" is pressed, on a background thread with a Cancel; on the development PC it took about 4 to 5
seconds. The results are let go when you leave the page.

![Leftovers section, demo data](leftovers.png)

**On the page.** Nothing is selected for you and there is no "remove all". Groups start open except saved data,
which starts folded with a note. A row shows the item, its kind, size ("at least" when the walk stopped early), last
change, the signs in words ("Clear signs" or "Possible") and what can be done. The side panel shows the path or
registry value, why it is listed, Open in Explorer and Copy path, and then either the first press, the exact steps
for an administrator, or why nothing is offered (with Open Installed apps where uninstalling comes first). The
first press reads the item again on a background thread and shows what the second will do, with Move it and Keep
it; the second says "Checking again…", then the outcome in words (every outcome has its own heading), Open Recycle
Bin, and Put it back for a start-up value. History lists every removal from `cleanup.json`. For a look the log
gets counts per group only; a removal logs only its drive, kind, size and the name of its last folder (no full
path), with account names replaced.

**From the drive map.** A file or folder picked on the map gets "Move to Recycle Bin…" with the same two presses
(`CleanupEngine.PreviewPath` and `RemovePath`). The map is a copy of the drive as scanned, so both presses read the
item from the drive again. Refused or left to an administrator: anything the guard refuses (Windows, a drive root,
your own top folders such as Documents, PcTuner's folders, a running program's folder; on every drive, WindowsApps,
WpSystem, XboxGames, `.GamingRoot`, Program Files, Program Files (x86), ProgramData, Windows and Hyper-V at the top
and everything in them, the games folder a drive's `.GamingRoot` names, and anything in a folder holding a
`.GamingRoot`, `AppxManifest.xml` or `MicrosoftGame.config`), folders shared by every account (Program Files,
ProgramData, Public, the all-users Start menu and desktop), an installed program's folder or a publisher folder
holding one, anything a service, driver, scheduled task, start-up entry, shortcut or running program points at or
into, a virtual machine's disk (`.vhd`, `.vhdx`, `.avhd`, `.avhdx`, `.vmcx`, `.vmrs`, `.vmgs`) or a folder holding one, a
folder holding an installed Store or Xbox game or app anywhere inside, a folder with a part Windows would not let
PcTuner read, and a folder holding a link or too large to look through within 10 seconds. The second press also
refuses when the item is not what the first press measured (a folder's file count, size or newest change, a
file's size or last change). It is written to `cleanup.json` as a drive-map item. A moved block is drawn faded with "(gone)" until the drive
is scanned again.

**Where it looks (read only).** The Uninstall keys (HKLM in the 64- and 32-bit views, and HKCU); the folders at the
top of Program Files, Program Files (x86), ProgramData, AppData\Roaming, AppData\Local, AppData\LocalLow,
AppData\Local\Programs and both Start menus, and one level under each; services and drivers (`EnumServicesStatusEx`,
`QueryServiceConfig`); scheduled tasks through the Task Scheduler's own API (an ordinary account cannot even
list `System32\Tasks`); the Run and RunOnce keys and both Startup folders; `.lnk` shortcuts in both Start menus
and on both desktops (read through `IShellLink` without resolving them); and running processes with the file
each runs from (opened for limited query only).

**What counts, with the facts shown:**

- a program folder no uninstall entry names: not its install location, not its uninstaller's or icon's folder,
  no matching name, no matching publisher, and no distinctive word shared with an installed program's name or
  publisher (names are compared without case, punctuation, versions, "(x64)", "Inc", "Ltd" and the like; a shared
  word of four letters or more counts unless it is common to many programs, such as "games", "studio" or
  "driver", or is the account's name: `Endor_AG_Fanatec` is the FANATEC driver's). With its size (a bounded walk;
  "at least" when it stops at the time limit) and how long since anything in it changed. A folder that holds a
  program's install location, uninstaller or icon anywhere inside it is that program's, and so is everything in
  it (Roblox installs into `Roblox\Versions\version-…` and keeps its data beside it; Zoom into `Zoom\bin`). Only a
  publisher folder, whose sub-folders each hold a program named like the sub-folder, has its other sub-folders
  looked at;
- a service, scheduled task, start-up entry or shortcut whose program file is missing;
- an uninstall entry whose uninstaller or install folder is missing;
- a running process whose file is gone.

It stays quiet when unsure, because a wrong entry is worse than a missed one. Never reported: anything something
existing still points into (a service, driver, task, start-up entry, shortcut or running program); folders
holding driver files; folders changed in the last 30 days (180 days under AppData, and beside a publisher's
installed program); an allow list of Windows, driver, runtime, launcher and shared folder names (Microsoft*,
Windows*, Common Files, WindowsApps, Package Cache, Packages, Temp, NVIDIA, AMD, Intel, Realtek, dotnet, PcTuner and
more); caches, logs and language folders; tasks under `\Microsoft\`; anything Windows would not let it read
(access refused is never taken as "missing"). A folder inside a publisher folder whose publisher still has an
installed program is weak at most. Every folder under AppData (AppData\Local\Programs included) is weak, and the
evidence of those in Roaming, Local and LocalLow starts with the sentence that they may hold saved games, settings
or sign-ins. A folder holding a link or junction is listed with that fact and never offered. An unquoted command
line is read as Windows reads it: each prefix up to a space in turn, the first that is a file (or cannot be
checked) is the program. Each item carries a group for the dashboard to list it under: Program folders, Saved
data of programs no longer installed (meant to start folded: on the development PC it is mostly saved games of
games no longer installed), Broken entries, Start-up and shortcuts, Services and tasks, Running programs, and
Installed programs (trace search). The words are facts only: never "malicious", "virus", "junk" or "bloat" (a
test checks every sentence).

**What PcTuner can remove**, one item you picked, in two presses (the first shows the exact path, size, last
change and evidence; the second re-reads everything and acts):

- per-user folders (AppData, your Start menu) and broken shortcuts on your desktop, in your Start menu or your
  Startup folder: to the **Recycle Bin**. PcTuner never deletes permanently itself; if Windows asks "delete
  permanently?" (an item too large for the bin, or a bin set to size 0) and you say yes, PcTuner sees the bin did
  not grow and says "removed permanently", not "in the Recycle Bin". At the second press a folder is walked first,
  then everything is checked again: the guard with a fresh list of running programs, no installed program's
  folder is it, inside it or holding it, no name ties it, nothing that exists points into it or into a folder
  above it, nothing in it changed in the last 30 days, no link or junction inside, and the walk finished within
  10 seconds (a folder too large to look through is refused);
- your own Run and RunOnce values whose program is missing: the value and its command are written to
  `cleanup.json` first and can be **put back**, only if no value of that name has appeared since.

**What only an administrator can do**, shown as exact steps and never done by PcTuner: services (`sc.exe delete`),
scheduled tasks (Task Scheduler or `schtasks /Delete`), machine-wide Run values, uninstall entries, and folders in
Program Files, Program Files (x86), ProgramData and the all-users Start menu and desktop.

**Remove a program completely.** Type its name: every trace is listed (uninstall entry, folders, services,
tasks, start-up entries, shortcuts, running processes). While it is still installed nothing is offered except
Windows' Installed apps (`ms-settings:appsfeatures`) to uninstall it first. After it is uninstalled a folder is
still not offered while anything existing points into it (a task, a service, a shortcut...: remove those first),
while something in it changed in the last 30 days, or while another installed program owns it or ties it by
name. **PcTuner never runs an uninstaller.**

Checked on the development PC (read only): 749 uninstall entries (375 shown in Installed apps), about 6,400
candidate folders, 850 services and drivers, 226 scheduled tasks, 372 shortcuts and about 410 processes read and
judged in 3.6 to 4.7 s; nothing was removed. It lists 238 items: 167 folders (149 offered for the Recycle Bin, 146
of them in the saved-data group, all weak), 32 broken uninstall entries, 4 services and tasks, and 35 start-up
entries and shortcuts. Roblox's and Zoom's own folders (`rbx-storage`, `ClientSettings`, `ZoomDownload`), offered
before this check was fixed, are not. The guard, the finder and the engine run on pretend sources in 199 tests; the
only real removals in tests are one small file the test created and recycled (only with `PCTUNER_TEST_RECYCLE=1`),
and a Run value under a test key.
The page: three read-only runs on the development PC listed 238 items in 4.0 to 4.9 s with the saved-data group (146
items, 10.8 GB) folded; the first press on one folder showed what would happen and nothing was moved. The second
press, Put it back and the drive map's two presses ran only in the demo (the real engine on pretend sources) and in
tests. Not checked: the second press on a real leftover or a real file from the drive map (a test that recycles a
file it made through `RemovePath` exists, gated by `PCTUNER_TEST_RECYCLE=1`, and was not run), a PC with redirected
folders, a second account, an elevated dashboard.
