# Cutting-edge tools: what leading monitoring and tuning tools do (December 2026)

Web research from 2026-12-14, recovered from a research sub-agent's report; nothing was run on a machine. The text below is the report as returned, with only this header added.

## Scope and confidence

Read-only web research, no files written. "Sourced" means I read it this session; "PK" means platform knowledge I did not re-verify. Every elevation claim in B is tagged.

## Key findings

**PresentMon** (latest v2.6.1, 2026-12-04; dates from the GitHub releases API)
- **2.6.0 (2026-09-21):** D3D12 PSO (shader pipeline) compilation metrics via ETW (count, duration, busy %), new OS DDI flip events, per-metric telemetry providers (ADL, NVAPI/NVML, IGCL, WMI), and "why unavailable" reasons per metric. https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0
- **2.5.0 (2026-06-29):** withdrawn over a shared-service conflict with a downstream customer; 2.5.1 replaced it. Telemetry queries now work with no target process. https://github.com/GameTechDev/PresentMon/releases
- **2.3.0 to 2.4.0:** FrameType (XeFG, AFMF), FPS-App vs FPS-Presents vs FPS-Display, MsPCLatency and MsBetweenSimulationStart (beta). 2.2.0 cut ETW event latency from about 1000 ms to about 30 ms.
- **Console CSV columns at tag v2.6.1** (as extracted by the fetch tool): Application, ProcessID, SwapChainAddress, PresentRuntime, SyncInterval, PresentFlags, AllowsTearing, PresentMode, FrameType (`--track_frame_type`), CPUStartTime (or CPUStartQPC / CPUStartQPCTime / CPUStartDateTime), MsCPUBusy, MsCPUWait, MsGPULatency, MsGPUTime, MsGPUBusy, MsGPUWait, VideoBusy (`--track_gpu_video`), DisplayLatency, DisplayedTime, MsAnimationError, AnimationTime, MsClickToPhotonLatency, MsAllInputToPhotonLatency, InstrumentedLatency, MsBetweenPresents, MsInPresentAPI, MsBetweenDisplayChange, MsUntilDisplayed, MsRenderPresentLatency, MsBetweenSimulationStart, MsPCLatency, MsBetweenAppStart; plus VidPnSourceId, LayerIndex, PresentId (`--write_display_metadata`). https://raw.githubusercontent.com/GameTechDev/PresentMon/v2.6.1/README-ConsoleApplication.md
- **Elevation, three separate facts:**
  - Console app: the user must be in Performance Log Users or the trace fails with access denied; without admin, process info is incomplete (`<unknown>`). https://raw.githubusercontent.com/GameTechDev/PresentMon/main/README.md
  - Capture app: 2.3.1 says it was "re-engineered ... to be run without Administrator privileges". https://github.com/GameTechDev/PresentMon/releases/tag/v2.3.1
  - API clients (PresentMonAPI2.dll via the loader): the Service README does not state what permissions they need. https://raw.githubusercontent.com/GameTechDev/PresentMon/main/README-Service.md
- **ETW providers** (header files in PresentData/ETW): Microsoft-Windows-DxgKrnl, DXGI, D3D9, Direct3D12, Dwm-Core, Win32k, Kernel-Process, NT_Process, Intel-PresentMon, NV_DD, Nvidia_PCL. https://github.com/GameTechDev/PresentMon/tree/main/PresentData/ETW

**Other tools**
- **RTSS 7.3.7 (2025-09-30, latest found):** PresentMon V2 data provider, Reflex latency-marker injection, Smooth Motion-aware D3D12 hooking. https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/
- **Steam overlay:** shows displayed FPS and real game FPS separately when DLSS/FSR frame generation is on; no frametimes in ms. https://www.tomshardware.com/video-games/pc-gaming/steam-just-got-a-new-performance-overlay-you-can-now-view-real-fps-alongside-dlss-frs-generated-frames
- **NVIDIA app:** overlay offers Render Latency, PC Latency, PC + Display and System Latency; a DLSS override status view; 11.0.9 added CPU temperature, power and clock. https://www.techpowerup.com/352554/nvidias-statistics-overlay-finally-shows-cpu-temperature-and-power-draw
- **CapFrameX 1.8.x:** ADLX, AMD NPU telemetry, Intel effective clock, Zen 5 SMU. https://github.com/CXWorld/CapFrameX/releases
- **Special K:** frame-pacing limiter (Latent Sync), latency/VRR analysis, Reflex marker injection so PC Latency appears in unsupported games. https://wccftech.com/how-fps-limiters-impact-gameplay-a-guide/
- **HWiNFO:** shared memory auto-disables after 12 hours in the free edition. https://www.hwinfo.com/forum/threads/shared-memory-12-hour-limit-popup.8326/
- **Process Lasso 19.2 (2026-12-06):** 2026 additions are IRQControl (interrupt affinity), ThreadRacer marking V-Cache and fastest cores, load-based power profile switching, Process Startup Boost, VRAM reporting, GPU priority lowering under ProBalance. https://bitsum.com/changes/processlasso/
- **Intel APO:** covers Panther Lake, Arrow Lake (incl. "Plus" refresh) and 14th Gen; needs six or more P-cores. https://www.intel.com/content/www/us/en/download/870620/intel-application-optimization-user-interface.html
- **AMD X3D:** parking depends on chipset driver + Game Mode + Game Bar detection + Balanced plan; undetected games are not parked. https://bitsum.com/amd-x3d-ccd-affinity/
- **LatencyMon:** uses a kernel logger ETW session itself; WPR/WPA is the Microsoft-supported route. https://www.resplendence.com/latencymon_technical

**New in 2025-2026**
- **Microsoft's 2026 recap (2026-12-09):** Xbox mode on all PC form factors (select markets, from April), Advanced Shader Delivery on AMD/Intel/NVIDIA/Snapdragon X2, Auto SR widened, DirectStorage 1.4. I could not open the post itself; details are from coverage. https://blogs.windows.com/windowsexperience/2026/12/09/windows-pc-gaming-in-2026-more-playing-less-waiting/
- **Task Manager:** CPU utilisation recalculated with an optional "CPU Utility" column; NPU, NPU Engine and NPU memory columns. https://www.tomshardware.com/software/windows/windows-11-task-manager-update-will-show-accurate-cpu-utilization-align-with-industry-standards
- **DLSS 4.5:** Dynamic Multi Frame Generation (multiplier varies 2x to 6x at run time), RTX 50 only. https://www.nvidia.com/en-us/geforce/news/nvidia-app-dlss-4-5-dynamic-multi-frame-generation-available-now/
- **Reflex 2 Frame Warp:** shipped about 2026-12-09 in THE FINALS only; cuts camera latency, not click latency; not compatible with DLSS Frame Generation. https://www.nvidia.com/en-au/geforce/news/reflex-2-frame-warp-available-now-in-the-finals/
- **Smooth Motion** reached RTX 40; **AFMF 2.1** covers RX 6000 and newer. https://www.tomshardware.com/pc-components/gpu-drivers/nvidias-new-driver-update-finally-brings-smooth-motion-to-rtx-40-series-gpus-works-like-amds-fluid-motion-frames-and-claims-to-double-your-fps-with-a-single-click-in-any-game

**Presentation:** reviewers consistently name RTSS (configurable overlay) and CapFrameX (analysis plots) as the benchmarks; PresentMon 2.6 added a "Game Experience" preset. I searched for 3D visualisation in monitoring tools and found none (HardwareVisualizer is 2D charts, https://github.com/shm11C3/HardwareVisualizer). That is "searched, not found", not proof none exists.

## A. Feature comparison

| Feature | Tools | Mechanism | Elevation / driver |
|---|---|---|---|
| Per-frame frametime, 1%/0.1% lows | PresentMon, CapFrameX, RTSS, NVIDIA/AMD/Steam overlays | ETW DxgKrnl/DXGI/Dwm-Core/Win32k, or in-process hook | ETW: Performance Log Users or admin (sourced); hook: none, anti-cheat exposure (PK) |
| CPU Busy/Wait, GPU Busy/Wait | PresentMon, CapFrameX | Derived from the same ETW events | Same |
| Display latency, animation error | PresentMon, CapFrameX | ETW flip/present events | Same |
| Click-to-photon, all-input-to-photon | PresentMon | Win32k input events tied to displayed frame | Same |
| PC Latency | NVIDIA app, FrameView, PresentMon (beta), Special K | Nvidia_PCL / Reflex markers; game-instrumented | ETW rights; needs game support |
| Generated vs rendered frames | PresentMon FrameType, Steam, RTSS | Intel-PresentMon and NV_DD provider events; driver/app instrumented | ETW rights; unavailable where not instrumented |
| Shader (PSO) compile stutter | PresentMon 2.6 | Microsoft-Windows-Direct3D12 ETW | ETW rights |
| GPU power/temp/fan/VRAM | PresentMon service, HWiNFO, Afterburner, vendor apps | NVAPI/NVML, ADL/ADLX, IGCL, WMI | User-mode APIs, no driver (PK) |
| CPU temp, voltages, per-core power | HWiNFO, CapFrameX, Afterburner | MSR/SMU via kernel driver | Admin + driver (PK) |
| DPC/ISR latency | LatencyMon, WPR/WPA | Kernel logger DPC/interrupt events | Admin (PK) |
| Process restraint, affinity, CPU Sets, IRQ affinity | Process Lasso | Priority/affinity/CPU Sets APIs | Own processes unelevated; system-wide admin (PK) |
| V-Cache / P-core steering | AMD optimizer, Intel APO, Process Lasso | Chipset driver + Game Mode; Intel DTT | Vendor driver |
| Storage health | CrystalDiskInfo, HWiNFO | MSFT_StorageReliabilityCounter or IOCTL | Third-party guides say admin; not confirmed by Microsoft |
| PCIe link speed/width | HWiNFO, Device Manager | DEVPKEY_PciDevice_CurrentLinkSpeed/Width | No driver; unelevated unverified |
| Corrected hardware errors | Event Viewer | Microsoft-Windows-WHEA-Logger events 17/18/47 in System log | Unelevated (PK) |

## B. Top 20 missing features (1 Hz counters + event logs only)

1. **Per-frame capture** with 1%/0.1% lows and stutter counts: PresentMon console CSV or PresentData ETW. Performance Log Users (sourced).
2. **CPU-bound vs GPU-bound verdict per frame**: MsCPUBusy/MsCPUWait vs MsGPUBusy/MsGPUWait. Same.
3. **Rendered vs generated frames**: FrameType, FPS-App vs FPS-Display; show "unavailable" rather than dividing by a multiplier, since Dynamic MFG varies it. Same.
4. **Animation error / frame pacing**: MsAnimationError, MsBetweenDisplayChange. Same.
5. **Input latency**: MsClickToPhotonLatency, MsPCLatency where instrumented. Same.
6. **Shader-compile stutter attribution**: PresentMon 2.6 PSO metrics. Same.
7. **DPC/ISR latency per driver**: kernel logger DPC + INTERRUPT with image load events. Admin (PK).
8. **Per-process GPU engine and VRAM use**: PDH "GPU Engine" and "GPU Process Memory" counters. Unelevated (PK).
9. **VRAM budget pressure**: IDXGIAdapter3::QueryVideoMemoryInfo (budget vs usage) or "GPU Adapter Memory" counters. Unelevated (PK).
10. **Per-core frequency and throttling**: "Processor Information" % Processor Performance, % Performance Limit. Unelevated (PK).
11. **Core parking and hybrid/V-Cache placement**: Parking Status counter, GetSystemCpuSetInformation (EfficiencyClass), per-thread ideal core. Unelevated (PK).
12. **X3D/APO preconditions check**: Game Mode on, Game Bar present, Balanced plan, chipset driver/service running; registry and service queries. Unelevated (PK).
13. **Hard-fault and standby-list pressure**: Memory Pages Input/sec, Standby Cache counters, per-process hard faults. Unelevated (PK).
14. **Thermal throttle signal**: "Thermal Zone Information" counters; the WMI class MSAcpi_ThermalZoneTemperature needs admin per one guide. Counter access unverified.
15. **GPU vendor telemetry** (power, hotspot, fan, power-limit flags): NVML/NVAPI, ADLX, IGCL. Unelevated (PK).
16. **Storage wear, temperature, latency**: MSFT_StorageReliabilityCounter plus PhysicalDisk Avg. Disk sec/Transfer. Reliability counters probably need admin (unverified).
17. **PCIe link downgrade detection** (GPU at x8 or Gen3): DEVPKEY current vs max link. Unelevated unverified.
18. **WHEA trend scoring**: count events 17/47 by component (PCIe root port, memory, CPU) over time, not just presence. Unelevated (PK).
19. **Driver age and configuration audit**: Win32_PnPSignedDriver dates, HAGS, VBS/Memory Integrity, VRR, power plan. Unelevated (PK).
20. **Capture comparison**: before/after runs with a percentile table and "what changed", the CapFrameX model. No privilege.

Design note: consuming the PresentMon service API gives items 1 to 6 plus 15 in one dependency, but the 2.5.0 withdrawal shows the shared service can conflict between apps.

## C. Not verified

- Whether PresentMon API clients run without Performance Log Users or admin: undocumented; unelevated use is an inference from 2.3.1.
- CSV column list came through a summarising fetch; prefixes look inconsistent (DisplayLatency, VideoBusy without "Ms") and no PSO columns appear although 2.6.0 says PSO metrics reach CSV. Check the raw file.
- Elevation for storage reliability counters, thermal-zone counters and PCIe DEVPKEYs: no Microsoft source found.
- WHEA event 19 meaning; memory-error, battery and driver-age mechanisms were not researched beyond PK.
- Windows scheduler changes: a blog claims a 25H2 thread-priority regression fixed by KB5095093 (https://byteryft.netlify.app/blog/kb5095093-gaming-performance-windows-11-25h2-fix/); no Microsoft confirmation. No primary source found for 24H2 Zen 5 branch-prediction changes.
- Smooth Motion on RTX 30: sources conflict.
- 9950X3D2 not using the V-Cache optimizer: one secondary source.
- Intel "iBOT" game list: one non-Intel source.
- Nothing current found for: Adrenalin overlay frame-generation metrics, Game Bar performance changes in 2026, HWiNFO sensor/driver changes, Special K 2026 releases, Park Control, Microsoft PC Manager, ISLC's current usefulness, GPU temperature in Task Manager (shipped earlier; not re-checked).
- "Best in class" design rankings come from low-quality listicles; treat the RTSS/CapFrameX consensus as soft.
