# Spikes, drive map, live writes and leftovers: design (2026-12-15)

The owner asked for four things, all for one purpose: make the PC perform as well as it can without PcTuner
itself costing anything noticeable.

1. **Leftovers:** find what uninstalled or unwanted programs leave behind (files, folders, registry entries,
   services, scheduled tasks, start-up entries, processes still running from them) and offer to remove
   the files.
2. **Spikes:** say why the processor, one core or the graphics card spiked at a given moment, and which
   program it was tied to.
3. **Drive map:** a WizTree-like map of a drive, scanned only when asked, stored so it is not rescanned,
   browsable like a file explorer with guardrails. A rescan is started by hand (on the page or in settings).
4. **Live writes:** what is being written to the drives right now, as far as Windows allows without
   administrator rights.

## What was measured on the development PC before designing (Ryzen 7 3700X, 970 EVO C:, 2 TB and 12 TB HDDs)

- **No kernel file trace.** Enabling Microsoft-Windows-Kernel-File in a real-time session as this user
  (a member of Performance Log Users) returned error 5. So "which process wrote which file" is not
  available unelevated. Do not try to get it another way.
- **The NTFS change journal is readable unelevated** through a handle on the volume's root folder
  (`CreateFileW("C:\\", FILE_TRAVERSE|FILE_READ_ATTRIBUTES|SYNCHRONIZE, share all, OPEN_EXISTING,
  FILE_FLAG_BACKUP_SEMANTICS)`), with `FSCTL_QUERY_USN_JOURNAL` (0x900f4) and
  `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` (0x903ab). `FSCTL_READ_USN_JOURNAL` (0x900bb) is refused (5).
  The unprivileged read returns **records with empty names** (V2 records, 60-byte header). Each record has
  the file reference number (offset 8), parent reference (16), timestamp (32), reason (40).
  Names are resolved with `OpenFileById(rootHandle, FILE_ID_DESCRIPTOR{size 24, type 0, id})` with access
  `FILE_READ_ATTRIBUTES` (0x80) and flags `FILE_FLAG_BACKUP_SEMANTICS|FILE_FLAG_OPEN_REPARSE_POINT`, then
  `GetFinalPathNameByHandleW`. In 15 s on C: there were 188 records for 45 files; 26 resolved, 19 were
  already gone (temp files), in 7 ms total. Reading the whole 40 MB journal (373k records) took 145 ms.
  Start reading from the `NextUsn` the query returns, never from a computed offset (StartUsn must be a
  real record boundary).
- **Restart Manager** (`RmStartSession`/`RmRegisterResources`/`RmGetList`) can name the program that has a
  file open, sometimes (Chrome's temp file: yes; most log files: nobody, because they are opened and
  closed). 12 to 65 ms a file: only on demand, for one file the user clicks.
- **Scanning a drive unelevated** with `GetFileInformationByHandleEx(FileIdBothDirectoryInfo=10?)`
  (class 10 = FileFullDirectoryInfo was used in the probe; entries carry size at +40, allocation at +48,
  attributes at +56, name length at +60, name at +104 for FileIdBothDirectoryInfo... see the probe; use
  `FileFullDirectoryInfo` (class 14) or `FileIdBothDirectoryInfo` (class 10) and verify offsets against the
  Windows SDK, do not trust these notes):
  - C: (1 TB NVMe, 1.7 million files, 379k folders): 56 s on one thread, 54 s of CPU; 4 threads were slower
    (100 s). 612 folders refused.
  - W: (2 TB HDD, 170k files): 1.2 s warm. P: (12 TB HDD, 410k files reached): not finished in 120 s, but
    only 10 s of CPU: it is disk-bound.
  - WizTree is faster because it reads the MFT directly, which needs an administrator. PcTuner does not.
    Say so in the app.

## Rules that hold for all four

- PcTuner stays unelevated. Nothing here asks for administrator rights.
- **Cost.** Nothing new runs every second except the spike detector, which works on data the collector
  already has (the per-process list before trimming, per-core load, GPU per process). The change journal
  is read only while the Storage page is on screen. A drive is scanned only when the user asks, in a
  separate short-lived process at idle priority with background I/O, which writes the map and exits.
- **Removal is the dashboard's, never the collector's.** The pipe stays read-only for files: `security.md`
  promises nothing in a command is used as a path. Removing happens in the dashboard process, as the
  existing fixes do, after the user presses twice.
- **Recycle Bin only**, never a permanent delete. Use `SHFileOperationW` with `FOF_ALLOWUNDO |
  FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_NOERRORUI | FOF_SILENT` so that Windows itself asks
  before anything would be deleted permanently (a volume with no Recycle Bin, or an item too large).
  Then check the item is gone and log it.
- **Refused outright** (in code, tested): anything under the Windows folder; the roots of Program Files,
  Program Files (x86), ProgramData, Users, a user profile, AppData, AppData\Local, AppData\Roaming,
  AppData\LocalLow, Desktop, Documents, Downloads, Pictures, Music, Videos, OneDrive, and any drive root;
  PcTuner's own folder and data folder; links and junctions (reparse points) and anything reached through
  one; anything not on a fixed local drive; anything a running process was started from or has loaded from
  (checked at the second press, not only the first); paths with `..`, device or `\\?\` forms, or alternate
  data streams.
- **Never pre-selected, never automatic.** Every removal is one item the user picked, shown with its full
  path, size, last change and the evidence, pressed twice. The second press re-checks everything.
- **Words.** The app never says "malicious", "virus", "junk" or "bloat". It shows facts: "no uninstall entry
  names this folder", "the program this service starts is missing", "Defender reported ...". A program's
  saved games and settings live in AppData too, and the evidence must say that before anything under
  AppData or Documents is removed.
- **Privacy.** Paths are now stored (drive maps, the removal log). Account names in paths are shown to the
  user but never logged to `dashboard.log`/`collector.log` (replace the profile folder with `%USERPROFILE%`
  in log lines). Update the "What is kept" table in README and `docs/security.md`.
- **Tests on fakes only.** Never remove anything real on the development PC. Sources (registry, services,
  tasks, file system, processes) sit behind interfaces with pretend implementations, as `FakeFixTarget`
  does for fixes. The real Recycle Bin path may be tested only on folders the test created itself in a
  temp folder.
- Nothing is pushed. No new NuGet packages.

## 1. Spikes (collector)

- A `SpikeWatch` sees every sample: total CPU, each logical processor, each GPU's load, and every process
  (`snapshot.AllProcesses` before trimming, with CPU %, GPU % and creation time), plus DPC and interrupt
  share.
- It keeps a short rolling baseline (about 30 s) per signal. A spike starts when a signal rises well above
  its baseline (for example total CPU +20 points and above 50%, one core above 90% with its baseline below
  50%, GPU +25 points and above 60%), and ends when it falls back. Thresholds go in `RuleSettings`
  (rules.json) with defaults.
- For each spike it records: when, how long, which signal (CPU total / core N / GPU), peak, baseline, and
  the **programs whose use rose the most** over their own baseline during it (grouped by program name, top
  5, with their rise), whether each was in focus, newly started during the spike, or a background program;
  and the drivers' share (DPC + interrupt) when it rose. If no program explains at least half of the rise,
  it says so ("no program accounts for most of it; drivers took X%").
- Windows does not say which program ran on which core without an administrator trace, so a core spike
  lists the programs that rose at that moment, and says that it cannot tie them to the core.
- Kept in `spikes.json` (SafeFile, collector is the only writer), at most 300 spikes and 7 days.
  Merges repeats (the same program causing the same kind of spike within a minute is one entry with a
  count). Sent to the dashboard as `Snapshot.Spikes` when it changes and now and then (like the ledger).
- A program that causes repeated spikes in the background also gets a note on its record (Ledger), using
  an existing or new OffenceKind ("background bursts").

## 2. Drive map (scanner child process + dashboard)

- `PcTuner.Service.exe --scan C: --out <data folder>\drives\C.map`: one thread, process priority Idle and
  `PROCESS_MODE_BACKGROUND_BEGIN` for I/O. Walks with directory handles (`FILE_FLAG_BACKUP_SEMANTICS`,
  does not follow reparse points: a junction or symlink is listed as a link of size 0 and not entered).
  Writes progress lines to stdout ("folders N files N bytes N") so the dashboard can show progress, and
  can be cancelled by the dashboard (it ends the child it started, by its own process id).
- The map stores every folder (name, parent, total size, allocated size, file count, newest change) and,
  per folder, its largest files up to a cap (for example 30) plus a "N smaller files, X bytes" remainder.
  Binary or compact JSON; a version and a checksum; written to a new file and swapped in. Size cap so a
  map never exceeds about 64 MB. A map stores when it was made and how long it took.
- The dashboard reads the stored map; it is never rescanned automatically. "Scan again" on the page and a
  "Rescan drives" entry in settings start a new scan.
- **Page:** a squarified treemap of the drive (folders as blocks sized by bytes, coloured by kind or by
  age), a breadcrumb, a list of the largest items in the current folder, click to go into a folder,
  right-click or a side panel for: open in Explorer (`explorer.exe /select,"path"` started by full path,
  arguments quoted), copy path, and "Move to Recycle Bin…" under the guardrails above.
  The map can be out of date: before any removal the item is read again from disk.

## 3. Live writes (dashboard, Storage page only)

- While the Storage page is shown, every 2 s, read each local NTFS drive's change journal from where it
  last stopped, resolve up to about 200 new file ids per tick to paths (skip ids already resolved,
  remember gone ones), and keep the last few minutes: file path, change kinds (created, written, renamed,
  deleted), how many changes, bytes when known (the journal has no byte counts; use the file's size).
- Beside it, from the snapshot already received each second: which programs are writing how much
  (`ProcessInfo.WriteBytesPerSec` by program) and each disk's write rate. **Say plainly that the two lists
  are not joined**: Windows does not tell an unelevated program which program wrote which file. On a click,
  "Who has it open?" asks Restart Manager for that one file.
- Stops reading the moment the page is left or the window is minimised.

## 4. Leftovers (dashboard, Storage page "Leftovers" section)

- Scanned when the user asks, in the dashboard on a background thread at low priority.
- **Sources** (each behind an interface, with a real Windows implementation and a pretend one):
  - installed programs: the Uninstall keys under HKLM (64- and 32-bit views) and HKCU: display name,
    publisher, install location, uninstall string, install date;
  - folders under Program Files, Program Files (x86), ProgramData, AppData\Roaming, AppData\Local,
    AppData\LocalLow, and the Start menu folders, top level and one level down under a publisher folder;
  - services (`EnumServicesStatusEx` + `QueryServiceConfig`, read only) and their image paths;
  - scheduled tasks (read the XML under `C:\Windows\System32\Tasks` where readable, or the Task Scheduler
    COM API read-only) and their actions;
  - start-up entries (HKCU/HKLM Run and RunOnce, the Startup folders);
  - shortcuts (.lnk) in the Start menu and on the desktop and their targets;
  - running processes and where their executable is (`QueryFullProcessImageName`), including those whose
    file has been deleted or that run from a folder found as a leftover.
- **What counts as a leftover, with evidence:**
  - a program folder no uninstall entry names (by install location, display name or publisher, compared
    with normalised names), with its size and how long since anything in it changed;
  - a service, scheduled task, start-up entry or shortcut whose target file is missing;
  - an uninstall entry whose install location or uninstaller is missing (a broken entry);
  - a running process whose file is gone, or that runs from a leftover folder.
  - Known Windows and driver folders are never reported (an allow list: Microsoft, Windows*, Common Files,
    WindowsApps, Package Cache, NVIDIA Corporation shared parts, etc.). False positives are worse than
    misses here.
- **"Remove a program completely":** the user types or picks a program name; PcTuner lists every trace it
  can find for it (uninstall entry, folders, services, tasks, start-up entries, shortcuts, running
  processes), and offers "Open Windows' Installed apps" (`ms-settings:appsfeatures`) to uninstall it first.
  It does not run uninstallers itself.
- **What can be removed by PcTuner:** files and folders (to the Recycle Bin, under the guardrails), HKCU Run
  values and Startup-folder shortcuts whose target is missing (the value and its data are written to the
  removal log first and can be put back), and broken shortcuts (to the Recycle Bin). Services, scheduled
  tasks, HKLM keys and machine-wide items need an administrator: PcTuner shows the exact manual step and
  does not do them.
- Every removal goes to `cleanup.json` (SafeFile, dashboard is the only writer): what, where, size, when,
  evidence, outcome; "Put back" for registry values; for files, "Open Recycle Bin".
