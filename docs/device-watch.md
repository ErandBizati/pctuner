# Sound and device watch

PcTuner's collector watches the sound devices Windows is using and the USB devices that come and go, keeps
a small journal of what happened, and raises a finding when sound looks broken or a device keeps dropping
out. Each of these findings has a [step-by-step fix](guided-fixes.md).

**Read this first.** PcTuner records and flags these signs; it has not yet caught a real sound failure on
the development PC. Every rule below is tested against fakes, and the watcher ran on the real PC (idle, nothing playing) without a
false finding, but the fault it was built for (sound stops, the device is still listed, and only unplugging
it brings sound back) has not happened while it was watching. Until it has, treat the "stalled" finding as a
well-reasoned guess about what that fault looks like from the PC, and the journal as the thing that will
show what it really looks like.

## What it watches

| Thing | How | When |
|---|---|---|
| The default output and input device | Windows Core Audio (`IMMDeviceEnumerator`); re-read every 10 s, and sooner when Windows reports a change | every 10 s at the latest |
| Whether sound is going out | the output's level meter (one read, about 0.1 ms) | once a second |
| The output's mute and volume | `IAudioEndpointVolume`, read only | every 5 s |
| Whether another program has sound open | the audio sessions on the default output only | only just before a stream test |
| Windows Audio and Audio Endpoint Builder services | `QueryServiceStatus` (read only) | every 5 s |
| The audio engine process (`audiodg`) | its process id among the processes PcTuner already lists | once a second |
| USB devices arriving and leaving | `CM_Register_Notification` on the USB device class | when Windows reports it |
| Sleep, resume, display off and on | Windows power notifications | when Windows reports it |
| The session moving to or from a remote screen (Remote Desktop) | one flag read (`SM_REMOTESESSION`) | once a second |

Only the two default devices are watched. A second sound card that is not the default is not.

**It polls; it does not depend on Windows' reports.** Registering for Windows' device-change reports
succeeds, but no such report has ever been seen arriving on the development PC, because nothing was
unplugged while it was watching. So the watch does not rely on them: it re-reads the default devices every
10 s, and when the default has changed it asks Windows directly whether the previous device is still usable.
A device that drops out is therefore noticed within about 10 s even if no report ever arrives; a report, if
it does arrive, only makes that sooner.

## What it flags

| Finding | Meaning | Severity |
|---|---|---|
| The sound output (or microphone) went away while it was in use | the default device disappeared while sound was playing and did not return within a few seconds | warning |
| The sound output (or microphone) keeps dropping out | it left and returned 3 times in 10 minutes | warning if in use, else info |
| A Windows audio service is not running | Windows Audio or Audio Endpoint Builder stopped for 10 s | warning |
| The Windows audio engine restarted while sound was playing | `audiodg` ended or was replaced mid-playback | warning |
| The sound device has stopped taking audio | see the next section | warning |
| Sound may have stopped | the weak form of the same sign, not confirmed | info |
| A USB (audio) device keeps reconnecting | the same device left and returned 3 times in 30 minutes, or on 3 occasions in 7 days | info |

Titles never name the device; the evidence line does, on screen only.

### "The device is still there but nothing plays"

This is the fault the watch was written for. From the PC it is hard to see, because nothing is reported:
the device stays in the list, the services run, no error is logged.

The watch uses a cheap sign and then a strong one:

1. **Cheap sign, every second.** Sound was going out, and then the output's level reads exactly zero for
   8 s; or the level stays at exactly one value for 8 s; or the level cannot be read for 8 s.
2. **Strong sign, only then.** If another program still has sound open on the device, PcTuner opens a
   silent shared-mode stream on it and watches whether the device's play position moves. On a device that
   is playing, the position has moved at the first look, 50 ms in, and the stream is closed; a device is
   only called "listed and not playing" when it took the stream and its position stayed still for a whole
   second. The stream is shared mode in the device's own format: nothing is reconfigured, no other
   program's sound is interrupted, and what it plays is silence. This runs at most once every 2 minutes
   and never unless the cheap sign has fired. An idle device is left alone, so the test never wakes one.
   No stream is kept open.

   While a stall is flagged, the test is repeated every 30 s to see whether it has ended. It ends when a
   later stream moves, and also when it can no longer be tested (the program that was playing closed its
   sound, or the device was unplugged); the finding then says which, and goes after 10 minutes.

If the stream test says the position does not move, the finding is the warning. If the stream could not be
opened at all, or the audio service did not answer for 6 s, the finding is the info one, "Sound may have
stopped": a sign that could not be checked further. If another program holds the device for itself
(exclusive mode), the test cannot run and nothing is flagged.

What this cannot tell:

- A program that is simply silent for 8 s (a paused video with the tab still open) trips the cheap sign.
  The stream test then says "flowing" and nothing is flagged, at the cost of one short test.
- Sound that reaches the device and is lost after it (an amplifier that is off, a broken cable to the
  speakers) looks perfect from the PC.
- A fault in a mixer program that sits between your apps and the device only shows if it makes the Windows
  default device stall. If the default device is fine and the mixer's own engine has stopped, PcTuner sees
  silence and a healthy device.
- Programs that drive the device directly, past Windows' shared mixer (ASIO, or WASAPI exclusive mode),
  are invisible to the level meter. If one holds the device for itself the test cannot run; and a program
  that takes the device over while another was playing through Windows will look like that other
  program's sound stopping, because for that program it did.
- A Bluetooth headset switching between its music and its call mode has not been tried.
- The microphone side has no stream test. A microphone that is listed and delivers nothing is not flagged.

## Not flagging the ordinary

Devices come and go for ordinary reasons, and the watch stays quiet through them: the first 120 s after
the collector starts, 90 s after the PC resumes from sleep, 30 s after the display turns off or on
(monitor speakers leave with the display), and 30 s after the session moves to or from a remote screen
(Remote Desktop swaps every sound device for its own; this one is written from the documentation and has
not been tried). Events in those windows are written to the journal, marked as not counted. A change of default device that you make yourself, with the old device still present, is a
change and not a loss. A device that returns within 3 s is not judged at all. A problem that has ended
stays on the list for 10 minutes so that it can be seen, then goes.

All of these numbers are in `rules.json` (`deviceWatch`, `deviceQuiet…`, `sound…`, `usb…`).
`"deviceWatch": false` turns the whole thing off.

## The journal

`devices.json` in PcTuner's data folder holds up to 400 entries for 30 days: the time, the kind of event,
what class of device it was, whether sound was playing, the app in focus, how long the device was away,
and, for sound problems, the output level of the last three minutes before it. That last part is the black
box: when the real fault does happen, it shows what the level did in the seconds before.

## Privacy

Device names often contain a person's name or a phone model. They are shown on your screen and nowhere
else. The journal and the logs identify a device by its class ("USB speakers") and a six-character code
derived from its Windows id; the name is never written to a file. Nothing leaves the PC.

## Cost

Measured on the development PC with `PcTuner.Service.exe --dump 60`, same build, three runs each,
interleaved, the watch switched off with `"deviceWatch": false` for one set. The desktop was in ordinary
use (a browser, chat apps) and nothing was playing.

| | Watch off | Watch on |
|---|---|---|
| Median time for one sample | 18.8, 20.2, 19.6 ms | 20.5, 20.3, 20.4 ms |
| Collector CPU, share of all threads (its own readout, mean) | 0.244, 0.238, 0.230 % | 0.255, 0.253, 0.244 % |
| Collector working set | 94 to 95 MB | 100 to 101 MB |
| Processor time used by the Windows audio engine (`audiodg`) during the 63 s run | 2.13, 2.42, 2.47 s | 2.16, 2.59, 2.19 s |

So the watch costs about a hundredth of a percent of the processor and about 6 MB, and the once-a-second
level read does not make the Windows audio engine work harder: its processor time was the same with the
watch on and off, within the spread between runs (it is busy on this PC either way, because a mixer program
keeps it running). One level read takes about 0.11 ms, and asking whether a device is still usable about
0.12 ms. Reading the microphone's level did not count as using the microphone: Windows' own list of
programs that used it gained no entry.

Not measured: the same with sound playing, and what one stream test costs the audio engine (it lasts 50 ms
on a healthy device and at most a second).

The watch works on a thread of its own, so a sound service that stops answering cannot hold up the
collector; "no answer" is itself recorded as a sign. If that thread stops for a reason of its own, the
dashboard is told the watch is not running, and nothing is flagged on its behalf.

After a stream test, Windows may list PcTuner's collector in the volume mixer for a while. It plays
silence only, and only for the test.

## What has and has not been seen working

Seen on the development PC: listing the devices, reading the level, reading the services, registering for
device, USB and power notifications, the silent stream test on a healthy device (its position advances),
and two runs of about five minutes each in which the watch reported the two default devices and raised no
finding. Nothing was playing during those runs, so the "sound was playing and then went silent" sign was
never armed in them: they show that an idle PC is not flagged, not that a busy one is not.

Not seen: any real device loss, USB removal, audio service stop or stalled device. The notification
handlers for those are written from the Windows documentation and tested with fakes; their payloads have
never arrived for real, which is why the watch polls as well (see above). The poll's own question, "is this
device still usable?", was asked of the real default devices and answered yes; it has not been asked of a
device that had just gone.
