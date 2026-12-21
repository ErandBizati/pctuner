# Security: what PcTuner defends, and what it does not

PcTuner is two programs that run as you, without administrator rights: the dashboard and the collector. They
talk over a named pipe and keep files in `%LOCALAPPDATA%\PcTuner`.

## What is not worth defending

A program that already runs as you, at normal rights, can do all of this without PcTuner: read every figure
PcTuner shows, read and change its files, change your registry settings and power plan, stop your programs,
and write into the memory of the dashboard or the collector. PcTuner cannot stop such a program. Every measure
below is about not handing anything to someone weaker than that.

## What PcTuner must not make worse

**Other accounts and sandboxed programs reaching the pipe.** Only your account is allowed in. Network
connections are refused, including this PC connecting to itself by its network name. The pipe is labelled so
that low-integrity programs of your own account, such as a browser's sandboxed process, can neither read nor
write it. Before this change such a process could read every snapshot, and the pipe could be opened through
the network path. Both are covered by tests.

**A planted server.** Another program can create the pipe name before the collector does. The collector
refuses to join an existing pipe, so it fails loudly rather than share. The dashboard only accepts a pipe
owned by your account, and before reading anything it asks Windows which process serves the pipe: it must be
`PcTuner.Service.exe` from the app's own folder, in your sign-in session. A line longer than 4 MB ends the
connection; nesting deeper than 24 levels is rejected; anything that is not a snapshot is skipped. The server
may identify the dashboard but not act as it.

**A hostile dashboard.** A line over 8 KB closes that connection. Commands are read strictly (shallow
nesting, real numbers only, no repeated names), the kind must be one of the ten known, and every text is at
most 120 characters with no control characters, all before any code acts on it. Each connection may send 20
commands in a burst and 5 a second after that; more are refused, and 50 refusals without a pause close it. At most 8
dashboards connect at once. A handler that fails becomes a refusal. A reply goes only to whoever asked.

**A dashboard that stops reading.** Each write has half a second; then that dashboard is dropped. The others
are written to at the same time and are not held up.

**Tampered files.** The checksum in each file catches accidents, not edits, so contents are treated as input.
A JSON file is never read past its size limit. A JSON file, its backup or its folder that is really a link to
somewhere else is neither read nor written, so a planted link cannot redirect a save. (The metric files are
checked for size before reading but not for links; see below.) Undo only acts on a logged step that
matches the named fix exactly (same setting, same before and after values), so an edited log cannot change
anything a fix would not have. A forged entry pointing at the start-up programs key is refused unread.

**A planted program.** The dashboard starts the collector by full path from its own folder, never through the
search path, the current folder or the shell.

**The `PCTUNER_DATA` override.** It is accepted only as a full local path on a drive letter: no network
shares, no device paths, no relative parts, no mapped network drives. If the folder exists it must be a real
folder, not a link, and owned by your account. Otherwise the normal folder is used and the log says why.

**The drive scan (`PcTuner.Service.exe --scan C: [--out path] [--parent pid]`).** A short-lived process of its own that
only reads folder listings and writes one map file. It runs before anything else in the collector's program:
no log, no single-instance mutex, no pipe, no stores. It lowers itself to background mode (very low I/O and
memory priority) and the idle priority class, and changes no other process. Its arguments are checked
strictly before anything is opened: exactly a letter and a colon (checked character by character, so `C:\n`
is refused), a drive Windows calls fixed (no removable, network, optical or RAM drives), and for `--out` a
full local path on a drive letter ending in `.map`: no `..` or `.` parts, no `/`, no `\\server`, `\\?\` or
`\\.\` forms, no second colon (alternate data streams), no device names, the same folder checks as
`PCTUNER_DATA` (not a network drive, not a link, owned by your account), and the file itself not a folder or
a link; `--parent` digits only, above 0 and within a process id's range. A refused `--out` ends the scan with
`failed <reason>`; it never falls back to another place. The scan stops, writing nothing, when the `--parent`
process exits (it only waits on that process, never opens it for anything else) or when its output pipe has no
reader, so a dashboard that crashes does not leave a scan running for nobody. Only one scan writes a given map at
a time: it holds `<map>.lock` open unshared (removed by Windows when the process ends) and a second scan is
refused; the lock file is checked for links like the map. The walk
never enters a junction, symbolic link or mount point (it records it with size 0), so a planted link cannot
lead it elsewhere or around in circles. The map is written to a new file, flushed and swapped in, and neither
written nor read through a link; a save that fails removes that new file. A process killed mid-scan leaves
nothing behind: the map is only written at the end. Anyone running as you can start this program with any arguments; it can only read what you can
read and write a `.map` file where you can write, so that gives nothing new.

**Stored paths.** A drive map (`drives\<letter>.map`) holds the name of every folder on the drive and of the
largest files in each, so it contains account names (`C:\Users\<name>`) and the names of your files. It stays
in the data folder and is never sent anywhere or written to a log. The map is input when read back: it is
read only up to 64 MB, every count and length is checked against what is left of the file, the checksum
must match, and every stored name must be one part of a path (no `\`, `/`, `:`, `.` or `..`), so an edited
map cannot make the dashboard build a path outside the folder it shows. The checksum catches accidents, not
edits: a map edited by a program running as you, with its checksum redone, is believed. The map can also be
out of date; anything acted on must be read again from the disk first.

**Live writes.** The change journal is read through a handle on a drive's root folder opened only to traverse
and read attributes, with the read that Windows allows without administrator rights; it returns records
without names. Files are looked up by id with read-attributes access only (never read, written or locked) and
at most 200 a poll. "Who has it open?" asks Restart Manager about one file and only reads its answer; nothing
is restarted or closed.

**Hold (stopping a program and letting it go again).** This is the one thing PcTuner does to another
program, so it has the most rules:

- It can only suspend and resume. No handle is ever opened with the right to end a process or write to its memory.
- Never held: Windows and desktop processes, shells and terminals, security software, known anti-cheat and
  game services, the app the PC is busy with, PcTuner itself (by name and by process id), anything in another
  session, and anything Windows will not let PcTuner open (elevated or protected programs).
- A process is listed by name, but before it is stopped its name is read again from the opened handle. If the
  two disagree nothing is stopped.
- All or nothing: if one part cannot be opened or stopped, the parts already stopped are resumed.
- What is about to be stopped is written to `holds.json` first (process id and start time). If that write fails,
  nothing is stopped.
- A release that does not take (Windows refuses, or the resume fails) is not forgotten: the entry stays and is
  retried every second, by this collector or the next. After about a minute only an id that can no longer be
  opened at all is written off; a part that opens but will not resume is never given up on.
- Once the collector starts closing, no new hold is accepted, so one cannot land after the last release.
- Everything held is released when its time is up, when you bring it to the front, when the collector closes,
  and early in the start of a collector that follows one that died (after the sensors open, before the
  stores are read). That restart path rests on unit tests and a prototype; it was not run through the finished collector.
- `holds.json` can only ever cause a resume, never a stop, and only of a process whose id and start time match.
- An elevated collector refuses to hold anything, because the pipe would let ordinary programs stop elevated ones.

**Removing leftovers (the Recycle Bin path).** This is the one place PcTuner removes files, so it has the
same kind of rules as Hold:

- It lives in the dashboard only. The collector has no code for it and the pipe carries no command for it:
  nothing that arrives over the pipe is ever used as a path.
- One item the user picked, never pre-selected, never automatic, in two presses. The first is a dry run. The
  second does not trust what the first saw: it walks a folder first, then asks Windows afresh which processes run
  from it or have a module loaded from it, checks the reason it was listed still holds (no installed program's
  folder is it, inside it or holds it, unless that is a publisher folder of separate programs; no program's name
  ties it; nothing that exists points into it or a folder above it; nothing in it changed in 30 days; the
  shortcut's or Run value's target is still missing), and only then writes the log entry. If the log, or any of
  the sources these checks read, cannot be read or written, nothing is removed.
- Every path passes one guard (`PathGuard`) at the first press, at the second, and once more inside the
  Recycle Bin call. It refuses: anything that is not a plain full path on a drive letter (network and device
  forms, `\\?\`, forward slashes, `..`, alternate data streams, device names, 8.3 short names (a path must widen
  back to itself), paths of 260 characters or more); anything not on a fixed local drive, and `subst` drives;
  drive roots; the Windows
  folder and everything in it; PcTuner's own install and data folders and everything in them; the drive-level
  system folders; Store apps; at the top of every drive, by name, WindowsApps, WpSystem, XboxGames, `.GamingRoot`,
  Program Files, Program Files (x86), ProgramData, Windows and Hyper-V and everything in them (on the Windows
  drive, where Program Files and ProgramData are Windows' own known folders, those two are judged as known folders
  instead: items inside are an administrator's); the folders a drive's `.GamingRoot` names (where Xbox installs
  games) and everything in them; anything in or below a folder (under the drive's top) that holds a `.GamingRoot`,
  an `AppxManifest.xml` or a `MicrosoftGame.config` (an installed Store or Xbox game or app); Program Files, Program Files (x86), ProgramData, Users, every profile and its
  AppData, Local, Roaming, LocalLow, Desktop, Documents, Downloads, Pictures, Music, Videos, OneDrive and Saved
  Games, by their usual names and where Windows says they really are, and any folder that holds one of them;
  anything that is a link or junction or is reached through one (every folder from the drive root down is
  looked at); and anything a running process was started from or has loaded. Folders are compared by whole
  names, so `C:\Program Files2` is not `C:\Program Files`. A running program's files are matched by their text and
  by their folder's final path (`GetFinalPathNameByHandle`), so a module loaded through a junction, a `subst` drive
  or a short name is still found. The engine also refuses, from its walk of a folder: any link or junction inside
  (counted without entering them); an `AppxManifest.xml`, `MicrosoftGame.config` or `.GamingRoot` anywhere inside
  (an installed Store or Xbox game or app); a virtual machine's disk or configuration anywhere inside (`.vhd`,
  `.vhdx`, `.avhd`, `.avhdx`, `.vmcx`, `.vmrs`, `.vmgs`; such a file picked on its own is refused too); any folder
  inside that Windows would not let it read (the walk goes one folder at a time and counts each refusal, so an
  unreadable folder is never taken as empty); and a walk that could not finish within 10 seconds, since a link in
  the part not looked at cannot be ruled out.
- Files and folders only ever go to the Recycle Bin (`SHFileOperationW` with `FOF_ALLOWUNDO`). A drive without a
  Recycle Bin is refused before Windows is asked; for an item too large for the bin, or a bin set to size 0,
  Windows itself asks before deleting permanently (`FOF_WANTNUKEWARNING`), in front of the dashboard's window,
  which is passed as the owner. Afterwards PcTuner checks the item is gone and says if only part of a folder moved;
  it compares the drive's Recycle Bin (items and bytes, `SHQueryRecycleBinW`) before and after, and when the bin did
  not grow it records and says "removed permanently (you agreed to Windows' question)", never "in the Recycle Bin".
  The call is not timed out (Windows may still act after any time limit); the engine releases its lock while
  Windows works, and every other call meanwhile answers at once that a removal is in progress.
- Machine-wide items (services, scheduled tasks, HKLM values, uninstall entries, folders in Program Files and
  ProgramData, the all-users Start menu and desktop) are never acted on: PcTuner shows the manual step. The engine
  enforces this itself: it only recycles paths in the account's own folders, whatever the item it is handed says.
  It never runs an uninstaller.
- Processes are opened for limited query only; loaded modules are listed through a Toolhelp snapshot, which
  reads a process and never writes to it. Nothing is ever opened with the right to end a process.
- `cleanup.json` (dashboard is the only writer) holds full paths, so it shows your account folder. A removal's
  log line holds only the drive, the kind, file or folder, the size and the name of the last folder (the folder
  itself, or the one a file was in), never the full path; names have your profile folder, any `X:\Users\name`
  and your account name replaced. **Put back** only writes a name and a command, only into your
  own Run or RunOnce key (chosen by a fixed list, never by text from the file), only when no value of that name is
  there, and refuses entries with control characters. An edited log can therefore add a start-up value to your
  own Run key; any program running as you can already do that.

## What remains

- **Hold can be asked for by any program running as you**, through the pipe. Such a program could suspend
  your programs itself, so this gives it nothing new, but it is a second way in.
- **If the collector is killed or crashes hard while something is on hold, it stays frozen until PcTuner is
  started again.** Nothing restarts the collector by itself. Signing out or shutting down with a program on
  hold is not handled: Windows may close the frozen program, losing unsaved work in it.
- **Hold is proven only on test programs.** The refusal lists are names; a program nobody listed (a helper
  another app depends on) can be held, and that app may then hang until the release. Bringing a frozen
  window to the front to release it relies on a Windows call that was not tried on a real frozen window.
- **Metric files** (`metrics\*.pcm`) are opened, renamed and deleted without the link checks.
- **Drive maps** can be written by any program running as you: nothing proves a map came from a scan the
  dashboard started, so a well-formed but wrong map is believed until the next scan.
- **Leftover removal checks, then acts.** Between the last guard check and Windows moving the item, a program
  running as you could swap a folder for a junction or start a program from it; such a program could delete the
  files itself. Processes PcTuner cannot open (elevated or protected ones) are not looked into for loaded
  modules; the preview says how many there were. Windows may still move a file such a process has open (a move
  within a drive is a rename), so that case is not fully covered. Hard links look like ordinary files to the guard,
  and a module loaded through a symbolic link to a single file (not a folder) is matched by its text only. The
  "removed permanently" check compares the Recycle Bin's totals, so something else filling or emptying the bin at
  the same moment, or Windows dropping older items from a full bin to make room, can make it say the wrong one.
  The check for links inside a folder is the engine's (its walk), not the guard's; the drive map goes through
  the engine, so it gets it too. Folders in Program
  Files and ProgramData are left to an administrator, so whether an ordinary account could have recycled one was
  not tried. Removal has run in tests on pretend sources and on one file the test made; never on a real
  leftover.
- **Drive-map removal** (`CleanupEngine.PreviewPath` / `RemovePath`) takes any path the map shows, so it has its
  own rules instead of the finder's evidence: the guard (with a fresh list of running programs; on every drive it
  refuses Store and Xbox games and apps, Program Files, ProgramData, Windows and Hyper-V folders at the top, see
  above), then a refusal for folders every account shares on the Windows drive (Program Files, ProgramData, Public,
  the all-users Start menu and desktop, Windows: left to an administrator), for an installed program's folder or
  one holding it, for a virtual machine's disk, for anything a service, driver, scheduled task, start-up entry,
  shortcut or running program points at or into (every one of those sources must be readable), and from the walk
  of a folder: a link, a Store or Xbox install, a virtual machine's disk, a part that could not be read, or a walk
  longer than 10 seconds. Both presses read the item from the drive, never from the map; the second refuses if it
  is gone, has changed from file to folder, or is not what the first press measured (a folder's file count, size
  or newest change; a file's size or last change). Each removal is written to `cleanup.json` first as a drive-map
  item. Unlike a leftover, nothing checks that the item is old: you picked it, and it goes only to the Recycle
  Bin. Only uninstall entries say what is installed, and only these names and marker files say what is a Store or
  Xbox game or a virtual machine: a program installed by copying, a game from another store, or a virtual machine
  whose files are named otherwise (or are only an `.iso`) is not recognised as such. The map file is trusted only for the path to look at. The
  gated test that recycles a file it made through `RemovePath` was not run.

- **Anything running as you at normal rights** can still do everything in the first section. The server check
  compares a file path, not a signature; such a program can replace the file or write into the running
  process. It may also add its own end to the collector's pipe; the dashboard refuses that only because it
  runs from a different file.
- **The install folder.** If PcTuner is installed where you can write without a prompt, any program running
  as you can replace `PcTuner.Service.exe` or put a DLL beside it that gets loaded first. Only a protected
  install folder or a signed package closes this. PcTuner does not check signatures.
- **Timing.** Link and folder checks look once, just before use; a program running as you could swap a file
  for a link in between. Hard links look like ordinary files. Folders above the data folder are not examined.
- **History files** (`history\*.jsonl`) and the logs are written directly; the link checks do not cover them.
- **Not tried:** a second user account, a real browser sandbox (a low-integrity copy of the test's own
  identity stood in), a mapped network drive, an elevated collector, the pipe carrying on without its integrity label when Windows refuses one. Network refusal was tried through
  `\\localhost` only.
- **Denying the NETWORK group** on the pipe changed nothing in testing; refusing remote clients is what works.
- **Availability.** A program running as you can still fill the 8 places, hold the pipe name first, or damage
  the files. PcTuner logs it and carries on without; it recovers only when that program stops.
- **Stricter undo has a price.** If a later version changes what a fix sets, entries logged by an older
  version are refused and must be put back by hand.

## Sound and device watch, and step-by-step fixes (added 2026-12-21)

This section covers two later additions. Nothing above is changed by them.

- **Rights.** Both run as you, at normal rights. The watch reads: the default sound devices, their level,
  mute and volume, the audio sessions on the default output, the state of two Windows services, and
  Windows' reports of USB devices and power changes. It writes nothing but its own journal.
- **The silent test stream.** To tell a device that is listed from one that plays, PcTuner opens a
  shared-mode stream of silence on the default output for under a second and reads its position. The
  collector does this only after a cheaper sign, at most once in 2 minutes, and never on an idle device;
  the dashboard does it when you open the sound fix and when you press "check again" in it. It never opens a device
  exclusively, never records from a microphone, and never changes a volume, a default device or a setting.
- **Device names** can identify a person. They are shown on screen only. `devices.json`,
  `guided-fixes.json`, `collector.log` and `dashboard.log` carry the device's class and a six-character
  code derived from its Windows id.
- **Step-by-step fixes change nothing.** The steps are instructions for the person. An "Open" button
  starts one of a fixed list of Windows pages built into the program: a `ms-settings:` address, or
  `control.exe` or `mmc.exe` by full path in the Windows system folder with a fixed argument. The list of
  fixes is compiled into the program and names pages by id; it cannot name a program, a path or an
  argument. Steps that need administrator rights are described, never performed, and PcTuner never asks
  for elevation.
- **Files as input.** `devices.json` and `guided-fixes.json` are read like the other data files: size
  limits, a schema number, and every field cleaned on the way in (ids held to letters, digits and
  hyphens; texts cut short). The worst a program running as you can do by editing them is make the panel
  say the wrong step helped last time.
- **Not tried.** A real sound failure, a real USB removal, an audio service that stops answering. The
  time limits around calls into the audio service are tested with fakes only.
