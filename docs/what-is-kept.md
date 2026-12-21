# What is kept

Every file PcTuner writes, what is in it and for how long. All of it stays on the PC.

[Back to the documentation index](README.md) · [Project README](../README.md)

## What is kept

Everything is in `%LOCALAPPDATA%\PcTuner` (or the folder named by the `PCTUNER_DATA` environment variable).

| File | Written by | Holds | Kept |
|---|---|---|---|
| `health.json` | collector | faults seen, with counts by day | 45 days |
| `ledger.json` | collector | per program: what it was caught doing, when, how long; and its usual range of CPU, memory and writing | 90 days |
| `spikes.json` | collector | spikes: when, how long, which reading, peak and usual level, the programs whose use rose with it (file names), drivers' share | 7 days, the newest 300 |
| `devices.json` | collector | the device journal: when a sound device went away or came back, a USB device reconnected, an audio service stopped or a sound test was made; the class of device ("USB speakers") and a six-character code derived from its Windows id, **never its name**; whether sound was playing, the heavy app running (file name), and for sound problems the output level of the three minutes before | 30 days, the newest 400 |
| `history\<day>.jsonl` | collector | one line a minute: CPU, GPU, memory, commit, GPU temperature, busiest thread | 30 days |
| `history\sessions.json` | collector | play sessions with their averages and findings | the newest 200 |
| `metrics\<day>.pcm` | collector | every figure, a point a minute (binary, checksummed per record) | 8 days, 4 MB a day at most |
| `watches.json` | collector | timed watches and their reports | the newest reports |
| `alerts.json` | collector | your alert rules | |
| `holds.json` | collector | what is on hold (process id, start time, name), written before anything is stopped | until released |
| `fixes.json` | dashboard | every change made, with the value before | the newest 200 |
| `guided-fixes.json` | dashboard | every guided fix that was walked: which fix, the steps tried, the step that helped, whether that was the check's finding or your word, and what the checks read ("output: USB speakers; test stream: Flowing; level 0.2100"). No device names | the newest 200 |
| `cleanup.json` | dashboard | every removal: what, where (full path or Run value), size, when, the evidence shown, the outcome; a removed Run value's name and command so it can be put back. Paths include your account folder | the newest 500; removed Run values are kept until put back |
| `settings.json` | dashboard | motion preference, and what Customize sets | |
| `drives\<letter>.map` | the scan process (`PcTuner.Service --scan`) | a map of one drive: every folder's name, sizes, counts and newest change, and its largest files (up to 30) by name | until that drive is scanned again; at most 64 MB |

Each JSON file is written to a new file, flushed, and swapped in, keeping the previous one as `.bak`; it
carries a version and a SHA-256 of its contents. A file that fails its checksum is set aside as
`.damaged-<time>` and the backup is used; a file from a newer build is left alone and nothing is saved over
it. Each file has one writer. Program names are file names only: no command lines, no paths, and account
names are scrubbed from event text. A `health.json` from before this layout is read and converted, and one copy of it is kept as
`health.json.old-layout`, because an older build cannot read the new layout (it would start an empty
journal). Likewise a `ledger.json` that holds a "repeated bursts in the background" note cannot be read by
a build from before spikes: that build sets it aside and falls back to the `.bak` copy, or to an empty record. A crash can lose the minute in progress, up to 5 minutes of a session
and up to 10 minutes of usual-range learning.

A drive map is binary, not JSON: a magic number, a layout number and a SHA-256, then the drive's facts and
its folders. It is written to a new file, flushed and swapped in like the others, but no `.bak` is kept (a
map is a copy of what is on the drive; scanning again replaces it). A damaged, cut-short, oversized or newer
map is not used and the page says why. Unlike the other files, a map holds paths: folder and file names,
including the account name in `C:\Users\<name>`. It never leaves the PC and is never written to a log.

Checked: 94 storage tests (torn files, wrong checksums, newer versions, times in four time-zone offsets, non-ASCII names),
and four live runs of one to two minutes in a scratch folder, after which the files were present and the next
start read them back; one of them started from a November `health.json` and converted it. Not checked: a real power cut, a run of days, and the real `%LOCALAPPDATA%` folder
(the development tool sees a private copy of it, see Logs under [Robustness](how-it-works.md#robustness)).
