# Feature sets of Windows PC performance monitoring, diagnosis and "optimisation" tools (state as of November 2026)

Research date: 2026-11-21. Confidence key used on every finding: **[high]** = read on the primary source during this research; **[medium]** = reputable secondary source, or a primary source seen only as a search-result excerpt; **[low]** = forum/community evidence, vendor-interested source, or inferred. Community sources are flagged as such. Where a page could not be fetched this is stated; nothing has been filled in from memory. Release dates read from GitHub pages showed day and month only; the year (2026) is inferred from context and marked where it matters.

---

## 1. What features do these tools offer, and which are most valued? (feature matrix)

### Takeaway
The market splits into five families that barely overlap: (a) sensor monitors/overlays (Afterburner+RTSS, HWiNFO, vendor overlays, Steam, Game Bar), (b) frame-capture analysers built on PresentMon (PresentMon itself, CapFrameX, FrameView), (c) stress/stability testers (OCCT), (d) process "governors" and boosters (Process Lasso, Razer Cortex), and (e) niche latency checkers (LatencyMon). Only NVIDIA's G-Assist and LatencyMon attempt a plain-language verdict; no tool in the survey combines continuous monitoring, workload detection, CPU-vs-GPU-bound classification, and explained findings for all GPU vendors.

### Feature matrix
Legend: **Y** = offered (evidence in Cited Findings below); **P** = partial / paid tier / beta; **–** = not offered according to the sources read; **?** = not verified in this research (page unreachable or not covered; do not treat as "no").

| Tool | FPS / frame-time overlay | Per-frame capture to file | 1% low / percentile stats | CPU-vs-GPU-bound signal (GPU Busy etc.) | Latency metric | Hardware sensors (temp/power/fan) | Per-process resource view | Logging / export | Alerts / rules | Run comparison / history | Stress test | Changes system settings ("optimises") | Plain-language verdict |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| MSI Afterburner + RTSS | Y (via RTSS) | ? | Y (time-based "integral" 1% low) | – | P (Reflex latency monitoring added in a recent build) | Y | – | ? | ? | – | P (Kombustor, OC Scanner) | Y (GPU OC, fan curve) | – |
| HWiNFO | P (built-in OSD since v8.00; some OSD features Pro-only) | – | – | – | – | Y (very broad) | – | Y (CSV; XML/HTML reports) | Y | – | – | – | – |
| CapFrameX | Y (own renderer, RTSS, hook-free) | Y | Y (percentiles, x% low average and integral) | P (uses PresentMon data; Animation Error added) | P (PC latency beta, can return NaN) | Y (LibreHardwareMonitor + PawnIO) | – | Y | – | Y (comparison tab, aggregation, cloud share) | – | – | – |
| Intel PresentMon (app + service) | Y | Y (CSV, ETL) | Y | Y (GPU Busy, CPU Busy/Wait, GPU Wait) | Y (click-to-photon, all-input-to-photon, PC latency beta, instrumented) | Y (via vendor APIs) | – | Y | – | – | – | – | – |
| NVIDIA app (ex-GeForce Experience) | Y | – | P (1% low in overlay) | P (G-Assist reports bottleneck) | Y (PC latency, Reflex Analyzer) | Y (CPU temp/clock/power added in 11.0.9) | – | ? | – | P (G-Assist charts) | – | Y (optimal settings, auto GPU tune, DLSS override) | P (G-Assist) |
| AMD Software: Adrenalin | Y | – | ? | – | ? | Y | – | Y (interval 0.25–5 s) | ? | ? | ? | Y | – |
| Process Lasso | – | – | – | – | P (LatencyTest added in v19) | – | Y | Y (process/activity log) | Y (Watchdog rules) | – | – | Y (priority, affinity, CPU sets, power plan) | – |
| LatencyMon | – | – | – | – | Y (DPC/ISR/kernel timer, hard page faults) | – | P (drivers/processes responsible) | Y (text report) | – | – | – | – | Y (suitability for real-time audio) |
| Windows Task Manager / Game Bar | P (Game Bar Performance widget: FPS) | – | – | – | – | P (CPU/GPU/RAM/VRAM utilisation) | Y (Task Manager; Game Bar Resources widget) | ? (Performance Monitor not verified) | – | – | – | P (Efficiency mode, Game Mode) | P (startup impact High/Medium/Low) |
| OCCT | – | – | – | – | – | Y | – | P (reports and CSV in paid tiers) | – | P (certificates) | Y (CPU, memory, 3D, VRAM, power, storage) | – | P (pass/fail, error counts) |
| Razer Cortex | P (FPS counter) | – | – | – | – | – | – | – | – | – | – | Y (kills processes, CPU modes, junk cleaning) | – |
| Steam performance monitor (2025) | Y | – | P (min/max, graph) | – | – | P (CPU/GPU utilisation, GPU temp, VRAM, RAM) | – | – | – | – | – | – | P (VRAM over-capacity shown in red) |
| NVIDIA FrameView | Y | Y | Y | ? | Y (PC latency) | P (power) | – | Y | – | ? | – | – | – |

### Cited Findings

**MSI Afterburner + RivaTuner Statistics Server (RTSS)**
- Afterburner shows GPU core clock, memory clock, temperature, voltage and fan speed live, in the on-screen display and the system tray; the OSD requires RTSS to be installed. [medium] — [MSI support guide](https://us.msi.com/support/technical_details/vga_msi_utility_afterburner)
- Custom fan curves (not on laptop GPUs) and OC Scanner one-click overclocking (about 30 minutes) are core features. [medium] — [MSI support guide](https://us.msi.com/support/technical_details/vga_msi_utility_afterburner)
- RTSS supplies frame-rate and frame-time monitoring for DirectX, OpenGL and Vulkan applications, to its own OSD or to client apps. [medium, search excerpt; the Guru3D page itself returned HTTP 403] — [Guru3D RTSS listing](https://www.guru3d.com/files-details/rtss-rivatuner-statistics-server-download.html)
- Afterburner 4.6.6 with RTSS 7.3.7 shipped around 1 October 2025 as the first stable release in roughly two years. [medium] — [TechPowerUp](https://www.techpowerup.com/341521/msi-pushes-afterburner-4-6-6-stable-update-after-years-of-beta)
- A recent Afterburner update dropped Windows XP support and added NVIDIA Reflex latency monitoring. [medium, headline only] — [Tom's Hardware](https://www.tomshardware.com/software/msi-afterburner-finally-drops-windows-xp-support-latest-update-adds-nvidia-reflex-latency-monitoring)
- Afterburner computes its 1% low with a time-based ("integral") method rather than averaging the slowest 1% of frames. [high, per CapFrameX's developer blog] — [CapFrameX blog](https://www.capframex.com/blog/post/Explanation%20of%20different%20performance%20metrics)
- Microsoft lists MSI Afterburner among apps that may ship the vulnerable WinRing0 driver. [high] — [Microsoft Support](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0)

**HWiNFO**
- HWiNFO offers tray icons, on-screen display, configurable alerts on any monitored value with user-defined actions, and XML/CSV/HTML report export. [medium, search excerpts; hwinfo.com and TechSpot both returned HTTP 403] — [TechSpot listing](https://www.techspot.com/downloads/5245-hwinfo64.html)
- Sensor data is exposed through a Shared Memory interface consumed by RTSS, Rainmeter and Stream Deck. [medium, search excerpt] — [tech-insider.org guide](https://tech-insider.org/?p=41871)
- v8.00 added a fully integrated OSD and dropped Windows XP/Vista support in HWiNFO64; some OSD features are limited to Pro users. [medium] — [KitGuru](https://www.kitguru.net/gaming/joao-silva/hwinfo-is-finally-getting-a-built-in-osd-with-version-8-0); [HWiNFO forum v8.00 thread (403 on fetch, seen as excerpt)](https://www.hwinfo.com/forum/threads/hwinfo-v8-00-released.9590)
- v8.20 (January 2025) introduced parallel (multi-threaded) sensor polling; v8.34 added an indicator of HWiNFO's own CPU usage in the sensors window title. [medium, search excerpts] — [Neowin v8.20](https://www.neowin.net/software/hwinfo-820/); [Neowin v8.34](https://www.neowin.net/software/hwinfo-8345870/)
- Sources disagree on whether automatic sensor logging is free or Pro-only, and on the current build (8.48 vs 8.54 cited in different 2026 guides). [low] — [tech-insider.org](https://tech-insider.org/?p=41871); [tech-insider.org (Swedish)](https://tech-insider.org/sv/hwinfo-overvaka-pc-2026/)
- Microsoft lists HWiNFO among tools potentially affected by the WinRing0 detection. [high] — [Microsoft Support](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0)

**CapFrameX**
- It is a frame-time capture and analysis tool built on Intel PresentMon, with an overlay historically delivered through RTSS. [high] — [capframex.com](https://www.capframex.com/)
- Capture: process list with ignore list, hotkey, fixed capture time, run history, aggregation of several runs into one record with configurable outlier detection. [high] — [CapFrameX features](https://www.capframex.com/features)
- Analysis: frame-time, FPS and L-shape graphs; configurable statistics (average, percentiles, average lows, min/max); FPS-threshold bar charts; pie charts for stutter, low FPS and frame-time variance; range slider; outlier removal. [high] — [CapFrameX features](https://www.capframex.com/features)
- Comparison tab: bar charts with up to three metrics, relative percentages, grouping by game, overlaid frame-time and L-shape graphs, variance analysis. [high] — [CapFrameX features](https://www.capframex.com/features)
- Sensor logging with selectable sensors and polling period; a report table comparing multiple records; clipboard copy. [high] — [CapFrameX features](https://www.capframex.com/features)
- Synchronisation tab: input-lag analysis and until-displayed-time analysis with dropped-frame pie chart. [high] — [CapFrameX features](https://www.capframex.com/features)
- Cloud: upload records to obtain a shareable ID and download others' records by ID; remote access to the overlay from other devices. [high] — [CapFrameX features](https://www.capframex.com/features)
- Recent releases (GitHub, year inferred as 2026): v1.8.5 (5 May) added an MCP server, portable mode, per-game VRAM and SSD sensors; v1.8.6 (12 Jun) added Animation Error metrics (average and P99) and frame-generation awareness in metrics and comparisons; v1.9.0 (5 Sep) made a hook-free overlay the default and added a system-information dashboard; v1.9.2 (11 Nov, latest stable) added a tile overlay editor, an automatic capture target, and CX-PresentMon 2.6.1. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- v1.7.8 replaced WinRing0 with LibreHardwareMonitor plus an integrated PawnIO install, and moved to PresentMon 2.4 with full frame-generation and multi-frame-generation support. [medium, search excerpt of primary page] — [CapFrameX news 1.7.8](https://www.capframex.com/news/detail/New%20version%201.7.8)
- The AMD FLM click-to-photon latency integration added in 1.9.0 was removed in 1.9.1. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)

**Intel PresentMon (console app, service, capture application)**
- Components: PresentData library (ETW analysis), console application (CSV capture), PresentMon Service (ETW frame data plus vendor hardware telemetry such as power, temperature, utilisation), and a Capture Application GUI with real-time overlay graphs/readouts and per-frame CSV capture; other apps can read the service through the PresentMon API. MIT licensed. [high] — [PresentMon GitHub](https://github.com/GameTechDev/PresentMon)
- Console features: target by process name/ID (repeatable), exclude lists, analysis of saved ETL traces, one CSV per process, hotkey/timed/delayed capture, concurrent named sessions, optional tracking of GPU video engines, input and display. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)
- v2.3.1 runs without administrator rights, adds FPS-Presents / FPS-Display / FPS-App indicators for frame generation, and Intel Arc Battlemage telemetry. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- v2.6.0 (21 Sep, year inferred 2026; latest): D3D12 pipeline-state-object compilation metrics (count, duration, busy %), native AMD/NVIDIA/Intel/WMI telemetry paths, a "Game Experience" overlay preset, reasons shown for unavailable metrics, service CPU use cut by about 78% under load, and removal of the experimental Flash Injector. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- v2.5.0 (first released April 2026) was withdrawn over a downstream compatibility conflict; 2.5.1 fixed a percentile bug in which the 99th percentile reported the maximum. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- Intel's product page (game.intel.com) returned HTTP 403 and could not be read.

**NVIDIA app (successor to GeForce Experience) and Project G-Assist**
- The statistics overlay shows FPS, GPU and CPU utilisation, 1% low FPS, and PC and system latency, with Reflex Analyzer support. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- Game optimisation suggests graphics settings from NVIDIA's cloud data for the user's GPU, CPU and display; one-click automatic GPU tuning; Game Ready/Studio driver updates; DLSS override; Smooth Motion; recording. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- App version 11.0.9 (reported September 2026) added CPU temperature, clock and power to the statistics overlay. [medium; TechPowerUp returned 403, seen as excerpt] — [Guru3D](https://www.guru3d.com/story/nvidia-statistics-overlay-adds-cpu-temperature-power-and-clock-monitoring/); [TechPowerUp](https://www.techpowerup.com/352554/nvidias-statistics-overlay-finally-shows-cpu-temperature-and-power-draw)
- Project G-Assist is a local AI assistant (voice or text) that provides real-time diagnostics, adjusts game settings, tunes power efficiency and charts metrics such as FPS, latency and GPU utilisation. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- G-Assist includes a Framerate Analyzer (suggests ways to raise FPS or names the bottleneck) and a Responsiveness Analyzer (input lag); both need a running game; it now runs on RTX GPUs with 6 GB+ VRAM. [medium, search excerpt of NVIDIA pages] — [NVIDIA G-Assist](https://www.nvidia.com/en-us/software/nvidia-app/g-assist)
- A Windows Central hands-on was strongly negative about G-Assist's launch state and suspected overlay overhead. [medium; article body truncated on fetch, headline and excerpt only] — [Windows Central](https://www.windowscentral.com/hardware/cpu-gpu-components/nvidia-project-g-assist-tested)

**AMD Software: Adrenalin Edition** (AMD support article DH3-038 timed out twice; findings below are from search excerpts)
- Metrics overlay and performance logging are toggled with Ctrl+Shift+O and Ctrl+Shift+L; logs go to a folder under the user's local AppData; sampling interval is configurable from 0.25 to 5 seconds. [medium] — [AMD DH3-038](https://www.amd.com/en/resources/support-articles/faqs/DH3-038.html)
- Original (2017) metric set: FPS, GPU utilisation, clocks, temperature, power, fan speed, CPU utilisation, system RAM. [medium] — [AnandTech](https://www.anandtech.com/show/12147/amd-releases-radeon-software-adrenalin-edition/6)
- A driver known-issues note records the overlay reporting N/A for FPS in various games. [medium] — [TechSpot driver notes](https://www.techspot.com/drivers/driver/file/information/18371/)

**Process Lasso (Bitsum)**
- Features listed by Bitsum: ProBalance (temporarily lowers priority of background processes hogging CPU), Performance Mode (switches to Bitsum Highest Performance power plan), persistent CPU affinities and priorities, CPU Sets, persisting Windows 11 Efficiency Mode, IdleSaver, power-plan automation, Watchdog rules on resource thresholds, disallowed processes, instance limits/balancer, CPU limiter, per-process SMT disable, config profiles, activity logging, a continuous "responsiveness" metric, and a background Process Governor service. [high] — [bitsum.com](https://bitsum.com/)
- Latest version 19.1.0 dated 18 November 2026; v19.0 (3 November 2026) introduced LatencyTest and Interrupt Affinity. [high for version/date on the front page; the v19 blog post URL tried returned 404 so details are unverified] — [bitsum.com](https://bitsum.com/)
- Most features are free; Pro is a one-time lifetime licence. [high] — [bitsum.com](https://bitsum.com/)

**LatencyMon (Resplendence)**
- Measures kernel timer latencies, DPC and ISR execution times, and hard page faults; identifies drivers and processes responsible; produces a detailed report; aimed at checking suitability for real-time audio. Latest version 7.40; Home (free) and Professional editions. [high] — [Resplendence](https://www.resplendence.com/latencymon)

**Windows built-ins (Task Manager, Game Bar)**
- Microsoft describes the Game Bar Performance widget as tracking FPS on screen and breaking down CPU, GPU and RAM use, positioned as removing the need for non-Microsoft tools. [high; page dated June 2026] — [Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/optimize-windows-gaming/4-performance-gaming-features)
- The Game Bar Resources widget (2020) shows which apps are using RAM, CPU and GPU and lets the user end a process without leaving the game. [medium] — [Xbox Wire](https://news.xbox.com/en-us/2020/10/29/xbox-game-bar-update-introducing-resources-widget/)
- Task Manager's startup-impact rating is based on CPU time and disk I/O at boot and shows "Not measured" until enough data exists; third-party sources give conflicting thresholds. [medium/low] — [winhelponline](https://www.winhelponline.com/blog/task-manager-startup-impact-calculated-bootckcl/); [Microsoft Tech Community thread](https://techcommunity.microsoft.com/discussions/windows11/windows-11-task-manager-startup-impact-display-issue/4488387)
- Task Manager Efficiency mode lowers a process's priority and applies EcoQoS so it does not interfere with foreground work. [medium, excerpt of Microsoft devblog] — [Microsoft Performance Diagnostics blog](https://devblogs.microsoft.com/performance-diagnostics/reduce-process-interference-with-task-manager-efficiency-mode/)

**OCCT (OCBase)**
- Tests: CPU, CPU+RAM, Linpack, modular memory test, 3D Adaptive (Unreal Engine based; fixed, variable or transient load), VRAM, storage, power (CPU+GPU to stress the PSU), monitoring-only, and combined tests; per-core CPU testing. [high] — [OCCT personal features](https://www.ocbase.com/personal-features)
- Monitoring of temperatures, voltages and fan speeds; CPU, memory and storage benchmarks; a free latency-and-bandwidth benchmark. [high] — [OCCT personal features](https://www.ocbase.com/personal-features)
- Free edition limits tests to one hour; Test Reports and Stability Certificates require the paid Supporter tiers. [high] — [OCCT personal features](https://www.ocbase.com/personal-features)
- v15 (October 2025) added the storage test/benchmark and an experimental coil-whine detection aid; v17 stable arrived 30 June 2026 with a redesigned memory test, a launcher, and 15–30% lower memory use from streaming monitoring data to disk. [medium] — [OCBase v15 news](https://www.ocbase.com/news/occt-v15-release-storage-test-benchmark-skins); [KitGuru](https://www.kitguru.net/?p=740707); [TechSpot](https://www.techspot.com/news/112972-occt-17-introduces-redesigned-modular-memory-test.html)
- A September 2026 release fixed false error reports from the Linpack test on newer AMD CPUs. [medium] — [PC Games Hardware](https://www.pcgameshardware.de/Ryzen-7-9800X3D-CPU-280948/News/Tuning-Optimierung-Fehler-1554499/)

**Razer Cortex**
- Game Booster stops non-essential processes and apps, offers two CPU modes (disable CPU sleep; prioritise gaming on cores), auto-activates on game launch and restores state afterwards, and includes an FPS counter; System Booster removes junk files. Razer claims higher FPS but publishes no numbers. [high] — [Razer Cortex booster](https://www.razer.com/cortex/booster)

**Notable newer entrants**
- Steam's in-game performance monitor (beta 17 June 2025, later general release) shows FPS with and without frame generation, min/max and graph, CPU utilisation and clock, GPU utilisation and temperature, VRAM and RAM, in four detail levels. [medium] — [TechSpot](https://www.techspot.com/news/108369-steam-beta-adds-new-game-performance-metrics-overlay.html); [Tom's Hardware](https://www.tomshardware.com/video-games/pc-gaming/steam-just-got-a-new-performance-overlay-you-can-now-view-real-fps-alongside-dlss-frs-generated-frames)
- Steam flags VRAM use that exceeds capacity in red. [medium] — [Jon Peddie Research](https://www.jonpeddie.com/news/steams-in-game-overlay-reports-gpu-performance/)
- NVIDIA FrameView 1.7 added overlay customisation and accurate tracking above 800 FPS; it is built on PresentMon. [medium] — [TweakTown](https://www.tweaktown.com/news/109908/nvidia-frameview-1-7-adds-overlay-customization-and-the-ability-to-track-800-fps-performance/index.html)
- Fan Control (V238 onward) ships a PawnIO build of LibreHardwareMonitor instead of WinRing0. [medium] — [Fan Control releases](https://github.com/rem0o/fancontrol.releases)
- CapFrameX exposing an MCP tool set for captures and configuration (v1.8.5/1.8.6) is the only AI-agent integration found among third-party analysers. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)

### Inferences
- The most valued features, judged by what reviewers and tool makers keep building on, are: a low-overhead in-game overlay, per-frame capture with percentile statistics, broad sensor coverage, and (since 2023–24) GPU Busy style CPU/GPU balance. Every serious analyser now sits on PresentMon, so a new app gains credibility and frame-generation correctness by doing the same.
- Platform owners (Steam, Microsoft, NVIDIA, AMD) are absorbing the basic overlay. A new app should not compete on "show FPS and temperatures"; the differentiator is interpretation.
- G-Assist is the nearest competitor to plain-language findings but is NVIDIA-only, needs a capable RTX GPU, runs a local model that takes GPU resources, and reviewed poorly at launch.

### Gaps
- Could not fetch (stated rather than filled from memory): game.intel.com PresentMon page (403); hwinfo.com home page and forum (403); Guru3D RTSS page (403); TechPowerUp NVIDIA overlay article (403); TechSpot HWiNFO and PresentMon pages (403); AMD DH3-038 (timeout twice); Bitsum v19 blog post (404); NVIDIA FrameView user-guide PDF (binary, unreadable); Windows Central G-Assist review, Tom's Hardware HAGS and Steam how-to articles, PC Gamer articles (bodies truncated).
- RTSS frame-rate limiter modes, scanline sync, benchmark mode and plugin system are widely associated with RTSS but were **not verified** here.
- HWiNFO free-vs-Pro boundaries (logging automation, shared-memory time limit, remote monitoring) not verified on the primary licence page.
- Windows Resource Monitor and Performance Monitor (data collector sets, counters) were not researched from Microsoft documentation; no claims are made about them.
- AMD Adrenalin's current (2026) metric list (frame time, percentile, frame-generation lag, per-game averages) not verified.
- No reliable usage or popularity figures were found to rank "most valued" features quantitatively.

---

## 2. Which metrics are treated as most meaningful for gaming performance, and how are they defined and computed?

### Takeaway
Reviewers have moved from average FPS to frame-time distribution (1% / 0.1% lows, percentiles, time spent below thresholds), then to PresentMon's per-frame CPU/GPU breakdown (GPU Busy, CPU Busy/Wait, GPU Wait), animation error, and software latency metrics. Definitions of "1% low" differ between tools, so any app must state its formula.

### Cited Findings
- **Frame time (present-to-present):** PresentMon's MsBetweenPresents is the time between one Present() call and the previous one. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)
- **Displayed frame rate under frame generation:** with FG x2/x3/x4 only MsBetweenDisplayChange reflects the effective frame rate; PresentMon overlays separate FPS-Presents, FPS-Display and FPS-App. [medium / high] — [CapFrameX 1.7.7 notes](https://newreleases.io/project/github/CXWorld/CapFrameX/release/v1.7.7beta); [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- **CPU Busy / CPU Wait:** CPU time spent working on the frame before presenting, and CPU time spent waiting before starting the next frame. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)
- **GPU Busy / GPU Time / GPU Wait / GPU Latency:** GPU Busy is the time at least one GPU engine was executing the target process's work for the frame; GPU Time is total GPU working time; GPU Wait is GPU idle time within the frame; GPU Latency is time from frame start until the GPU begins work. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)
- **CPU-bound vs GPU-bound rule of thumb:** if frame time is clearly longer than GPU Busy, the GPU is idling and the limit is on the CPU/platform side; if the two are close, the GPU is the limit. [medium] — [TweakTown](https://www.tweaktown.com/news/92908/intel-is-changing-how-gpu-performance-measured-with-the-new-busy-metric-in-presentmon/); [Club386](https://www.club386.com/intel-sets-sights-on-identifying-gaming-bottlenecks-with-updated-presentmon-frame-analysis-tool)
- **Caveats on that rule:** a gap can also come from a frame cap, V-Sync or engine limits, and CPU utilisation need not reach 100% for a CPU limit. [medium/low, secondary guides] — [Wccftech guide](https://wccftech.com/how-to/cpu-or-gpu-bottleneck-how-to-diagnose-whats-really-limiting-your-gaming-performance/)
- **GPU Wait** was added because a GPU that looks busy may still be waiting on the CPU between render operations. [high] — [Gamers Nexus, 2 Apr 2024](https://gamersnexus.net/gpus-cpus-deep-dive/fps-benchmarks-are-flawed-introducing-animation-error-engineering-discussion)
- **HAGS distorts GPU timing:** with hardware-accelerated GPU scheduling on, GPU execution metrics can read about 0.5 ms high in GPU-bound cases. [high] — [PresentMon GitHub](https://github.com/GameTechDev/PresentMon)
- **1% and 0.1% lows (Gamers Nexus):** GN introduced them in 2014 as averages of the worst 1% and 0.1% of data, and notes they are still averages that can smooth over problems, so it also uses frame-time plots. [medium, excerpt of GN article] — [Gamers Nexus methodology piece](https://gamersnexus.net/gpus-gn-extras-cpus/problem-gpu-benchmarks-reality-vs-numbers-animation-error-methodology-white)
- **Three incompatible "lows":** (1) percentile P1 = the FPS that 99% of frames exceed, frame-count based, ignores how long slow frames lasted; (2) "x% low average" = mean of the slowest x% of frames, always lower than the matching percentile; (3) "x% low integral" = FPS the game was below for x% of total time, used by Afterburner and by CapFrameX since 1.5.3. [high] — [CapFrameX blog](https://www.capframex.com/blog/post/Explanation%20of%20different%20performance%20metrics)
- **Why it matters:** four 500 ms frames in a 20-second run barely move a frame-count percentile yet occupy 10% of the time; CapFrameX therefore shows time spent below FPS thresholds and advises always naming the tool and metric. [high] — [CapFrameX blog](https://www.capframex.com/blog/post/Explanation%20of%20different%20performance%20metrics)
- **Animation error / simulation time error:** PresentMon defines it as the difference between the previous frame's CPU delta and its display delta; GN/Intel present it as a stutter measure that catches a game feeling bad despite good frame times. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md); [Gamers Nexus](https://gamersnexus.net/gpus-cpus-deep-dive/fps-benchmarks-are-flawed-introducing-animation-error-engineering-discussion)
- **Latency metrics in PresentMon:** click-to-photon (earliest mouse click contributing to the frame until display), all-input-to-photon (keyboard or mouse), display latency (frame start to on-screen), plus beta PC latency and an instrumented frame-start-to-display latency. [high] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)
- **Software latency is not true click-to-photon:** it lacks external capture of the display's light output; Intel planned an open hardware Latency Measurement Tool as an alternative to NVIDIA's LDAT. [high] — [Gamers Nexus](https://gamersnexus.net/gpus-cpus-deep-dive/fps-benchmarks-are-flawed-introducing-animation-error-engineering-discussion)
- **PC latency in consumer overlays:** NVIDIA's overlay exposes PC latency and system latency alongside 1% low FPS. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- **PSO compilation metrics** (count, duration, busy %) arrived in PresentMon 2.6.0, giving a direct signal for shader-compilation stutter on D3D12. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- **Stutter/variance views:** CapFrameX presents stutter share, low-FPS share and frame-time variance as pie/stacked charts and an L-shape (sorted frame-time) curve. [high] — [CapFrameX features](https://www.capframex.com/features)

### Inferences
- A diagnosis app that says "CPU is saturated" from utilisation alone will be wrong in common cases (single-thread-bound games at 20–30% total CPU). The defensible classification uses per-frame GPU Busy vs frame time, with guards for frame caps/V-Sync and a correction or warning when HAGS is on.
- Frame-generation awareness (reporting app-rendered and displayed FPS separately) is now table stakes; Steam and PresentMon both do it.
- Reporting time below a threshold (for example seconds spent below 60 FPS) is more intuitive for plain-language findings than percentiles and is under-used outside CapFrameX.
- PSO compile counts make "stutter is shader compilation, not your hardware" a finding that is now technically possible.

### Gaps
- Hardware Unboxed's and Digital Foundry's own written definitions of 1% lows were not located; GN's exact formula (per frame vs per time slice) was seen only as an excerpt.
- NVIDIA's formal definition of PC Latency (what it includes versus full system latency, reliance on Reflex markers) could not be read: the FrameView 1.7 guide PDF was not machine-readable.
- Intel's own explanatory page for GPU Busy returned 403; the rule of thumb above rests on secondary coverage.
- No source found that quantifies how often the GPU Busy heuristic misclassifies.

---

## 3. Which marketed "optimisations" have evidence of real benefit, and which do little or harm?

### Takeaway
Independent testing supports only a few interventions, and mostly conditionally: closing or de-prioritising genuinely heavy background work on constrained hardware, correct power-plan and Game Mode/Game Bar state on specific CPUs (dual-CCD Ryzen X3D), and vendor scheduling fixes. Memory cleaners, generic game boosters, HAGS-for-FPS, global timer-resolution tools and Ultimate Performance plans show nil-to-negligible measured gains, and some carry risk. Rigorous recent tests from the named outlets are scarce for several of these claims.

### Evidence table

| Tweak | Evidence found | Verdict | Confidence |
|---|---|---|---|
| Memory cleaners / standby-list clearing | Explanatory analyses only; no controlled benchmark located | No demonstrated benefit; mechanism can cause paging. Narrow edge case under real memory pressure | medium |
| "Game boosters" that kill processes | 2015 test: 3DMark score unchanged; vendor publishes no numbers | Negligible on healthy systems | medium |
| Closing heavy background load (what boosters approximate) | PCWorld 2017: minimum FPS collapsed under background load on a weak laptop | Real, but only when background load is real and hardware is tight | high |
| Registry tweaks | No reputable tests found | Unevidenced | — (gap) |
| Timer-resolution tools | Microsoft docs and Bruce Dawson: per-process since Windows 10 2004 | Largely obsolete for other processes; can cost power | high |
| Disabling services / debloating | Mixed small-sample tests; vendor numbers | Unproven; sometimes small gains on old CPUs | low |
| Power plans | GN 2017: about 5% worst case on early Ryzen; modern guidance is Balanced | Situational; "Ultimate" has no gaming evidence | medium |
| Windows Game Mode | PCWorld 2017; Microsoft description | Helps under contention; neutral otherwise; required for X3D parking | high/medium |
| HAGS | GN 2020, Tom's 2020, Puget 2023, Microsoft | No meaningful FPS change; needed for DLSS frame generation | high |
| Core parking / affinity | X3D mechanism documented; reliability complaints; APO vendor data | Matters on specific CPUs; manual tweaks risky | medium/low |
| Process-priority changes | Anecdotes; one PC Gamer test not readable | Unproven; Realtime discouraged | low |

### Cited Findings

**Memory cleaners and standby-list clearing**
- Memory optimisers work by calling EmptyWorkingSet or by allocating then freeing a large block, which pushes data to the page file and discards cache; the result is later slowdowns when data is read back. Windows already reclaims cache when needed. [medium; article from 2014] — [How-To Geek](https://www.howtogeek.com/171424/why-memory-optimizers-and-ram-boosters-are-worse-than-useless)
- Bitsum (maker of Process Lasso) itself criticises the RAM-optimiser market and notes the standby list is a disk cache that refills as the system is used. [medium, excerpt] — [Bitsum SmartTrim article](https://bitsum.com/?p=2933)
- The case for Intelligent Standby List Cleaner is limited to stutter caused by a near-empty free list with a large standby list. [medium, excerpt] — [gHacks](https://www.ghacks.net/2018/10/29/remove-stutter-in-windows-10-games-with-intelligent-standby-list-cleaner/)
- A user with 32 GB reported ISLC itself causing stutter by repeatedly purging a fast-refilling standby list. [low, community] — [Tom's Hardware forum](https://forums.tomshardware.com/threads/standby-memory-keeps-maxing-out-super-quickly.3645593/?view=votes)

**Game boosters**
- A 2015 comparison found 3DMark Fire Strike at 3072 with Razer Cortex versus 3074 at default, and concluded users were unlikely to notice improvements. [medium, excerpt; old] — [gHacks](https://www.ghacks.net/2015/05/23/do-game-boosters-improve-pc-gaming-performance/)
- Razer's own page claims FPS increases from managing Windows and non-essential apps but gives no figures. [high] — [Razer](https://www.razer.com/cortex/booster)
- A 2026 blog claiming 0–4% gains across boosters is from a company selling a competing product and names no studies. [low] — [ExitLag blog](https://www.exitlag.com/blog/tech-does-game-booster-really-work/)

**Windows Game Mode**
- Microsoft says Game Mode temporarily reallocates resources away from background processes such as Windows Update and suppresses their notifications, and that Windows enables it automatically for most games. [high] — [Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/optimize-windows-gaming/4-performance-gaming-features)
- PCWorld (4 April 2017): with no background tasks Game Mode made virtually no difference; with YouTube, Spotify and antivirus running on a modest laptop, minimum FPS that had fallen below 10–12.5 FPS recovered to roughly playable levels, and one game gained about 22% average FPS; it also made the background video stutter. [high] — [PCWorld](https://www.pcworld.com/article/406291/tested-windows-10s-game-mode-makes-unplayable-games-playable-sometimes.html)
- A 2025 Windows 11 25H2 laptop test found differences within noise (Cyberpunk 2077: 82.4/61.7 off vs 82.9/62.1 on, average/1% low). [low; single small outlet] — [iGeeksBlog](https://www.igeeksblog.com/turning-off-windows-game-mode-improved-gaming-performance/)
- On dual-CCD Ryzen X3D CPUs, AMD's core parking depends on the chipset driver, BIOS, Windows Game Mode and Xbox Game Bar's game detection. [medium/low] — [TechSpot 9950X3D review](https://www.techspot.com/review/2965-amd-ryzen-9-9950x3d/); [Beyond3D forum (community)](https://forum.beyond3d.com/threads/amd-execution-thread-2024.63467/page-27)

**Hardware-accelerated GPU scheduling (HAGS)**
- Microsoft (30 June 2020): HAGS moves frequent GPU scheduling work to a GPU-based scheduling processor; users should not notice significant changes; no gains are quantified. [high] — [DirectX Developer Blog](https://devblogs.microsoft.com/directx/hardware-accelerated-gpu-scheduling/)
- Gamers Nexus (4 July 2020): no meaningful change (Hitman 2 138 vs 137.6 FPS; F1 2019 down about 2.4% on an i3-10100; GTA V 93 vs 94), plus one severe Red Dead Redemption 2 frame-time regression attributed to a bug. [high] — [Gamers Nexus](https://gamersnexus.net/guides/3599-windows-10-hardware-accelerated-gpu-scheduling-benchmarks)
- Tom's Hardware's 2020 five-game test found mixed, mostly negligible effects. [medium; body truncated on fetch] — [Tom's Hardware](https://www.tomshardware.com/uk/news/gpu-hardware-scheduling-tested)
- Puget Systems (2023) found little to no impact in content-creation apps. [medium] — [Puget Systems](https://www.pugetsystems.com/labs/articles/impact-of-hardware-accelerated-gpu-scheduling-on-content-creation-performance/)
- DLSS Frame Generation requires HAGS to be enabled. [medium; press and game-support pages, not NVIDIA's own doc] — [Tom's Hardware](https://www.tomshardware.com/how-to/enable-frame-generation-windows-10); [CD Projekt Red support](https://support.cdprojektred.com/en/cyberpunk/pc/saves/issue/2369/how-to-enable-dlss-frame-generation)

**Timer resolution**
- Before Windows 10 version 2004 timeBeginPeriod set a global resolution; from 2004 it no longer affects global timer resolution, and processes that did not call it get no guarantee above the default. [high] — [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod)
- From Windows 11, a process whose window is minimised, fully occluded or otherwise invisible/inaudible is not guaranteed its requested higher resolution. [high] — [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod)
- Microsoft warns higher resolution can reduce overall performance through more frequent scheduling and can block CPU power-saving states, and does not improve the high-resolution performance counter. [high] — [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod)
- Bruce Dawson (October 2020): global tools such as TimerResolution will work less well after the change; a registry value reported by commenters restores global behaviour on Windows 11, which he does not recommend outside testing. [high] — [Random ASCII](https://randomascii.wordpress.com/2020/10/04/windows-timer-resolution-the-great-rule-change/)

**Power plans**
- Gamers Nexus (6 April 2017): Windows Balanced was too aggressive with core parking on first-generation Ryzen, trailing High Performance by about 5% in the worst cases; AMD's Ryzen Balanced plan disabled parking and set a 90% minimum processor state. AMD's own figures (3.3% to 21.6%) were not independently verified by GN. [high] — [Gamers Nexus](https://www.gamersnexus.net/news-pc/2870-ryzen-power-plan-update-min-frequency-90-pct)
- Legit Reviews measured 1.6% at 1080p and nothing at 4K from the Ryzen Balanced plan in one game. [medium, excerpt] — [Legit Reviews](https://www.legitreviews.com/amd-ryzen-balanced-power-plan-benchmarked_193344/3)
- For current dual-CCD X3D parts AMD's guidance is the standard Balanced plan so its driver can park the second CCD; at least one reviewer found this did not help and tested with High Performance instead. [medium] — [Notebookcheck 9950X3D review](https://www.notebookcheck.net/AMD-Ryzen-9-9950X3D-Review-Ryzen-7-9800X3D-levels-of-gaming-performance-and-power-efficiency-for-50-markup-over-the-Ryzen-9-9950X.976049.0.html)
- Ultimate Performance was introduced in Windows 10 1803 for workstations to reduce micro-latency; secondary sources describe battery cost and no gaming evidence was found. [medium/low, secondary] — [winhelponline](https://www.winhelponline.com/blog/what-is-ultimate-performance-plan-in-windows-10-power-options/)

**Core parking, affinity and scheduling aids**
- Users report Game Bar failing to recognise some games so parking does not engage on 7950X3D/9950X3D, and freezes when forcing affinity with Process Lasso. [low, community] — [EA forums](https://forums.ea.com/discussions/battlefield-6-technical-issues-en/9950x3d-core-parking/12741808/replies/12763769); [ASUS ROG forum](https://rog-forum.asus.com/t5/gaming-motherboards/rog-crosshair-x870e-hero-and-9950x3d-gaming-adaptive-ccd-parker/td-p/1119253)
- PC Gamer (4 November 2024) tested ASUS's Turbo Game Mode for AMD CPUs and advised against using it. [medium; headline and standfirst only, body truncated] — [PC Gamer](https://www.pcgamer.com/hardware/processors/ive-tested-asus-new-turbo-game-mode-for-amd-cpus-and-my-verdict-is-simple-dont-use-it)
- Intel claims up to 14% higher game performance from Application Optimization (APO) on Core Ultra 200S; early 14900K figures of 12–32% came from Intel and user tests. [medium/low; vendor claims] — [TweakTown](https://www.tweaktown.com/news/107612/intel-apo-support-expands-for-core-ultra-200-series-cpus-boosts-fps-by-up-to-14/index.html); [Tom's Hardware](https://www.tomshardware.com/news/application-optimizer-31-percent-higher-fps-on-i9-14900k)

**Process priority**
- Bitsum's main evidence for ProBalance is a synthetic CPUEater demo quoted from Betanews (Chrome launch 30–40 s vs under 1 s under a 48-thread load); no game benchmarks are given. [high, on vendor page] — [bitsum.com](https://bitsum.com/)
- Bitsum staff state Process Lasso cannot always raise performance on well-tuned PCs. [low, vendor forum] — [Bitsum community](https://community.bitsum.com/forum/index.php?msg=29256)
- Microsoft's own Efficiency mode works by lowering background-process priority and applying EcoQoS, indicating de-prioritising background work (not raising the game) is the vendor-endorsed direction. [medium] — [Microsoft Performance Diagnostics blog](https://devblogs.microsoft.com/performance-diagnostics/reduce-process-interference-with-task-manager-efficiency-mode/)
- PC Gamer tested claims that Discord's default process priorities hurt esports performance. [medium for existence; results unreadable, body truncated] — [PC Gamer](https://pcgamer.com/hardware/some-users-are-claiming-discords-default-process-priorities-are-causing-performance-problems-in-esports-games-so-ive-tested-it-myself-to-see-whats-going-on)

**Disabling services / debloating**
- PC Games Hardware's Nano11 comparison found the stripped build felt snappier but called its gaming results open to interpretation. [medium, German source excerpt] — [PCGH](https://www.pcgameshardware.de/Windows-Software-277633/News/Standard-gegen-Nano-Debloat-Gaming-Performance-1472429/)
- One AtlasOS test showed a 22 FPS average lead in Counter-Strike 2 on a Ryzen 5 2600X but only 1 FPS in Hogwarts Legacy. [low; single small outlet] — [Noticias3D](https://www.noticias3d.com/noticia/99377/windows-11-frente-atlasos-gaming.html)
- TechSpot's Windows 10 vs 11 testing treats few-percent gaps as margin of error, a useful yardstick for such claims. [medium, excerpt] — [TechSpot](https://www.techspot.com/article/3081-windows-11-vs-windows-10-gaming/)

### Inferences
- The evidence favours an app that **diagnoses and recommends reversible, specific actions** ("this background process used 25% of the GPU during your session") over one that applies blanket tweaks. The only booster-style action with tested benefit is removing real contention, which a diagnosis app can identify precisely rather than killing processes indiscriminately.
- High-value, evidence-backed checks a diagnosis app could run: Game Mode on; Game Bar present and chipset driver installed on dual-CCD X3D CPUs; power plan not stuck on a non-default plan that breaks vendor parking; HAGS state (relevant to frame generation and to interpreting GPU timings); Intel APO availability.
- Offering memory cleaning, timer-resolution forcing or "Ultimate Performance" switching would align the product with snake oil and contradict Microsoft documentation.
- Because most tweak evidence is old (2015–2020) or anecdotal, a built-in before/after measurement feature would let users generate better evidence than the press currently provides.

### Gaps
- No tests by Gamers Nexus, Hardware Unboxed or Digital Foundry were found for memory cleaners, game boosters, registry tweaks, timer resolution, process priority or service disabling. Absence in this search is not proof none exist (much of their work is video-only).
- No reputable controlled test of registry tweaks (for example scheduler or network throttling values) was found.
- No controlled gaming benchmark of forced 0.5 ms timer resolution on Windows 11 was found.
- TechPowerUp HAGS testing was not found; Tom's Hardware's HAGS numbers and PC Gamer's priority and Turbo Game Mode numbers could not be read.
- Microsoft's dedicated Game Mode support page returned 404 and the Xbox support page rendered empty, so the commonly repeated claims that Game Mode blocks driver installs and restart prompts are **unverified** here.
- A claim that Microsoft warns against Realtime priority appeared in a search summary without a traceable Microsoft URL; not included as a finding.
- No recent independent multi-game test of Balanced vs High Performance vs Ultimate on current CPUs was found.

---

## 4. What do users most often complain is missing or badly done?

### Takeaway
The best-documented pain points are kernel-driver security (WinRing0 and its fallout with Defender and anti-cheat), monitoring that itself causes stutter, overlays that break or are blocked in games with anti-cheat, unreliable newer metrics, and numbers that mean different things in different tools. Evidence for "cluttered interfaces" and "no explanation" is indirect.

### Cited Findings

**Driver security (WinRing0)**
- Microsoft states of the WinRing0 alert: "This detection is valid." It cites CVE-2020-14979, and lists CapFrameX, EVGA Precision X1 (older), FanCtrl, HWiNFO, Libre Hardware Monitor, MSI Afterburner, Open Hardware Monitor, OpenRGB, OmenMon, Panorama9, SteelSeries Engine and ZenTimings among affected tools; the offered workaround (a Defender exclusion) is explicitly not recommended. [high] — [Microsoft Support](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0)
- WinRing0 dates from 2007, was abandoned by its author in 2010, and the widely used 1.2.0 build is from 2008; Defender began flagging it in early 2025, Microsoft paused the block, and it was expected to return. Kernel driver signing now needs EV certificates that small developers struggle to afford. [high] — [Gamers Nexus, 17 Apr 2025](https://gamersnexus.net/features/insecure-code-vs-entire-rgb-industry-winring-0-driver-ft-wendell-level1-techs)
- Easy Anti-Cheat flags such drivers because they can read and write memory. [high, per GN] — [Gamers Nexus](https://gamersnexus.net/features/insecure-code-vs-entire-rgb-industry-winring-0-driver-ft-wendell-level1-techs)
- OCBase announced (13 March 2025) its own closed-source replacement, later named 0Ring, free for non-commercial community use; OCBase later said Microsoft had signed it. [high for announcement; medium for signing] — [OCBase announcement](https://ocbase.com/news/winring-driver-alternative-announcement); [OCBase news](https://rec.ocbase.com/news)
- PawnIO has become the common replacement (Fan Control, LibreHardwareMonitor, CapFrameX, ZenTimings, OhmGraphite), but must be installed as a driver and has its own anti-cheat friction: Fan Control V259 cites a PawnIO update intended to fix a FACEIT issue. [medium] — [Fan Control releases](https://github.com/rem0o/fancontrol.releases); [Neowin Fan Control V259](https://www.neowin.net/amp/fan-control-v259/)
- CapFrameX 1.8.7 beta notes WinRing0 (still used by its PMC reader plugin) may be blocked by Defender and that counters can fail with VBS/HVCI active. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)

**Monitoring overhead and sensor-induced stutter**
- A HWiNFO forum thread attributes game stutter to slow motherboard embedded-controller sensors and, per a moderator, to GPU power sensors on some NVIDIA drivers; the advice is to disable those sensors. [low, community/vendor forum] — [HWiNFO forum](https://www.hwinfo.com/forum/threads/stuttering-in-games.6562)
- TechPowerUp forum users report Afterburner's Power and Power Percent readings hurting 1% lows; both HWiNFO and Afterburner include profiling to find slow sensors. [low, community] — [TechPowerUp forum](https://techpowerup.com/forums/goto/post?id=5404949)
- PresentMon 2.6.0 cut service CPU use by about 78% under load and now polls only metrics that clients consume, showing overhead was a real concern for the reference tool. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- CapFrameX warns reviewers not to benchmark with its hook-free overlay because hiding it can cause frame-time spikes. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- OCCT v17 reduced its own memory use 15–30% by streaming monitoring data to disk. [medium] — [KitGuru](https://www.kitguru.net/?p=740707)

**Overlays, hooks and anti-cheat**
- Players report RTSS/Afterburner overlays blocked or crashing under EA anti-cheat and Easy Anti-Cheat titles, with inconsistent experiences and fixes such as updating RTSS. [low, community] — [EA forums (Apex)](https://forums.ea.com/discussions/apex-legends-general-discussion-en/ea-anti-cheat-and-msi-after-burner--rivatuner-statistics-server/5763218); [Steam discussion (Space Marine 2)](https://steamcommunity.com/app/2183900/discussions/0/4763207599014817750)
- Overwolf documents conflicts between its overlay and RivaTuner. [medium, vendor support article title] — [Overwolf support](https://support.overwolf.com/support/solutions/articles/9000177860-overwolf-and-conflicts-with-rivatuner)
- CapFrameX moved to a hook-free overlay by default in 1.9.0 and re-introduced its in-game renderer only as experimental with signed binaries and per-game compatibility profiles. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- AMD community posts report broken game performance with Adrenalin metric overlays enabled. [low, community] — [AMD community](https://community.amd.com/t5/pc-graphics/broken-game-performance-when-using-adrenaline-metric-overlays/m-p/757282)

**Inaccurate or inconsistent numbers**
- PresentMon shipped a bug where the 99th percentile reported the maximum (fixed in 2.5.0/2.5.1). [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- CapFrameX's PC latency metric can return invalid (NaN) values under some conditions. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- "1% low" is computed three different ways across tools, so identical captures yield different numbers. [high] — [CapFrameX blog](https://www.capframex.com/blog/post/Explanation%20of%20different%20performance%20metrics)
- Steam's CPU maximum can exceed 100% when the CPU boosts above base clock. [medium] — [TechSpot](https://www.techspot.com/news/108369-steam-beta-adds-new-game-performance-metrics-overlay.html)
- AMD's overlay has reported N/A for FPS in various games. [medium] — [TechSpot driver notes](https://www.techspot.com/drivers/driver/file/information/18371/)
- Blur Busters forum users allege LatencyMon's own driver adds overhead, misses some ISRs/DPCs, and disagrees with xperf traces. [low, community; unverified] — [Blur Busters forum](https://forums.blurbusters.com/viewtopic.php?p=115089)
- OCCT's Linpack test produced false instability errors on newer AMD CPUs until a September 2026 fix. [medium] — [PC Games Hardware](https://www.pcgameshardware.de/Ryzen-7-9800X3D-CPU-280948/News/Tuning-Optimierung-Fehler-1554499/)

**Access, friction and limits**
- PresentMon requires membership of the Performance Log Users group; without admin rights, other accounts' or short-lived processes show as unknown. [high] — [PresentMon GitHub](https://github.com/GameTechDev/PresentMon)
- OCCT's free tier caps tests at one hour and paywalls reports and certificates. [high] — [OCCT personal features](https://www.ocbase.com/personal-features)
- Dual-CCD X3D owners complain Game Bar's game detection is unreliable, leaving them unsure whether parking is working. [low, community] — [Bitsum community](https://community.bitsum.com/forum/index.php?msg=75517)
- G-Assist requires the NVIDIA overlay and briefly consumes GPU resources while it runs. [medium] — [Windows Central](https://www.windowscentral.com/hardware/cpu-gpu-components/nvidia-project-g-assist-tested)

### Inferences
- **Avoiding a third-party kernel driver is a product feature.** A diagnosis app that relies only on ETW (PresentMon), vendor user-mode APIs (NVAPI/ADL/IGCL), WMI and performance counters sidesteps Defender flags and most anti-cheat friction, at the cost of some low-level sensors (motherboard voltages, some CPU MSR data).
- **No injected overlay by default** avoids the largest class of game-breakage complaints; a separate window, tray view or hook-free overlay is the safer default.
- Self-measurement ("this app is using X% CPU") and conservative polling of expensive sensors (GPU power, EC) address a known complaint; HWiNFO already shows its own CPU use.
- Users evidently lack a way to confirm that vendor scheduling features are actually working; a "core parking is/is not engaging for this game" finding would answer a recurring forum question.
- The need for explanation is evidenced indirectly: tool makers write long blog posts to explain their own metrics, and platform vendors are adding AI assistants to interpret them.

### Gaps
- No survey or systematic review quantifying which complaints are most frequent was found; ranking above is by strength of documentation, not measured frequency.
- No direct, citable source was found for "cluttered interface" or "no explanation of what the numbers mean" complaints about specific tools; treat as plausible but unevidenced here.
- Riot Vanguard and BattlEye interactions with monitoring overlays: no solid evidence found.
- Whether HWiNFO still bundles any WinRing0-derived driver in 2026 was not verified (its site blocked fetching); Microsoft's list does name it.
- No independent measurement of the overhead of each overlay/monitor was found.

---

## 5. What history and comparison features exist, and how well regarded are they?

### Takeaway
Manual capture-and-compare is well served by CapFrameX and, at a lower level, PresentMon/FrameView CSVs. Nothing surveyed automatically keeps per-game session history in the background or flags a regression after a driver or Windows update, even though such regressions are real and newsworthy.

### Cited Findings
- CapFrameX keeps a record library with editable game name, hardware info and comments, organised in folders. [high] — [CapFrameX features](https://www.capframex.com/features)
- CapFrameX aggregates multiple runs into one record with outlier detection and marks outlier runs; its comparison view overlays frame-time and L-shape curves and shows relative percentage bars grouped by game. [high] — [CapFrameX features](https://www.capframex.com/features)
- CapFrameX's run history with aggregation was singled out as its most powerful function in a German review of v1.5. [medium, excerpt] — [PC Games Hardware](https://www.pcgameshardware.de/Benchmarks-Thema-58180/Specials/CapFrameX-Download-Github-Analyse-Test-1348478/)
- CapFrameX records can be shared by cloud ID, and (since 1.9.1 beta) capture durations can be set per game; 1.8.6 made comparison tools frame-generation aware. [high] — [CapFrameX features](https://www.capframex.com/features); [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- PresentMon supports per-frame CSV capture, ETL trace capture from the UI, headless capture and paced ETL playback, which allow offline re-analysis. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)
- AMD Software logs metrics to file at a chosen interval. [medium] — [AMD DH3-038](https://www.amd.com/en/resources/support-articles/faqs/DH3-038.html)
- OCCT produces test reports (PNG plus CSV of monitoring data) and stability certificates in paid tiers; storage benchmark results are exportable. [high/medium] — [OCCT personal features](https://www.ocbase.com/personal-features); [OCCT Pro](https://ocbase.com/occt/pro)
- G-Assist can chart FPS, latency and GPU utilisation on request. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- Real regression example: Windows 11 update KB5066835 (October 2025) cut frame rates by at least half in some Assassin's Creed Shadows scenes per Digital Foundry (34 to 72 FPS after the fix in one test); NVIDIA hotfix driver 581.94 resolved it on 19 November 2025. [medium, via secondary report] — [Notebookcheck](https://www.notebookcheck.net/Benchmark-shows-Windows-11-update-dropped-frame-rates-by-50-before-Nvidia-hotfix-driver.1170810.0.html)
- Driver-comparison reviewers use a fixed game set and flag changes above a threshold (one site uses 3%) separately for average FPS and frame-time consistency, working in CapFrameX. [low/medium] — [BabelTechReviews](https://babeltechreviews.com/?p=29579)
- Windows versions differ by only a few percent in TechSpot's testing, treated as margin of error, illustrating the noise floor any regression detector must respect. [medium, excerpt] — [TechSpot](https://www.techspot.com/article/3081-windows-11-vs-windows-10-gaming/)

### Inferences
- **Clear gap:** passive, always-on per-game history keyed to driver version, Windows build, BIOS and game version, with automatic "this game runs 18% slower since driver X" findings. The October 2025 incident shows demand; current tools require the user to have deliberately benchmarked beforehand.
- A credible regression detector needs repeatability controls (same scene or long sessions, outlier rejection as CapFrameX does, a threshold above the roughly 3% noise floor) and frame-generation awareness.
- A guided before/after experiment ("change one setting, replay, compare") would productise what reviewers do by hand and directly counter snake-oil claims.
- CapFrameX is respected but reviewer-oriented; its concepts (aggregation, outliers, L-shape) are not explained to lay users.

### Gaps
- No tool was found that performs automatic regression detection after driver/Windows updates; this is absence of evidence in the sources searched, not proof.
- Whether AMD Software or the NVIDIA app keep per-game average-FPS history in 2026 was not verified.
- FrameView's comparison capabilities were described only by a low-quality listicle; not verified.
- No user-satisfaction data on these history features was found beyond the one review excerpt.

---

## 6. What adjacent capabilities do well-regarded tools include that a diagnosis app might add?

### Takeaway
Alerts and rule-based actions, tray/overlay views, CSV export, shareable reports, stress and storage tests, and startup-impact views all exist but are scattered across separate tools. Hardware-health coverage (SSD wear, battery wear, fan failure) was the least evidenced area in this research.

### Cited Findings

**Alerts, rules and notifications**
- HWiNFO supports alerts on any monitored parameter with user-defined actions. [medium, excerpt] — [TechSpot listing](https://www.techspot.com/downloads/5245-hwinfo64.html)
- Process Lasso Watchdog rules act on processes that cross resource thresholds; it also logs process launches and activity. [high] — [bitsum.com](https://bitsum.com/)
- CapFrameX offers push notifications and hotkey sounds. [high] — [CapFrameX features](https://www.capframex.com/features)
- Steam highlights VRAM over-commitment in red, a simple built-in threshold warning. [medium] — [Jon Peddie Research](https://www.jonpeddie.com/news/steams-in-game-overlay-reports-gpu-performance/)

**Tray, widget and overlay views**
- Afterburner shows key values in the system tray and OSD; HWiNFO offers tray icons and its own OSD. [medium] — [MSI support guide](https://us.msi.com/support/technical_details/vga_msi_utility_afterburner); [KitGuru](https://www.kitguru.net/gaming/joao-silva/hwinfo-is-finally-getting-a-built-in-osd-with-version-8-0)
- Game Bar widgets (Performance, Resources) overlay any game and can end a resource-hungry process in place. [high/medium] — [Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/optimize-windows-gaming/4-performance-gaming-features); [Xbox Wire](https://news.xbox.com/en-us/2020/10/29/xbox-game-bar-update-introducing-resources-widget/)
- CapFrameX allows remote viewing of its overlay from another device and, from 1.9.2, an editable tile overlay with 45 starter designs. [high] — [CapFrameX features](https://www.capframex.com/features); [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- PresentMon 2.6.0 ships a "Game Experience" overlay preset and shows why a metric is unavailable. [high] — [PresentMon releases](https://github.com/GameTechDev/PresentMon/releases)

**Logging and export**
- Per-frame CSV and ETL (PresentMon); CSV sensor logs and XML/CSV/HTML reports (HWiNFO); CSV plus PNG reports (OCCT Pro); interval logs (AMD). [high/medium] — [PresentMon console README](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md); [TechSpot HWiNFO listing](https://www.techspot.com/downloads/5245-hwinfo64.html); [OCCT Pro](https://ocbase.com/occt/pro)
- HWiNFO's shared-memory interface lets other apps (RTSS, Rainmeter, Stream Deck) consume its sensors; the PresentMon API does the same for frame data. [medium/high] — [tech-insider.org](https://tech-insider.org/?p=41871); [PresentMon GitHub](https://github.com/GameTechDev/PresentMon)
- CapFrameX exposes an MCP server for captures and configuration. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)

**Hardware health and stability**
- OCCT's storage test stresses SSDs/HDDs under heavy load and temperature; its VRAM test reports faulty chips; its power test loads CPU and GPU together to expose PSU weakness; a coil-whine aid exists. [high] — [OCCT personal features](https://www.ocbase.com/personal-features)
- CapFrameX added SSD sensors and RAM-manufacturer detection from SPD; NVIDIA memory-temperature sensors arrived in 1.9.0. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)
- LatencyMon covers a distinct health dimension: driver DPC/ISR latency and hard page faults that cause audio dropouts and stutter. Process Lasso v19 added its own LatencyTest. [high] — [Resplendence](https://www.resplendence.com/latencymon); [bitsum.com](https://bitsum.com/)

**Startup and background impact**
- Task Manager rates startup apps High/Medium/Low by boot-time CPU and disk use. [medium] — [winhelponline](https://www.winhelponline.com/blog/task-manager-startup-impact-calculated-bootckcl/)
- Game Bar's Resources widget ranks apps by impact while in game. [medium] — [Windows Central](https://www.windowscentral.com/xbox-game-bar-now-keeps-track-whats-using-your-ram-cpu-and-gpu)

**Driver, firmware and settings checks**
- The NVIDIA app delivers driver updates and recommends per-game settings from cloud data. [high] — [NVIDIA app page](https://www.nvidia.com/en-us/software/nvidia-app.md)
- Dual-CCD X3D performance depends on chipset driver, BIOS, Game Mode and Game Bar all being in place. [medium/low] — [TechSpot 9950X3D review](https://www.techspot.com/review/2965-amd-ryzen-9-9950x3d/)
- CapFrameX 1.9.0 added a system-information dashboard that lists software components such as PawnIO and explains when code integrity blocks them. [high] — [CapFrameX releases](https://github.com/CXWorld/CapFrameX/releases)

**Report sharing**
- CapFrameX cloud IDs; OCCT stability certificates as proof of passing; LatencyMon's text report. [high] — [CapFrameX features](https://www.capframex.com/features); [OCCT personal features](https://www.ocbase.com/personal-features); [Resplendence](https://www.resplendence.com/latencymon)

### Inferences
- Reasonable additions ranked by evidence of value and low risk: (1) threshold alerts with plain wording (VRAM exhausted, thermal throttling, background process spike); (2) a shareable session report (link or file) for support forums; (3) a configuration checklist (Game Mode, HAGS, power plan, chipset driver, Game Bar on X3D, driver version and age); (4) a DPC/ISR latency check via ETW, which avoids a custom driver; (5) startup/background-impact view tied to measured in-game cost; (6) CSV export and a local API so the app composes with existing tools.
- Stress testing is a deep specialism (OCCT has had false-positive bugs even after years); linking out or integrating results is lower risk than building one.
- Hardware health via SMART, battery reports and fan tachometers is feasible without a kernel driver for storage and battery, but fan and voltage sensors generally need the low-level access that causes the driver problems described in section 4.

### Gaps
- SSD SMART wear, battery wear and fan-failure detection: no primary-source evidence was gathered on which mainstream tools report these or how well (HWiNFO's site was unreachable; CrystalDiskInfo and Windows battery reports were not researched). Treat hardware-health coverage as an open question.
- No source was found describing any consumer tool that checks firmware/BIOS version currency in a vendor-neutral way.
- No evidence gathered on widget (Windows 11 Widgets board) integrations.
- Regard for these adjacent features (user satisfaction) was not measurable from the sources found.
