# Sound and device watch, and step-by-step fixes: design (2026-12-21)

The owner's report: PcTuner did not notice the audio engine stopping completely, which only unplugging the
audio interface and plugging it back in cured. And: for the problems it notices, suggest a fix to follow
along with, and see whether it fixed the error.

The fault could not be reproduced and must not be simulated on the development PC (the owner's call audio
runs through that chain). So the design goal is two things at once: flag the signs that such a fault ought
to produce, and record enough around them that the first real occurrence shows what it actually looks like.

User-facing descriptions: [device-watch.md](../device-watch.md), [guided-fixes.md](../guided-fixes.md).

## What was measured on the development PC before designing

All unelevated, all read-only, from a scratch console project.

Usable:

- **Device enumeration** (`IMMDeviceEnumerator`, hand-written COM interop, no package): 71 endpoints in
  8 to 10 ms. Too dear for every second, fine on change. The default endpoint alone is cheap.
- **Endpoint level** (`IAudioMeterInformation::GetPeakValue`): 92 to 139 µs a read. Cheap enough for 1 Hz.
- **Service state** (`QueryServiceStatus` on Audiosrv and AudioEndpointBuilder): 30 to 195 µs, allowed.
- **Sessions on the default endpoint only**: about 1.9 ms. Used only just before a stream test.
- **A silent shared-mode stream** (`IAudioClient::Initialize`, `IAudioClock::GetPosition`): accepted, and
  the position advanced 24.7, 86.6, 149.5, 200 ms. This is the only signal that separates "listed" from
  "plays". Inaudible. It ran twice on the real output during probing.
- **Registration calls** all returned success: `RegisterEndpointNotificationCallback`,
  `CM_Register_Notification` (USB device interface class), `PowerSettingRegisterNotification` (display
  state; its first callback arrived at once), `PowerRegisterSuspendResumeNotification`.

Not usable, or not as hoped:

- **"A session is active and the level is zero"** as a stall sign: one program on this PC keeps a session
  open at a level of exactly 0 all the time, and a voice app idles at about 0.001. Alone it would be
  flagged constantly.
- **Sessions on every endpoint with process lookups**: about 31 ms a pass. Dropped.
- **The endpoint's "enumerator name"** is not a clean bus name here; the interface's driver reports a
  vendor string that contains "USB". The kind is read with "contains USB", not "equals USB".
- **No notification payload was ever seen.** In 12 s of listening nothing changed, and nothing may be
  unplugged. The handlers for device, USB and power events are written from the documentation.
- The default output is the interface's own speakers endpoint, not the mixer program's virtual device. So
  watching the default endpoint watches the hardware, which is where the reported fault was cured.

## Design

**Cheap trigger, strong confirm.** Each second: one level read on the default output (and input). When
sound was playing and the level then reads exactly zero, stays exactly the same, or cannot be read, for 8 s,
one stream test is requested: at most one in 2 minutes, only if another program has sound open on the
device, never on an idle device. Stalled position → warning. Stream refused or no answer → info ("Sound may
have stopped"). Flowing → nothing. No stream is ever kept open.

**One abandonable thread.** All calls into the audio service are made on one background thread at below
normal priority. The collector's sample only takes the newest reading. If that thread stops producing
readings for 6 s, that is recorded as a sign of its own ("the audio service did not answer"): a broken
audio service is exactly when its calls hang, and the collector must not hang with it.

**Pure logic, fake source.** `DeviceWatch` takes readings and raw events from an `ISoundSource` and a clock.
Everything that decides anything is in it and is tested with a fake source: lanes for output and input,
"changed" against "lost" (the old device still present means the person switched), a 3 s settle before a
loss is judged, quiet windows (120 s after start, 90 s after resume, 30 s around the display turning off
or on), counting drops in a window, a 10 minute hold after a problem ends, and a give-up time.

**Black box.** The last 180 s of levels are kept in memory and written into the journal entry of any sound
problem. This is the part meant for the first real failure.

**Identity without names.** A device is a class plus a six-hex code from a SHA-256 of its Windows id.
Names go to the screen only; `devices.json` and the logs never hold one.

**Findings through the existing rules engine.** Five rule ids (`sound-device-lost`,
`sound-output-stalled`, `sound-engine-stopped`, `sound-device-flapping`, `device-reconnecting`), thresholds
in `rules.json`, `"deviceWatch": false` to turn it off. `Snapshot.Sound` is an added, optional block.

**Guided fixes.** A catalog in JSON embedded in Core; a fixed list of pages a step may open; a registry of
checks, each a pure function from readings to "fixed / still happening / cannot tell yet"; a session state
machine that performs nothing; a history file written by the dashboard. The sound check takes one live
look (services, default devices, one stream test of up to a second, the level over a second) on a thread
with a 6 s limit.

## Choices worth questioning

- **The live sound check runs in the dashboard**, not in the collector through a pipe command. Simpler,
  and it works when the collector is the thing in trouble; the price is a second place that talks to Core
  Audio, and the dashboard briefly showing in the volume mixer.
- **Only the default devices.** A fault on a non-default device is invisible.
- **No stream test on the capture side.** It would mean recording from the microphone, even briefly.
- **The existing Health check for device reconnects** (from the setup log) is left as it is; the two can
  both speak about the same flaky device.
- **Thresholds are reasoned, not calibrated.** Nothing was replayed against past events.

## Cost

`--dump 30`, same binary, interleaved, three runs each. Watch off: median 20.56, 21.45, 21.75 ms a sample,
0.332, 0.308, 0.338 % CPU. Watch on: 19.01, 18.79, 21.60 ms, 0.315, 0.294, 0.322 %. No measurable rise.

## Not verified

- Any real failure of any kind. The stall sign in particular is a hypothesis about a fault never observed.
- The payload parsing of USB, endpoint and power notifications.
- Behaviour while the audio service is really hung.
- The sound fix walked through during a real failure.

## Review, 21 December 2026

A second pass by someone who did not write the code. What was checked, what was changed, what still stands.

**The interop was read against the Windows headers** (interface ids, the order of every method, the
PROPVARIANT and notification structures, the power and device-notification callbacks) and no fault was
found. The calls are made from a thread in the multithreaded apartment, so no message pump is needed for
callbacks. Whether the device-change callback (`IMMNotificationClient`) is ever delivered still could not
be shown, because nothing may be unplugged here; registration returns success, and that is all that is
known.

**So the watch no longer depends on it.** Before, a default device that changed with no "gone" report was
taken for a person choosing another device and only written down: without the report, a device that dropped
out while Windows had a fallback would never have been flagged. Now, when the default changes, the source
asks Windows directly whether the previous device is still usable (`IMMDevice::GetState`, 0.12 ms) and
notes it as gone if not. Asked of the real default devices, the answer was "usable"; of a well-formed id
that does not exist, "not usable"; of nonsense, "cannot tell", which changes nothing.

**Found by reading, confirmed by tests that failed before the fix:**

- A sign that the audio service did not answer could stay up for good: it is judged three seconds after it
  is noticed, and if the service had answered again by then, nothing later ended it.
- A measured stall never ended if it could no longer be tested (the playing program closed its sound, or
  the device was unplugged, which is the very thing the walk tells the person to do). It stayed "still the
  case" and asked for a session count every 30 s for ever. It now ends, says that it was not tested again,
  and goes after the hold time. `SoundProblem.Flowed` (an added field) tells the two endings apart.
- If the watch's own thread stopped after an error, the watch read that as "the audio service does not
  answer" and flagged it. It now says the watch is not running and flags nothing.

**Changed on judgement:**

- The stream test now gives the position a second to move, not 0.4 s. It still ends at the first look
  (50 ms) when the position has moved, so a healthy device pays nothing and a slow starter is not called
  stalled.
- The session moving to or from a remote screen opens a 30 s quiet window (one flag read a second). Not
  tried: no remote session was made.
- "Check again" against an audio service that hangs used to leave one stuck thread behind for every press;
  now one at most.
- The catalog of fixes is read with a fallback (unreadable: no fix offered; one unwalkable fix: left out),
  so a mistake in it cannot stop the dashboard from starting. The console and control-panel files a step
  may open are named by full path and started in the system folder.
- "The finding is not in the list" is no longer taken as "fixed" when no readings have arrived for 15 s.

**Looked for and not found:** a way for the stream test to be heard, to change a format or to take
exclusive mode (shared mode, the device's own mix format, a buffer flagged silent, stopped and released at
once); a way for a step or an "Open" button to start anything but the ten listed pages; a device name in
`devices.json`, `guided-fixes.json` or a log line.

**Still open, and not fixable from here:**

- A step done just as a finding happened to clear by itself is credited with fixing it.
- A program that plays a constant tone (the level is identical second after second) costs one stream test.
- A program that takes the device past Windows' mixer (ASIO, exclusive mode) while another was playing
  through Windows may be reported as that other program's sound stopping. For that program it did stop,
  but the wording does not say why.
- Bluetooth headsets changing mode, display audio on a monitor switched off at its own button, and a
  remote session have not been tried. Nor has anything with sound actually playing: every live run so far
  was on a PC where nothing was.

Cost, measured again with the watch on and off (three interleaved 60-sample runs each): about 0.01 points of
CPU and 6 MB, and no change in the audio engine's own processor time. The figures are in
[device-watch.md](../device-watch.md#cost).
