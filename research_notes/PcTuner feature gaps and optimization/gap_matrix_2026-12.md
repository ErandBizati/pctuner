# PcTuner gap matrix: researched vs built

Research from 2026-12-14, recovered from a research sub-agent's report; nothing was run on a machine for it. It is a reading of the existing research notes and reports plus a search of the source code at the time, not new web research, so it carries no links; "readable on dev PC" remarks come from the earlier notes. Its "Built?" column predates the overdrive branch. The text below is the report as returned, with this header added and empty-cell dashes written as "(none)".

**How this was produced.** All 16 notes were read end to end by four extraction passes, except the two motion notes, which were skimmed for UI items only. Of the two reports I read the ranked-feature, auto-lever, corrections and machine-check tables of the gaps report, not every line. Built? comes from grepping `src/` (Rules.cs, EventRules.cs, SystemChecks.cs, Win32EnvironmentProbe.cs, Samplers), not the README. Registry paths and event ids were spot-checked against the notes.

**One caveat applies to every "unelevated" claim:** the dev-PC checks ran on an administrator account running unelevated, in Performance Log Users. A plain standard account is untested.

**Already built (not repeated below):** 20 rules (commit, CPU saturated / one-thread / clock low, GPU throttled / saturated, VRAM, encoder, power-saver plan, background CPU/GPU, disk busy, app on HDD, refresh below max, health pointer, handle hog, memory growth, constant writer, background CPU/GPU hog). Health reads the System and Application logs: Application Error 1000, Application Hang 1002, SCM 7000-7038, disk 7/11/51/52/153/154, stornvme/storahci 11/129/153, Ntfs 55/98/137, any WHEA-Logger id, Kernel-Power 41, BugCheck 1001, Display 4101, Resource-Exhaustion-Detector 2004, Tcpip 4227/4231/4266, WindowsUpdateClient 20, Kernel-PnP 219, NDIS 10400. Also services, problem devices, restart loops, import check, slow leaks.

Abbreviations: PLU = Performance Log Users; AC = anti-cheat.

| Feature / check | Source | Built? | How to detect or implement unelevated | Caveats stated |
|---|---|---|---|---|
| **SENSORS / COLLECTION** | | | | |
| CPU topology: P/E class, SMT, cache group, parked | hardware_variety | no | `GetLogicalProcessorInformationEx(RelationProcessorCore)` → `EfficiencyClass`, `LTP_PC_SMT`; `GetSystemCpuSetInformation` (`LastLevelCacheIndex`, `Parked`, `Allocated`) | Readable on dev PC. AMD compact cores unconfirmed. `Parking Status` counter has no Microsoft reference |
| More than 64 logical processors | hardware_variety | no | Key cores by (group, index); if `ActiveProcessorGroupCount > 1` say "per-core view may be incomplete" | Not verified on hardware |
| CPU frequency limit | hardware_variety, remaining_faults | partly (`% Processor Performance` only) | `CallNtPowerInformation` → `PROCESSOR_POWER_INFORMATION` MaxMhz/CurrentMhz/MhzLimit; `% Processor Utility` | Cannot tell thermal from power limit. Needs a per-machine baseline. Counter can exceed 100% |
| Thermal zones | detection_apis | no | `Thermal Zone Information` counters (High Precision Temperature, % Passive Limit, Throttle Reasons); `MSAcpi_ThermalZoneTemperature` (tenths of a Kelvin) | Often absent on desktops. MSAcpi needs admin (forum). Never label "CPU temperature" |
| CPU / board temperature | hardware_variety, tool_features | no (by design) | Only from a user-installed source: HWiNFO shared memory, or LibreHardwareMonitor on PawnIO | Kernel driver. Never WinRing0 (`VulnerableDriver:WinNT/Winring0`). PawnIO vs AC "not established". Never bundle |
| Vendor-neutral GPU floor | hardware_variety | no | `D3DKMTQueryAdapterInfo` → `D3DKMT_ADAPTER_PERFDATA` (Temperature "1 = 0.1C", FanRPM, Power in tenths of a percent) | Readable on dev PC for the real GPU; a virtual adapter failed. Power is %, not watts |
| AMD GPU sensors | hardware_variety | no | ADLX `IADLXGPUMetrics` (usage, temperature, hotspot, power, fan, VRAM); vendor 0x1002 | Elevation unverified. ADLX licence not read. Do not redistribute vendor DLLs |
| Intel GPU sensors | hardware_variety | no | IGCL telemetry; handle `CTL_RESULT_ERROR_INSUFFICIENT_PERMISSIONS`; vendor 0x8086 | Coverage varies by generation |
| GPUs keyed by adapter LUID; hybrid / eGPU | hardware_variety | partly (counters, no LUID model) | GPU Engine instance `pid_<pid>_luid_0x<high>_0x<low>_phys_<n>_eng_<n>_engtype_<type>`; `IDXGIFactory6::EnumAdapterByGpuPreference` | No documented "is integrated" flag. Poll a sleeping dGPU only while its LUID is active (waking it costs about 20 W; "likely, not proven") |
| GPU driver version and date | hidden_faults | no | `Win32_VideoController` `DriverVersion`, `DriverDate`; `nvmlSystemGetDriverVersion` | Readable on dev PC. One row per adapter, virtual ones included |
| Hotspot minus average | gpu_streaming | no | NVML hotspot where exposed; gap near 30 C [low] | Use throttle flags, not a temperature threshold |
| AC/battery and power mode on every snapshot | hardware_variety | no | `GetSystemPowerStatus`; `PowerGetUserConfiguredACPowerMode` (`ded574b5-45a0-4f42-8737-46345c09c238` best performance, `961cc777-2547-4f9d-8174-7d86181b8a7a` best efficiency); `PowerRegisterForEffectivePowerModeNotifications` | `PowerGetEffectiveOverlayScheme` is undocumented |
| Battery wear, weak charger | hardware_variety | no | `IOCTL_BATTERY_QUERY_INFORMATION` → DesignedCapacity, FullChargedCapacity, CycleCount; % falling while on AC | Elevation unverified. Flag below 40-50% (vendor heuristics) |
| Environment flags: VM, remote, ARM, handheld | hardware_variety, gapfill_hardware | no | `GetSystemMetrics(SM_REMOTESESSION)`; `IsWow64Process2`; CPUID 0x40000000 "Microsoft Hv"; `RtlGetDeviceFamilyInfoEnum` == `DEVICEFAMILYDEVICEFORM_GAMING_HANDHELD` (0x0000002E) | Hypervisor-present was True on the physical dev PC, so it cannot mean "VM". Handheld is an untested inference |
| Storage bus type, TRIM, seek penalty | hardware_variety | partly (seek penalty only) | `IOCTL_STORAGE_QUERY_PROPERTY`: `STORAGE_BUS_TYPE` (Usb 7, RAID 8, Sata 11, Nvme 17), `DEVICE_TRIM_DESCRIPTOR.TrimEnabled` | A USB "HDD" is a bridge artefact |
| Disk latency instead of busy % | gapfill_hardware | no | `Avg. Disk sec/Read`, `Avg. Disk sec/Write`; exclude Spaces/Virtual instances | No per-class thresholds given. 90% busy on NVMe is not saturation |
| Memory lists | additional_faults | no | `Memory` counters: `Standby Cache Normal Priority Bytes`, `Free & Zero Page List Bytes`, `Modified Page List Bytes` | Low free memory is normal. Standby stutter is "partly lore" |
| DPC / ISR time | faults_catalogue, detection_apis | no | `% DPC Time`, `% Interrupt Time`, `DPCs Queued/sec`. Targets: DPC 100 µs, ISR 25 µs | Counters name no driver. A per-driver trace needs admin |
| Network quality | additional_faults | no | `GetTcpStatisticsEx` (`dwRetransSegs` / `dwOutSegs`); `GetIfEntry2` (`InDiscards`, `InErrors`, `OutDiscards`, `OutErrors`); Wi-Fi vs Ethernet | Readable on dev PC. No thresholds. InDiscards means host congestion |
| GDI / USER object leaks | detection_apis | no | `GetGuiResources`. Microsoft's procedure: sample every 600 s for 86,400 s | No threshold given. Exclude vmmem |
| Per-process EcoQoS and priority | detection_apis, levers_windows | no | `GetProcessInformation(ProcessPowerThrottling)`, `GetPriorityClass`, with `PROCESS_QUERY_LIMITED_INFORMATION` | Untested on protected titles |
| Frame timing | tool_features, pitfalls | no | PresentMon: `MsBetweenPresents`, `MsBetweenDisplayChange`, GPU Busy, `PresentMode`, `FrameType` | Needs PLU or admin, plus a download. Some titles block ETW. Trace cost unmeasured. No NVIDIA frame-generation type |
| Measurement integrity | pitfalls, gapfill_hardware | partly (pid + start time, sleep gap) | "unavailable: protected" instead of zero; no handle queries for System, Registry, Memory Compression, vmmem; re-baseline on counter decrease; QPC vs `QueryUnbiasedInterruptTime` | A limited-query handle is refused for csrss, lsass, dwm even as admin |
| **DIAGNOSIS RULES** | | | | |
| CPU- vs GPU-limited from frames | tool_features | no (inferred from load) | GPU Busy vs frame time, with frame-cap and V-Sync guards; "capped at N" and "no present events" states | Depends on frame capture |
| Stated 1% low; time below 60 FPS; three frame rates | tool_features, pitfalls | no | State the formula; report application, presented and displayed rates | Three incompatible definitions exist |
| Present mode "Composed" | gpu_streaming | no | PresentMon `PresentMode` = "Composed: Flip" | PLU. Forum-level |
| VRAM spilling to shared memory | gpu_streaming, additional_faults | partly (nearly-full only) | Dedicated near the limit while shared GPU memory rises and fps decays | "No source read gives thresholds" |
| Dual-CCD X3D parking not engaging | levers_windows, hardware_variety | no | One cache group `Parked = 1` while a game runs; Game Mode on; Balanced plan | Untested. Service names "not verified" |
| Power plan matched to CPU; plan changed mid-game | levers_windows | partly (power saver only) | Track the `PowerGetActiveScheme` GUID over time | [low] inference. SteamVR switches plans |
| Firmware CPU cap | remaining_faults | no | Kernel-Processor-Power event 37 (System, Warning) as a rate, plus the frequency baseline | Event 37 is also ordinary power management |
| Streaming: render vs encode vs network lag | gpu_streaming | partly (encoder rule) | obs-websocket `GetStats` (`renderSkippedFrames`, `outputSkippedFrames`), `GetStreamStatus.outputCongestion`; port 4455, 1 Hz | Needs the OBS password. Bitrate about 75% of upload |
| Who holds an encoder session; background recording | gpu_streaming | partly (encode tracked) | Per-process encode engine; `HKCU\System\GameConfigStore\GameDVR_Enabled`, `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR\AppCaptureEnabled`, `HistoricalCaptureEnabled` | Name them, never stop them. Cost about 1 fps |
| Game on battery, or EcoQoS on the game | hardware_variety | no | Record AC/DC and foreground state beside every CPU-limit finding | Design rule |
| Evidence grade, date and conditions on each finding | gaps report #4 | partly ("Inferred" suffix) | Per-finding grade; quoted figures carry date and test condition | (none) |
| Launcher patching during play; annotate Windows components | remaining_faults | no | `MsMpEng.exe`, `SearchIndexer.exe`, `CompatTelRunner.exe`, `mscorsvw.exe`, `fossilize_replay` | Launcher thresholds are forum-level |
| **HIDDEN-FAULT / HEALTH CHECKS** | | | | |
| NVMe wear, spare, critical warning | detection_apis | no | `IOCTL_STORAGE_QUERY_PROPERTY`, `ProtocolTypeNvme`, `NVME_LOG_PAGE_HEALTH_INFO`, handle with access 0. Flag non-zero CriticalWarning, spare below its threshold, PercentageUsed ≥ about 90 | Readable on dev PC. Fails (error 1) on Intel RST/VMD. Healthy never means "safe" |
| Writer confirmed against drive counter | faults_catalogue | no | DataUnitWritten × 1000 × 512, as a projected share of rated endurance | Process counters are not NAND writes |
| SATA SMART (5, 187, 188, 197, 198) | faults_catalogue | no | `IOCTL_ATA_PASS_THROUGH` | Needs admin. 23.3% of failures gave no warning |
| WHEA by level and component, as a rate | remaining_faults | partly (corrected vs error only) | Provider `Microsoft-Windows-WHEA-Logger`; 17/19/47 are corrected | No official table. Dev PC has 31 definitions. Id 29 conflicting. Show the event text |
| Thermal shutdown | detection_apis | no | Kernel-Power 86 (critical thermal shutdown), 125 | Seen only through a mirror summary |
| Display-driver hang rate | faults_catalogue | partly (event only) | Display 4101 as a rate; five or more per minute is serious | 4101 at medium confidence |
| Defender detections and scans | faults_catalogue, remaining_faults | no | `Microsoft-Windows-Windows Defender/Operational`: 1000, 1001, 1002, 1116, 1117, 1118, 1119, 1006, 1015, 1160, 5001, 5010, 5012, 5007 | Readable on dev PC. Never say "malware" |
| WMI polling load | remaining_faults | no | `Microsoft-Windows-WMI-Activity/Operational` 5857, 5858 (`ClientProcessId`, 0x80041032) | WmiPrvSE is the victim. Correct heavy polling leaves no 5858 |
| Device churn (USB reconnect storms) | remaining_faults | no | `Microsoft-Windows-Kernel-PnP/Configuration` 410 started, 420 deleted, 411 problem starting; repeated within minutes | Readable on dev PC. 420 is informational |
| Wi-Fi scan / roam spikes | additional_faults | no | WLAN AutoConfig event 8002, reason 217095 / 217096 | Forum-level |
| Windows Update stuck | remaining_faults | partly (20 only) | WindowsUpdateClient 43 with no 19/20 after hours | Server-2008-era pages |
| Clock drift | remaining_faults | no | Time-Service 35, 37, 129; Kernel-General event 1 | Windows 11 ids not confirmed |
| Crash loops | remaining_faults | partly (1000 noted) | 1000 + 1001 rate; `%LOCALAPPDATA%\CrashDumps` holds 10 dumps | (none) |
| Search index bloat | remaining_faults | no | Size of `C:\ProgramData\Microsoft\Search\Data\Applications\Windows\Windows.db`; trouble above 400,000 items | Folder read unverified |
| Shader cache undersized | additional_faults | no | Size of `%LOCALAPPDATA%\NVIDIA\DXCache`, `GLCache` | Never auto-clear |
| Mouse-input stutter build | remaining_faults | no | OS build below x.9711 (KB5127648) | Polling rate has no API. Do not register a raw-input listener |
| Dated known-bad list | gaps report #6 | partly (one NVIDIA note) | Match build + driver against a dated list (KB5066835, GeForce 621.14/621.24 without 621.35); require the symptom too | Lists age within weeks |
| Miner / proxyware symptoms | faults_catalogue | partly (background hogs) | Sustained load in `notepad.exe`, `VBC.exe` or an exe under `C:\ProgramData`; `pawns.dll` | No thresholds. Module listing on a game is hostile to AC |
| **CONFIGURATION AUDIT** | | | | |
| RAM below rated speed, single channel | detection_apis, gapfill_hardware | no | `Win32_PhysicalMemory`: `Speed` vs `ConfiguredClockSpeed`, `DeviceLocator` + `BankLabel`, `SMBIOSMemoryType` | About 10% average / 21% 1% lows. Say "may" only. Suppress on soldered RAM |
| VBS / memory integrity | detection_apis, levers_windows | no | `Win32_DeviceGuard` (`root\Microsoft\Windows\DeviceGuard`): `VirtualizationBasedSecurityStatus`, `SecurityServicesRunning` contains 2, `AvailableSecurityProperties` 7 | Readable on dev PC. Report as a fact, never a fault. Never automate; Vanguard may require it |
| Game Mode | levers_windows | no | `HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled` | Absent on dev PC (default on). Value name third-party sourced |
| HAGS | levers_windows, gpu_streaming | no | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode` (2 on, 1 off) | "A value of 2 does not prove it is active". A/B only |
| Windowed-game optimisations; per-app GPU | gpu_streaming | no | `HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings` = `SwapEffectUpgradeEnable=1;`; `<exe path>` = `GpuPreference=2;` | Per-app values come in at least four shapes |
| PCIe link below capability | detection_apis | no | `DEVPKEY_PciDevice_CurrentLinkSpeed` (9), `CurrentLinkWidth` (10), `MaxLinkSpeed` (11), `MaxLinkWidth` (12) | Speed disagreed with NVIDIA's tool on the dev PC. Use width only |
| Page file disabled or fixed | levers_windows | partly (reads the setting) | `Win32_PageFileSetting`; `\Paging File(*)\% Usage` | Restore is advise-only |
| Startup entries and impact | detection_apis, levers_windows | no | `...\Explorer\StartupApproved\{Run,Run32,StartupFolder}`; 12 bytes, first byte 02 on / 03 off (confirmed on dev PC) | Impact is "not measured" until the next reboot |
| Leftover tweaks | levers_windows | no | `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Kernel\GlobalTimerResolutionRequests`; `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\SystemResponsiveness` (= 100), `NetworkThrottlingIndex`; `...\Tcpip\Parameters\Interfaces\<Interface GUID>\TcpAckFrequency`; `HKLM\SOFTWARE\Microsoft\Windows\Dwm\OverlayTestMode`; `FeatureSettingsOverride`; `WSearch` / SysMain disabled; IFEO `PerfOptions` | Report only. Several names "unverified" or from recall |
| TCP autotuning, TRIM, last-access | levers_windows | no | `netsh interface tcp show global`; `fsutil behavior query DisableDeleteNotify`; `NtfsDisableLastAccessUpdate` | Privilege unverified. Record raw values |
| Boot-clock overrides | levers_windows | no | `bcdedit /enum` (`useplatformclock`, `disabledynamictick`) | Needs elevation |
| BitLocker; DirectStorage path | hardware_variety | no | `manage-bde -status`; `fsutil bypassIo state /v <path>` | BitLocker read needs admin. Never say "turn it off" |
| Displays: HDR, mixed refresh, adapter | hardware_variety | partly (refresh, layout) | `QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)`; `DisplayConfigGetDeviceInfo` advanced colour info | No API for live VRR or DSC. Skip when Dynamic Refresh Rate is on |
| OEM performance utilities | hardware_variety | no | Detect Armoury Crate, Lenovo Vantage, MSI Center and similar; tell the user to check | Process names not researched |
| Task Manager wording per build | gapfill_hardware | no | OS build + UBR against 26100.5074 | Gradual rollout |
| **OPTIMIZATION LEVERS / FIXES** (all unbuilt; Phase 3) | | | | |
| Efficiency mode on a background process | levers_windows | no | `SetProcessInformation(ProcessPowerThrottling, EXECUTION_SPEED)` + `IDLE_PRIORITY_CLASS`; standard user | AUTO. No independent game test. Exclude foreground, audio, capture, voice, AC, launchers |
| Below Normal on a background hog | levers_windows | no | `SetPriorityClass(BELOW_NORMAL_PRIORITY_CLASS)` | AUTO. Vendor-adjacent evidence |
| Restore Game Mode / power plan | levers_windows | no | HKCU value; `PowerSetActiveScheme` to the saved GUID | AUTO with consent. Standard-user plan switch unverified |
| Highest refresh rate | gpu_streaming | no (detection built) | `ChangeDisplaySettingsEx(CDS_TEST)` then `CDS_UPDATEREGISTRY`; 15-second keep-or-revert | "The one clear auto-fix" |
| Restore TRIM / TCP autotuning | levers_windows | no | `fsutil behavior set disabledeletenotify 0`; `netsh interface tcp set global autotuninglevel=normal` | AUTO with consent, through the elevated helper |
| Startup toggle (HKCU) | levers_windows | no | Flip the StartupApproved byte 02/03 | AUTO now the format is confirmed |
| NVIDIA frame cap; VRR recipe | gpu_streaming | no | NVAPI DRS `FRL_FPS_ID 0x10835002`; `VSYNCMODE_ID 0x00A879CF`; cap at least 3 fps below refresh | Advise until bench-tested. The write was not run |
| OBS output changes | gpu_streaming | no | `SetVideoSettings`, on confirmation, only with no output active | Capture prior values |
| Guided before/after experiment | tool_features | no | Change one thing, replay, compare; record driver, build, HVCI | Needs frame capture |
| **PERSISTENCE / HISTORY** | | | | |
| Per-game history with regression findings | tool_features | no | Key to driver, Windows build, BIOS, HVCI; noise floor about 3% | No tool found doing this |
| Configuration-drift fingerprint | gaps report #7 | no | BIOS version, RAM speed, VBS, encryption, GPU driver, PCIe width between sessions | Own inference |
| Long-term history saved across restarts | README | no (health.json only) | (none) | Trend history is lost on restart |
| Change journal | safe_changes | no | See the rules below | (none) |
| **UI / VISUALISATION** | | | | |
| Threshold alerts | tool_features, animation_practice | no | Deadband 1-5%, on-delay a few seconds, off-delay 5 s | Deadband figures conflict (2% vs 5%) |
| Shareable redacted report, CSV, local API | tool_features | no | Show the exact text before saving | Redaction list is inference |
| Sorting on a 5 s average; tabular numerals; marker flash | animation_practice | not checked | Flash the marker, not the card, at 2-3 Hz | All [low] |
| Own CPU cost shown; reasons for unavailable metrics | tool_features | no | (none) | (none) |
| Accessibility | safe_changes | partly | Automation events for findings, keyboard access, system colours | Narrator flooding not researched |
| No injected overlay | tool_features | n/a | Separate window or tray only | Overlays are blocked or kicked by AC |
| **SHIPPING / SAFETY** | | | | |
| Signing, installer, updater | safe_changes | no | Sign every PE with one identity; per-machine MSI; updater checks `WinVerifyTrust` and the publisher | SmartScreen warnings for "several weeks and hundreds of clean installs" |
| LocalService collector plus demand-start admin helper | safe_changes | no (console-hosted) | Pipe DACL without Everyone; `PIPE_REJECT_REMOTE_CLIENTS`; typed commands | Needs a prototype. Session 0 cannot see the foreground window or DXGI outputs |
| File locations | safe_changes | no | Binaries and rules in Program Files; journal and logs in ProgramData with an ACL | The user profile is untrusted |

## Top 25 unbuilt, read-only, no elevation, no driver, no download

1. NVMe health: `IOCTL_STORAGE_QUERY_PROPERTY` / `NVME_LOG_PAGE_HEALTH_INFO`, handle with access 0.
2. CPU topology: `GetLogicalProcessorInformationEx`, `GetSystemCpuSetInformation`.
3. RAM speed and slots: `Win32_PhysicalMemory` (`Speed`, `ConfiguredClockSpeed`, `BankLabel`).
4. Firmware CPU cap: Kernel-Processor-Power event 37 as a rate, plus `PROCESSOR_POWER_INFORMATION`.
5. WHEA as a rate by level and component, from the System log.
6. AC/battery and power mode: `GetSystemPowerStatus`, `PowerGetUserConfiguredACPowerMode`.
7. Vendor-neutral GPU sensors: `D3DKMT_ADAPTER_PERFDATA`.
8. Memory integrity: `Win32_DeviceGuard`.
9. GPU driver version and date: `Win32_VideoController`, matched against a known-bad list.
10. Network loss: `GetTcpStatisticsEx`, `GetIfEntry2`.
11. Dual-CCD parking: the `Parked` flag per `LastLevelCacheIndex` during play.
12. Game Mode: `HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled`.
13. HAGS: `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode`.
14. Background recording: `HKCU\System\GameConfigStore\GameDVR_Enabled`, `...\GameDVR\AppCaptureEnabled`, `HistoricalCaptureEnabled`.
15. Defender events: `Microsoft-Windows-Windows Defender/Operational` 1116, 1117, 1000-1002, 5001.
16. Device churn: `Microsoft-Windows-Kernel-PnP/Configuration` 410, 411, 420.
17. WMI load: `Microsoft-Windows-WMI-Activity/Operational` 5858 (`ClientProcessId`).
18. Storage bus type and TRIM: `STORAGE_BUS_TYPE`, `DEVICE_TRIM_DESCRIPTOR`.
19. Disk latency: `Avg. Disk sec/Read`, `Avg. Disk sec/Write`.
20. VRAM spill: dedicated vs shared in the GPU Adapter Memory / GPU Process Memory counters.
21. DPC / interrupt time: `% DPC Time`, `% Interrupt Time`.
22. Startup entries: `...\Explorer\StartupApproved\{Run,Run32,StartupFolder}`.
23. Leftover tweaks: `GlobalTimerResolutionRequests`, `SystemResponsiveness`, `NetworkThrottlingIndex`, `TcpAckFrequency`, `OverlayTestMode`.
24. EcoQoS, priority and GDI/USER objects per process: `GetProcessInformation(ProcessPowerThrottling)`, `GetPriorityClass`, `GetGuiResources`.
25. Environment flags and Wi-Fi events: `SM_REMOTESESSION`, the handheld device form, WLAN AutoConfig 8002.

Left out on purpose:
- Frame timing: needs PLU and a download.
- PCIe link speed: readable but untrustworthy.
- Storport and Diagnostics-Performance logs: not readable.
- SATA SMART, BitLocker, `bcdedit`, `Get-MMAgent`: need admin.

## Rules the research sets for applied fixes

**Qualifying as automatic (all five):**
- A measured benefit or a restored default.
- A documented read, write and revert path.
- No reboot and no security reduction.
- Acts on background processes or settings, never the game's own process.
- A crash leaves nothing worse than "stays applied until process exit or a logged revert runs".

**Journal:**
- Before writing, durably record: target, prior value and type (with a "did not exist" marker), value written, time, triggering profile, status (pending / applied / reverted / conflicted).
- Keep it where a standard user cannot edit it.
- Record and restore raw values, not booleans.

**Reversal:**
- Each action runs precondition, save, apply, verify, revert on exit; the journal replays at every start and on resume.
- Revert only if the current value still equals what the tool wrote; otherwise report a conflict and leave it.
- Power plans: restore the saved GUID, never "Balanced"; never edit the user's plan, use a duplicate.
- NVIDIA: journal each prior value; `NvAPI_DRS_RestoreProfileDefault` restores the driver default, not the user's state.
- After a Windows build change: re-verify, mark "reset by Windows" and ask.
- Uninstall reverts everything first, and that path also runs standalone.
- Offer three undo levels: last session, first-run state, Windows defaults.
- Restore points (`SRSetRestorePoint`) are a backstop to offer, not rely on.

**Consent and wording:**
- Every "restore default" needs consent.
- Every fix carries a before/after measurement. Advice carries its number, date and conditions.
- No health scores, issue counts or unmeasured FPS promises.

**Never automate:**
- Defender, UAC, memory integrity/VBS, firewall, CPU mitigations, disabling encryption.
- Killing or suspending processes; memory cleaning; timer-resolution forcing; Ultimate Performance.
- Registry cleaning; blanket service disabling; disabling Windows Search; blocking Windows Update.
- Driver installs; removing Store, Xbox or Gaming Services.
- Writes under `HKLM\SOFTWARE\Policies`; driver-owned interrupt settings; MSI mode; boot-clock options (advise removal only).
- NVIDIA Low Latency through undocumented ids; global Prefer maximum performance; MPO disable; debloating.

**Anti-cheat:**
- Only `PROCESS_QUERY_LIMITED_INFORMATION` on any process; never VM read/write, `PROCESS_SET_INFORMATION` or suspend rights on a game; no SeDebugPrivilege.
- No kernel driver, no injection, no overlay, no module listing of a game, no opening lsass or csrss.
- Game-side actions are opt-in per game and fail quietly on access-denied: no retry, no elevation.
- Say "outside every documented enforcement class", never "permitted" or "approved".

**Privacy:**
- No network traffic by default.
- Never export user name, machine name, paths, command lines, window titles or serials.

**Not checked on a machine:** every write path. The research says identifiers marked "recall" or "unverified" must be confirmed before code relies on them.

Source folders: `reports`, `research_notes`, `src/PcTuner.Core`.
