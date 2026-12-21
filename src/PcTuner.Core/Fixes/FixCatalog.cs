namespace PcTuner.Core.Fixes;

/// <summary>
/// What PcTuner offers to change, what it only explains, and what it will not do.
///
/// Built only from the research in <c>research_notes/PcTuner feature gaps and optimization</c> and its
/// report. A lever is something PcTuner applies itself only if all of these hold: the research gives a
/// measured or vendor-documented reason, or it merely restores a Windows default; it is a per-user setting
/// or one a standard user may switch; putting the previous value back restores the PC exactly; and it
/// touches no security feature, driver, service, boot setting, policy key or other program's files, and
/// nothing an anti-cheat watches. That leaves two. Everything else the research supports is advice with
/// the exact steps; what the research found to be a myth, harmful, or a security trade is in
/// <see cref="Rejected"/> with its reason.
///
/// Figures carry their date and test bench because they age; none was measured on the user's PC.
/// </summary>
public sealed class FixCatalog
{
    private const string Windows = "research_notes/PcTuner feature gaps and optimization/optimization_levers_windows.md";
    private const string Gapfill = "research_notes/PcTuner feature gaps and optimization/gapfill_windows_lever_measurements.md";
    private const string Gpu = "research_notes/PcTuner feature gaps and optimization/optimization_levers_gpu_streaming.md";
    private const string Safe = "research_notes/PcTuner feature gaps and optimization/safe_changes_and_shipping.md";
    private const string Report = "reports/PcTuner feature gaps and optimization.md";

    public IReadOnlyList<FixDefinition> Fixes { get; }
    public IReadOnlyList<RejectedLever> Rejected { get; }

    public FixCatalog(IReadOnlyList<FixDefinition> fixes, IReadOnlyList<RejectedLever>? rejected = null)
    {
        Fixes = fixes;
        Rejected = rejected ?? [];
    }

    public FixDefinition? Find(string id) => Fixes.FirstOrDefault(f => f.Id == id);

    public static FixCatalog Default { get; } = new(BuiltIn(), WillNotDo());

    private static List<FixDefinition> BuiltIn() =>
    [
        // ---- Applied by PcTuner, on request -------------------------------------------------------------

        new()
        {
            Id = "game-mode-on",
            Title = "Turn Windows Game Mode back on",
            What = "Sets Game Mode for your Windows account back to on, the state Windows ships in. Only offered when it has been switched off.",
            Why = "On is the Windows default, Microsoft says the search indexer is commonly paused during Game Mode, and Ryzen 9 CPUs with two chiplets (such as the 7950X3D, 9950X and 9950X3D) need it to park cores for games; Gamers Nexus says that failing \"could hurt performance by double-digit percentages\" on the CPUs that need it. "
                  + "It is not proven faster elsewhere: three small 2025-2026 tests split. On was better on a Core i7-13700H laptop (12 July 2026: averages within 1.5 fps, Counter-Strike 2 1% low 142 to 155) and by about 3% on a Ryzen 5 7600X (18 November 2025); on was worse on a Ryzen 5 5600 with an RX 5600 XT (1 August 2026: about 4 to 5% lower averages in two of three games). All single-author, run counts not stated.",
            WhenItDoesNotHelp = "If you switched it off on purpose after measuring a game on your own PC, leave it off: on a small CPU that a game already fills, one test found on to be slower.",
            Risk = "Low. It is the setting behind Settings > Gaming > Game Mode. The research took the value's name from third-party guides, not from Microsoft, so PcTuner only ever changes it from 0 to 1 and checks that it reads back.",
            HowToUndo = "Undo sets it back to off, or switch it in Settings > Gaming > Game Mode.",
            Source = $"{Windows} (sections 1, 2 and 5); {Gapfill} (sections 1 and 7)",
            Reversible = true,
            AlreadySetText = "Game Mode is not switched off for this account; no value means the Windows default, which is on.",
            Steps =
            [
                // HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled is the path the research records
                // (optimization_levers_windows.md, lever tables of sections 1 and 5, tagged "third-party
                // sourced"; the report repeats "the value name comes from third-party guides"). Microsoft
                // does not document it. That is why the only move is an existing 0 back to 1: a missing
                // value is the default (on) and is left alone, and nothing else is ever written here.
                FixStepSpec.UserDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", from: 0, to: 1),
            ],
        },
        new()
        {
            Id = "leave-power-saver",
            Title = "Switch from the Power saver plan to Balanced",
            What = "Makes Balanced the active Windows power plan. Only offered while Power saver is active. No setting inside any plan is edited.",
            Why = "Power saver holds the CPU's speed down, and Balanced is the plan Windows ships with and the one AMD recommends for its two-chiplet Ryzen CPUs. The research found no measurement of Power saver against Balanced in games; this is offered because it returns the PC to the default, not because of a measured figure. "
                  + "For scale, between Balanced and High performance Puget Systems (5 November 2024, content-creation work, not games) found at most about 1% on every CPU tested except Intel Core Ultra 200S.",
            WhenItDoesNotHelp = "If the game is limited by the graphics card, the CPU plan changes little. On a laptop on battery, Power saver may be what you want. Windows 11's Energy saver switch is a different setting and is not touched.",
            Risk = "Low. More power drawn and more heat than Power saver, so shorter battery life on a laptop. It applies to the whole PC, not only your account. The research did not settle whether every standard account is allowed to switch plans; if Windows refuses, nothing changes and PcTuner says so.",
            HowToUndo = "Undo switches back to the plan that was active, or choose one in Control Panel > Power Options.",
            Source = $"{Windows} (sections 2 and 3); {Safe} (section 1, power plans: record the active plan and restore that one)",
            Reversible = true,
            AlreadySetText = "The Power saver plan is not active.",
            // Plan identifiers: Microsoft's Power Policy Settings reference, see PowerSchemes. Switched with
            // PowerSetActiveScheme, the documented call the research names for this lever.
            Steps = [FixStepSpec.Plan(from: PowerSchemes.PowerSaver, to: PowerSchemes.Balanced)],
        },

        // ---- Advice: the research supports it, but PcTuner does not do it for you ------------------------

        new()
        {
            Id = "refresh-rate-top",
            Title = "Run the display at its highest refresh rate",
            What = "Sets a monitor to the fastest refresh rate it offers at its current resolution.",
            Why = "Not a tuning claim: it gives back something the display can already do. A 144 Hz panel left at 60 Hz shows at most 60 frames a second whatever the game renders. The research gathered no latency figures for it.",
            WhenItDoesNotHelp = "When the game cannot reach the higher rate anyway, or when Windows' Dynamic refresh rate is on and lowering the rate on purpose to save power.",
            Risk = "The screen goes black for a moment. A rate the cable cannot carry may show no picture; Windows asks you to confirm and reverts if you do not.",
            HowToUndo = "Choose the previous rate in the same list.",
            Source = $"{Gpu} (section 6)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Settings > System > Display > Advanced display.",
                "Pick the display, then under \"Choose a refresh rate\" select the highest value.",
                "Press \"Keep changes\" when Windows asks. If the highest rate is lower than the monitor's box says, check the cable and the port.",
            ],
        },
        new()
        {
            Id = "efficiency-mode-background",
            Title = "Put a busy background program in Efficiency mode",
            What = "Task Manager's Efficiency mode lowers one program's priority and tells Windows to run it on the slowest clock or the efficiency cores. It lasts until that program closes.",
            Why = "Microsoft measured 14 to 76% better responsiveness of other work with it on (16 February 2022, a synthetic load holding every core at 100%; a vendor figure). No independent game test was found. For scale, a video plus a voice call cost about 3% of 1% lows at 1080p in one test, up to 10% on a six-core CPU.",
            WhenItDoesNotHelp = "When the CPU is not actually contended. Never use it on the game, on voice chat, on anything capturing or encoding (OBS, the graphics driver's recorder), or on an anti-cheat service: they will lag.",
            Risk = "The program it is applied to runs slower while it is on. Nothing is saved; it ends when the program does.",
            HowToUndo = "Clear the same tick box, or restart the program.",
            Source = $"{Windows} (section 1); {Gapfill} (section 7)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Task Manager (Ctrl+Shift+Esc) and go to Processes.",
                "Right-click the background program PcTuner named, and choose Efficiency mode. Greyed out means Windows does not allow it for that process.",
                "Play, and compare. Clear Efficiency mode the same way if the program misbehaves.",
            ],
        },
        new()
        {
            Id = "startup-apps",
            Title = "Stop a background program starting with Windows",
            What = "Switches off one program's start-up entry, the way Task Manager does, so it no longer runs from sign-in.",
            Why = "The measured benefit of removing background load comes from real contention on tight hardware; the research found no direct game measurement for start-up entries. Worth doing for a program PcTuner has measured taking CPU or GPU time during play, not as a blanket clean-up.",
            WhenItDoesNotHelp = "For programs that sit idle. Their updater, cloud sync or lighting control stops running until you start them.",
            Risk = "Low and reversible. PcTuner does not do it itself because the format in which Windows stores the switch is known only from forum posts.",
            HowToUndo = "Set the entry back to Enabled in the same list.",
            Source = $"{Windows} (section 9)",
            Reversible = true, NeedsSignOut = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Task Manager (Ctrl+Shift+Esc) and go to Startup apps.",
                "Select the program and press Disable. It applies from the next sign-in.",
            ],
        },
        new()
        {
            Id = "background-recording",
            Title = "Check always-on game recording",
            What = "Windows' \"Record what happened\" and the graphics driver's instant replay keep recording so the last minutes can be saved.",
            Why = "The frame-rate cost is small: active recording with Game Bar cost about 1 fps on an RTX 5060 and an RX 9060 XT (LTT Labs, 24 August 2026, read through a relay), NVIDIA's recorder 3 fps, AMD's 5. No test isolates the always-on buffer. The reason to look is that it holds a hardware-encoder session a stream may need, and writes to disk the whole time.",
            WhenItDoesNotHelp = "If you are not streaming and the disk is not busy, switching it off gains about a frame per second at most.",
            Risk = "You lose the ability to save a clip of something that already happened.",
            HowToUndo = "Switch it back on in the same place.",
            Source = $"{Windows} (section 5); {Gapfill} (section 1)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Windows: Settings > Gaming > Captures, and switch \"Record what happened\" off.",
                "The graphics driver's own recorder (NVIDIA Instant Replay, AMD's recorder) has its own switch in the driver's app.",
            ],
        },
        new()
        {
            Id = "power-plan-for-cpu",
            Title = "Match the power plan to the CPU",
            What = "Choosing between Balanced and High performance depends on the CPU model.",
            Why = "Puget Systems (5 November 2024, content-creation work, not games): an Intel Core Ultra 9 285K was up to 20% slower on Balanced in lightly threaded work, and every other CPU tested differed by at most about 1%. Whether later updates closed the Core Ultra 200S gap is not established. Ryzen CPUs with two chiplets need Balanced: High performance silently stops the core parking they rely on.",
            WhenItDoesNotHelp = "On every other CPU the measured difference is about 1%, at the price of higher idle power (15 W against 28 W on a Core i9-14900K).",
            Risk = "High performance raises idle power and heat. On a two-chiplet Ryzen it costs performance in games.",
            HowToUndo = "Select the previous plan in the same window.",
            Source = $"{Windows} (sections 2 and 3)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Control Panel > Hardware and Sound > Power Options.",
                "Intel Core Ultra 200S: select High performance, then measure a game before and after. Ryzen 7900X3D, 7950X3D, 9900X, 9950X and their X3D versions: select Balanced. Anything else: leave Balanced.",
            ],
        },
        new()
        {
            Id = "memory-profile",
            Title = "Run the memory at its rated speed (XMP or EXPO)",
            What = "Memory runs at a slow standard speed until its profile is switched on in the BIOS. A BIOS update can switch it off again.",
            Why = "TechSpot, on a Ryzen 7 7800X3D: about 10% higher average and 21% higher 1% lows in one game with the profile on, about 3% in another (known from an excerpt). A single memory stick instead of two cost a Core i5-14600K 7.9% (Tom's Hardware).",
            WhenItDoesNotHelp = "When the game is limited by the graphics card. Windows cannot tell whether the sticks have a profile at all, so this is a possibility to check, not a finding.",
            Risk = "A kit that is not stable at its profile causes crashes; switch the profile off again if that happens.",
            HowToUndo = "Disable the profile in the same BIOS menu.",
            Source = $"{Windows} (section 8)",
            Reversible = true, NeedsRestart = true, AdviceOnly = true,
            ManualSteps =
            [
                "Restart and enter the BIOS setup (usually Del or F2 while the PC starts).",
                "Find the memory profile setting (XMP or EXPO), select profile 1, save and exit.",
                "Back in Windows, Task Manager > Performance > Memory shows the speed now in use.",
            ],
        },
        new()
        {
            Id = "page-file-system-managed",
            Title = "Let Windows manage the page file again",
            What = "Returns the page file to automatic sizing where an old tweak guide disabled it or fixed it small.",
            Why = "Microsoft: with no page file the commit limit is slightly below the installed memory, and programs fail when they reach it. One 32 GB gaming PC was measured with 39.2 GB committed (Windows Latest, 23 October 2026), more than a PC without a page file can hold. An informal Fortnite test (16 June 2025) saw frame rate fall with the page file off and no difference between sizes.",
            WhenItDoesNotHelp = "When the page file is already system-managed. A bigger page file does not make anything faster.",
            Risk = "None beyond the disk space Windows then uses. Needs an administrator and a restart, which is why PcTuner does not do it.",
            HowToUndo = "The same dialog; note your current sizes before changing them.",
            Source = $"{Windows} (section 8); {Gapfill} (section 3)",
            Reversible = true, NeedsRestart = true, NeedsElevation = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open System Properties (search Start for \"advanced system settings\"), then Advanced > Performance > Settings > Advanced > Virtual memory > Change.",
                "Write down the current setting, then tick \"Automatically manage paging file size for all drives\".",
                "Press OK and restart.",
            ],
        },
        new()
        {
            Id = "tcp-autotuning-normal",
            Title = "Set TCP receive-window autotuning back to Normal",
            What = "Restores the Windows default where a \"network tweak\" set autotuning to disabled or restricted.",
            Why = "Microsoft's worked example: with a fixed window, a 1 Gbps connection with 10 ms of latency reaches only about 51 Mbps. The research did not search for game measurements; this is a download-speed matter, not ping.",
            WhenItDoesNotHelp = "When it already reads \"normal\". It may also have been changed on purpose: Microsoft notes some network devices do not support window scaling.",
            Risk = "Low. Needs an administrator, which is why PcTuner does not do it.",
            HowToUndo = "Run the same command with the level you noted.",
            Source = $"{Windows} (section 11)",
            Reversible = true, NeedsElevation = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Terminal as administrator.",
                "Run: netsh interface tcp show global    and note the \"Receive Window Auto-Tuning Level\".",
                "If it is not normal, run: netsh interface tcp set global autotuninglevel=normal",
            ],
        },
        new()
        {
            Id = "trim-on",
            Title = "Turn TRIM back on for SSDs",
            What = "Restores the NTFS default where a tweak switched delete notifications (TRIM) off.",
            Why = "TRIM on is the NTFS default; Microsoft says changing it needs no restart. The research did not search for measurements of it.",
            WhenItDoesNotHelp = "When the query already answers 0. Microsoft also says some devices slow down with it on, so an off state can be deliberate.",
            Risk = "Low. Needs an administrator, which is why PcTuner does not do it.",
            HowToUndo = "Run the set command with 1 to switch it off again.",
            Source = $"{Windows} (section 10)",
            Reversible = true, NeedsElevation = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Terminal as administrator.",
                "Run: fsutil behavior query DisableDeleteNotify    (0 means TRIM is on).",
                "If NTFS shows 1, run: fsutil behavior set disabledeletenotify 0",
            ],
        },
        new()
        {
            Id = "boot-clock-overrides",
            Title = "Remove boot-clock overrides left by old guides",
            What = "Removes the boot options useplatformclock, useplatformtick and disabledynamictick if a tweak guide added them.",
            Why = "Microsoft labels all three \"should only be used for debugging\". Forcing the platform clock distorted and lowered Intel gaming results in AnandTech's 2018 testing (known through relays). No test on current hardware was found.",
            WhenItDoesNotHelp = "When none of the three appears in the list, which is the normal state.",
            Risk = "Microsoft warns that changing boot options can leave a PC unable to start and can interact with BitLocker and Secure Boot. Remove only these three names, only if they are listed, and leave it alone if unsure.",
            HowToUndo = "Set the value again with bcdedit /set and the value you noted.",
            Source = $"{Gapfill} (section 2); {Windows} (section 6)",
            Reversible = true, NeedsRestart = true, NeedsElevation = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Terminal as administrator and run: bcdedit /enum",
                "If useplatformclock, useplatformtick or disabledynamictick is listed, note its value.",
                "Remove each one that is listed, e.g.: bcdedit /deletevalue useplatformclock",
                "Restart.",
            ],
        },
        new()
        {
            Id = "hags-vram",
            Title = "Hardware-accelerated GPU scheduling: when to look at it",
            What = "A Windows graphics setting that moves scheduling onto the graphics card.",
            Why = "For frame rate it is neutral: Gamers Nexus (4 July 2020, Windows 10) measured 138 against 137.6 fps, with small losses on a 4-core CPU; PCGH found at best about 4% in one game. One 2026 single-card report: switching it off freed nearly 1 GB of video memory on an 8 GB card for 3 to 5 fps. No lab test on current Windows 11 was found.",
            WhenItDoesNotHelp = "It must stay on for DLSS frame generation. With video memory to spare there is no reason to change it.",
            Risk = "Low. Needs an administrator and a restart.",
            HowToUndo = "The same switch, then restart.",
            Source = $"{Gapfill} (section 1); {Windows} (section 5)",
            Reversible = true, NeedsRestart = true, NeedsElevation = true, AdviceOnly = true,
            ManualSteps =
            [
                "Only worth trying on a card with 8 GB or less whose video memory is full, in a game where you do not use frame generation.",
                "Open Settings > System > Display > Graphics, and go to the default settings.",
                "Switch \"Hardware-accelerated GPU scheduling\" and restart. Measure the game before and after.",
            ],
            // The value's location is third-party sourced in the research (optimization_levers_windows.md,
            // section 5). It is only read, and shown as the raw number without interpreting it.
            Readings = [new FixReading("Current setting (raw value)", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode")],
        },
        new()
        {
            Id = "windowed-optimizations",
            Title = "Leave \"Optimizations for windowed games\" on",
            What = "A Windows 11 setting that moves older DirectX 10 and 11 games in a window or borderless mode to the newer way of presenting frames.",
            Why = "Microsoft says it lowers frame latency and is what allows Auto HDR and variable refresh rate in a window; it gives no figures, and two searches found no independent measurement. Worth restoring only because on is the default.",
            WhenItDoesNotHelp = "DirectX 12 games do not use it. If one game misbehaves with it, switch it off for that game only on the same page.",
            Risk = "Low. PcTuner does not change it itself because the way Windows stores it is known only from a community forum.",
            HowToUndo = "The same switch. Restart the game.",
            Source = $"{Windows} (section 5); {Gpu} (section 1); {Gapfill} (section 1)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Open Settings > System > Display > Graphics, and go to the default settings.",
                "Switch \"Optimizations for windowed games\" on, and restart the game.",
            ],
        },
        new()
        {
            Id = "frame-cap-gpu-bound",
            Title = "Cap the frame rate when the graphics card is at its limit",
            What = "A frame limit a little below what the graphics card sustains, set in the game.",
            Why = "A saturated graphics card queues frames and adds input delay. One relayed measurement (Battle(non)sense, about 2019, Overwatch): 81 fps uncapped at 99% GPU load had 72 ms of delay; a 60 fps cap at 77% load had 41 ms. With a variable-refresh display, Blur Busters' guidance is a cap at least 3 fps below the refresh rate. Both are known from excerpts only. A cap also leaves room for a stream's encoder.",
            WhenItDoesNotHelp = "When the game is limited by the CPU, or already has NVIDIA Reflex or AMD Anti-Lag 2 switched on, which do the same job better.",
            Risk = "Fewer frames per second, by your choice.",
            HowToUndo = "Remove the limit in the same menu.",
            Source = $"{Gpu} (sections 1 and 9); {Report}",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "In the game's video settings, switch on Reflex or Anti-Lag 2 if it has one; that is enough.",
                "Otherwise set the game's own frame limit a few frames below what it reaches while the graphics card shows 95% or more.",
                "Only if the game has no limiter, use the one in the graphics driver's control panel for that game.",
            ],
        },
        new()
        {
            Id = "ethernet-over-wifi",
            Title = "Use a network cable instead of Wi-Fi",
            What = "Connects the PC to the router by Ethernet for online play and streaming.",
            Why = "The only network lever with measurements. A Wi-Fi hop adds a median 6 to 13 ms and 1 to 10.4 ms of jitter across 22 routers (RTINGS, from an excerpt). One simple four-run test: 16 ms ping and 7 ms jitter wired against 60 ms and 20 ms on Wi-Fi 6 (How-To Geek, 2023, thin method).",
            WhenItDoesNotHelp = "For frame rate: this is about delay and dropped packets, not fps. A good Wi-Fi link close to the router loses little.",
            Risk = "None.",
            HowToUndo = "Unplug the cable.",
            Source = $"{Gapfill} (section 6)",
            Reversible = true, AdviceOnly = true,
            ManualSteps =
            [
                "Run a network cable from the PC to the router or a switch.",
                "Settings > Network & internet should then show Ethernet as connected.",
            ],
        },
    ];

    private static List<RejectedLever> WillNotDo() =>
    [
        // Security: never, whatever the measured cost.
        new("memory-integrity-off", "Turning off Memory integrity or virtualization-based security",
            "It has a measured cost (about 4 to 5% average frame rate on a Ryzen 7 9700X with an RTX 4090, ComputerBase, 2 September 2024), but switching it off removes kernel code-integrity protection and the vulnerable-driver blocklist, Microsoft is enabling it on existing PCs, and Riot's Vanguard requires it. PcTuner does not switch off security features and does not give steps for it.",
            $"{Windows} (section 4); {Safe} (section 2)"),
        new("cpu-mitigations-off", "Disabling Spectre and Meltdown mitigations",
            "No current Windows game measurement was found; on Linux in 2022 a Ryzen 5 7600X often ran slower with them off. It reopens attacks that work from a web page.",
            $"{Windows} (section 4)"),
        new("defender-off", "Turning off Microsoft Defender, or excluding game folders from it",
            "Searched, no reproducible game benchmark found; the figures in circulation have no method. Game folders receive mods and third-party files, and Microsoft classes disabling security software as tampering.",
            $"{Windows} (section 4); {Gapfill} (section 7); {Safe} (section 2)"),
        new("smart-app-control-off", "Turning off Smart App Control, UAC or the firewall",
            "No measurement found, and Microsoft makes no performance claim. Each is a security feature.",
            $"{Windows} (section 4); {Safe} (section 2)"),

        // Things that break Windows.
        new("debloat", "Debloat scripts, blanket service disabling, stripped Windows builds",
            "Measured return is memory, not frame rate: about 0.5 GB in one virtual-machine test, and Microsoft's own stripped Xbox mode saved about 600 MB with identical frame rates (relayed, 16 June 2026). Documented breakage of the Store, Game Pass and Windows Update, some of it not reversible.",
            $"{Windows} (section 9); {Gapfill} (section 7); {Safe} (section 2)"),
        new("remove-game-bar", "Removing Game Bar, or disabling Windows Search for gaming",
            "Game Bar cost about 1 fps even while recording, and removing it breaks game detection on two-chiplet Ryzen CPUs. Microsoft says the indexer already stops when the CPU or disk is busy and is paused in Game Mode.",
            $"{Gapfill} (sections 1 and 7)"),
        new("registry-cleaning", "Registry cleaning, driver updaters, blocking Windows Update",
            "Not a performance question. Microsoft does not support registry cleaners, and its criteria class interfering with updates as tampering.",
            $"{Safe} (section 2)"),
        new("end-processes", "Ending or suspending other programs",
            "A standing design decision. Suspending can deadlock on shared locks, and Efficiency mode achieves the aim without ending anything.",
            $"{Windows} (section 1); {Report}"),
        new("game-boosters", "Third-party game boosters",
            "No consistent benefit: one booster gave -7.9%, +2.0% and +12.6% across three games in one 2025 test, and its vendor confirms settings are not restored when it is closed from Task Manager.",
            $"{Gapfill} (section 7); {Safe} (section 1)"),

        // Priority and scheduling.
        new("high-priority", "High or Realtime priority for a game",
            "No positive measurement found. Microsoft warns High \"can use nearly all available CPU time\" and Realtime can stop the mouse responding; Gamers Nexus measured a game falling from 107 to 51 fps when the encoder was given High priority (2017).",
            $"{Windows} (section 1); {Report}"),
        new("job-object-cap", "Hard CPU caps on background programs",
            "A program cannot be taken out of a job again, so the change cannot be undone while it runs.",
            $"{Windows} (section 1)"),

        // Timers.
        new("timer-resolution", "Timer-resolution tools and GlobalTimerResolutionRequests",
            "Searched, no measurement found. Since Windows 10 version 2004 one program's request no longer changes another's timer, so a tool cannot do this for a game; the engineer who documented the registry value says software \"definitely shouldn't set it on user machines\".",
            $"{Windows} (section 6); {Gapfill} (section 2)"),
        new("hpet-dynamic-tick", "Forcing or disabling HPET, disabling dynamic tick",
            "Microsoft labels these boot options \"should only be used for debugging\"; forcing the platform clock lowered Intel gaming results in 2018. Recent material is forum-level and contradictory.",
            $"{Gapfill} (section 2)"),
        new("mmcss-edits", "MMCSS registry edits (SystemResponsiveness, the Games task, NetworkThrottlingIndex)",
            "Not searched for game measurements. Microsoft documents that the popular value 0 is clamped to 20 and that two of the commonly edited Games values are not used; one hobbyist study saw network latency rise.",
            $"{Windows} (section 6); {Gapfill} (section 2)"),

        // Memory.
        new("standby-list", "Memory cleaners and standby-list purging",
            "Searched, no controlled benchmark found. It discards cached files that Windows then reads again.",
            $"{Windows} (section 8); {Gapfill} (section 3)"),
        new("memory-compression-off", "Turning off memory compression or SysMain",
            "The one test found points the other way: on a 16 GB laptop available memory fell from 3.3 GB to 2.7 GB with compression off. No frame-rate data; SysMain: searched, none found.",
            $"{Gapfill} (section 3)"),
        new("no-page-file", "Disabling the page file",
            "With no page file the commit limit drops to slightly below installed memory and programs fail when they reach it; one informal test saw frame rate fall.",
            $"{Windows} (section 8); {Gapfill} (section 3)"),

        // Power.
        new("ultimate-performance", "The Ultimate Performance plan and hidden processor power settings",
            "Searched, no reputable measurement found. Higher idle power, and switching core parking off defeats two-chiplet Ryzen parking and Intel's hybrid scheduling.",
            $"{Windows} (section 3)"),
        new("nvidia-max-performance", "NVIDIA \"Prefer maximum performance\" set globally",
            "No consistent pattern in games (TheFPSReview, 4 December 2019), while idle power on one card rose from 61 W to 103 W.",
            $"{Windows} (section 3); {Gpu} (section 2)"),

        // Interrupts and network.
        new("msi-interrupt-affinity", "Forcing MSI mode, interrupt-affinity edits, interrupt moderation off",
            "Searched, no Windows gaming measurement exists. These are driver-owned settings; Dell documents storage stalls with MSI forced, and a wrong value on a boot device can stop the PC starting.",
            $"{Windows} (section 7); {Gapfill} (section 4)"),
        new("nagle", "Nagle and delayed-ACK registry values (TcpAckFrequency, TCPNoDelay), disabling autotuning, DSCP marking",
            "Searched twice, no controlled measurement found. Microsoft \"does not recommend changing the default value without careful study\"; they act on TCP, while fast games send their traffic over UDP. Disabling autotuning caps download speed.",
            $"{Windows} (section 11); {Gapfill} (section 6)"),

        // Storage and display.
        new("ntfs-tweaks", "NTFS last-access and 8.3-name tweaks",
            "Searched, no measurement found. A restart and compatibility cost for an unquantified gain.",
            $"{Windows} (section 10); {Gapfill} (section 5)"),
        new("fso-global", "Disabling fullscreen optimizations everywhere",
            "Searched, no controlled measurement found; Microsoft's data says it is on average as good as or better than exclusive fullscreen. A per-game troubleshooting step at most.",
            $"{Windows} (section 5); {Gapfill} (section 1)"),
        new("driver-setting-folklore", "Driver folklore: texture filtering \"high performance\", forced threaded optimisation, pre-rendered frames, disabling multiplane overlays",
            "Searched or not searched, with nothing found on current graphics cards; quality or compatibility downsides, and some rely on undocumented settings.",
            $"{Gpu} (sections 1, 2 and 9)"),
    ];
}
