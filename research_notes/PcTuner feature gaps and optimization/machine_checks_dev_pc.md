# Machine checks on the development PC

Run on 2026-11-21 against the list "Fourteen checks only a real machine can settle" in
`reports/PcTuner feature gaps and optimization.md`. Every check was a read: a query, one event read per log,
or a registry read. Nothing was written, installed, downloaded or opened with more than limited-query rights.

## What a pass here proves

A result here means "worked from this token on this PC", not "works for any standard user".

| | |
|---|---|
| Windows | 11 25H2, build 26200.9711 |
| Token | Medium integrity; Administrators present as deny-only (an administrator account running unelevated) |
| Group that matters | **Performance Log Users is enabled in the token.** Some log and trace permissions may come from it |
| Hardware | Desktop, Ryzen 7 3700X (8 cores, 16 threads), RTX 2070 SUPER, two SATA drives and one NVMe, no battery |

A plain standard account that is not in Performance Log Users has not been tested.

## Results

### Queries the report marked unverified

| Check | Result | Notes |
|---|---|---|
| VBS and memory integrity (`Win32_DeviceGuard`) | Readable unelevated | Returned VBS status 2 (running) with no security services running, so memory integrity is off here. Microsoft's page words the query as run elevated; it did not need to be |
| GPU driver version (`Win32_VideoController`) | Readable | Returns one row per display adapter, including a virtual display driver. A caller must pick the adapter, not take the first row |
| PCIe link (`DEVPKEY_PciDevice_*` through PnP) | Readable, **but it disagrees with the driver** | PnP: current speed 1, maximum 3, width 16 of 16. Read in the same command, NVIDIA's own tool reported generation 3 of 3 and width 16 of 16, with the GPU at 6% load. So on this PC the two sources contradict each other on speed and agree on width. Which is right was not established: the PnP value may be stale, the link may change speed with load, or the link may really be slow. It was not re-read while a game was running. **Do not build a "link below capability" finding on the PnP speed alone**; prefer the vendor reading where there is one, and treat width as the steadier signal |
| NVMe health through a handle opened with no access rights | Readable | Returned critical warning, temperature, spare, percentage used, data written and power-on hours. This is the smartmontools method; it worked unelevated on the Windows inbox NVMe driver |
| Bus type (`StorageDeviceProperty`) | Readable from the same no-access handle | Distinguished the two SATA drives from the NVMe one |
| Graphics-kernel adapter data (`D3DKMT_ADAPTER_PERFDATA`) | Readable for the real GPU | Temperature 47.7 °C, fan 726 RPM, power 20.5%: the vendor-neutral floor works on NVIDIA and agrees with NVML's temperature. Three adapters were listed: two returned the same figures (the same physical card) and the third failed with an invalid-parameter status (a software or virtual adapter). A collector must expect both |
| Battery (`GetSystemPowerStatus`) | Readable | Reports AC and no system battery, as expected on a desktop |
| TCP statistics and adapter discards | Readable | `netstat -s` includes the retransmit line; adapter statistics include discard counts |
| CPU sets (`GetSystemCpuSetInformation`) | Readable | 16 logical processors, one group, 8 cores, one efficiency class, none parked, and **two cache groups**: the 3700X's two four-core clusters. Cache-group index does separate core clusters, which is what a dual-CCD check would rely on |
| Memory (`Win32_PhysicalMemory`) | Readable | Rated and configured speed both 3200, four sticks. Two fields mislead here: voltage reads 1200 mV, which is not what a 3200 profile runs at, and `DeviceLocator` repeats ("DIMM 0, DIMM 1, DIMM 0, DIMM 1"), so a slot needs `BankLabel` as well |
| Hypervisor present | True | With VBS running on a physical desktop. Confirms the report: this flag cannot mean "virtual machine" |

### Event logs (one event read from each)

| Readable | Not readable |
|---|---|
| System, Application, Windows Defender Operational, WMI-Activity Operational, WLAN-AutoConfig Operational, Kernel-PnP Configuration, WindowsUpdateClient Operational | Diagnostics-Performance Operational, Storage-Storport Operational, Security |

Storport being unreadable matters: the report's storage-timeout signal has to come from the System log (which
carries the storport timeout event), not from the Storport operational channel.

### Provider metadata registered on this build

**WHEA-Logger** (31 event definitions, not the 49 one extraction listed):

| IDs | Level | Text |
|---|---|---|
| 1, 16, 18, 20, 22, 24, 26, 40, 42, 44, 46, 48 | Error | "A fatal hardware error has occurred" (48: fatal memory error) |
| 2, 17, 19, 21, 23, 25, 27, 28, 41, 43, 45, 47, 49 | Warning | "A corrected hardware error has occurred" (49: corrected memory error) |
| 3 | Information | "A hardware event has occurred" |
| 29 | **Warning** | **"A fatal hardware error has occurred"** |

This settles the conflict over 29: the manifest itself disagrees with itself, a Warning level on fatal text.
Classify WHEA events by level and show the event's own message; do not keep a private table of meanings.
17, 19 and 47 are corrected errors, as the second research round said.

**Kernel-PnP** (400 to 442): 400 configured, 401 failed configuration, 402 blocked by policy, 403 needs a
reboot, 410 started, 411 had a problem starting, 412 needs a reboot before starting, 420 deleted
(Information), 421 could not be deleted, 430 requires further installation, 440 to 442 migration results.
Matches the third-party extraction the report used.

### Protected and special processes

A limited-query handle was refused (access denied) for System, Registry, Memory Compression, csrss, lsass,
the antivirus service and the desktop compositor, and for the idle process with an invalid-parameter error.
The collector's process list does not depend on handles, so these still appear with CPU and memory; only
handle-derived fields such as the image path are unavailable for them. The compositor being refused is worth
knowing: it runs under its own account, so "protected" is not limited to system and anti-cheat processes.

No anti-cheat-protected or Game Pass game was running, so that part of the check was not done.

### Stored formats

| Setting | Found |
|---|---|
| Startup entries (`...\Explorer\StartupApproved\Run`, per user) | Binary, 12 bytes each, first byte 02 (enabled) or 03 (disabled) across 33 entries. Matches the third-party description |
| Game Mode (`Software\Microsoft\GameBar`, `AutoGameModeEnabled` and `AllowAutoGameMode`) | Both absent. **An absent value has to be read as the default (on)**, not as off |
| Game capture (`System\GameConfigStore\GameDVR_Enabled`, `...\GameDVR\AppCaptureEnabled`) | Both DWORD 1 |
| Background recording (`...\GameDVR\HistoricalCaptureEnabled`) | DWORD 0 |
| Hardware-accelerated GPU scheduling (`HKLM\...\GraphicsDrivers\HwSchMode`) | DWORD 1, which is off (2 is on) |
| Windowed-game optimisations (`...\DirectX\UserGpuPreferences\DirectXUserGlobalSettings`) | String `SwapEffectUpgradeEnable=1;` |
| Per-app GPU preference (same key, one value per app) | 20 entries in at least four shapes: `GpuPreference=0;`, `GpuPreference=2;`, `AppStatus=N;`, a bare `1`, and one with stray characters after the semicolon. A parser must tolerate all of them |
| Fast Startup (`HiberbootEnabled`) | DWORD 1, but hibernation is disabled, so the flag alone does not mean Fast Startup is in effect |

### Power and sleep

Active plan: High performance. Sleep states: S3 only; Modern Standby is not supported by the firmware and
hibernation is off. So Modern Standby behaviour cannot be tested here.

### CPU figures

Five one-second readings of Windows' own counters, with the processor at full nominal performance throughout:

| Time-based | Utility | 
|---|---|
| 20.8 | 26.0 |
| 33.2 | 30.8 |
| 25.3 | 27.5 |
| 26.0 | 31.0 |
| 19.9 | 25.8 |

The two differ by 2 to 6 points even with no frequency scaling in play, so "utility" is not simply time
multiplied by clock speed. Task Manager itself was not compared: that needs someone to read its window.

## Not run, and why

| Check | Why not |
|---|---|
| Switch the power plan as a standard user | It is a write, even when switching to the plan already active |
| Write an NVIDIA per-game frame cap | A write to driver settings |
| Cost of a present trace, and a frame-generation capture | Needs PresentMon downloaded and a game running; ask first |
| Compare with Task Manager's window | Needs a person looking at it |
| More than 64 logical processors; hybrid-graphics laptop; Modern Standby laptop; handheld; dual-CCD X3D or compact-core CPU | No such hardware |
| Service surviving a Fast Startup shutdown | Needs a restart, and Fast Startup is not in effect here |
| Vendor libraries from a LocalService service in session 0 | Needs a service installed, which needs administrator rights |
| Limited-query reads on an anti-cheat-protected or Game Pass game | None was running |

## What changed in the app because of this

- **Sleep and resume.** The collector's clock counts through sleep, so the first sample after a resume used
  to divide by the whole gap. A wait of more than 10 seconds now restarts the rate counters the way the first
  sample does, and that sample is not analysed or published. The primary app is remembered across it. Tested
  with an injected clock, not by sleeping the PC.
- **Disk finding.** Renamed from "is saturated" to "is busy almost constantly", with advice that separates
  hard disks and SATA drives from NVMe. The queue-length counter is collected but nothing reads it.
- **NVIDIA note.** Now cites NVIDIA's own support answer for the fix and says the affected versions are
  press-reported.
