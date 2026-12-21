using PcTuner.Core.Analysis;

namespace PcTuner.Core.Machine;

/// <summary>
/// Findings built on the system counters and on the setup audit. Like the rules in Analysis/Rules.cs, each is
/// a pure function that says what was measured and what to check; none says a driver or program is at fault.
/// </summary>
public static class MachineRules
{
    // --- thresholds ---

    /// <summary>
    /// Share of all processor time in deferred procedure calls and interrupts together, averaged over the
    /// window, at which it is worth mentioning. This is judgement: Microsoft's guideline is per routine (a
    /// DPC no longer than 100 microseconds, an interrupt routine no longer than 25) and gives no share of
    /// time. For scale, the development PC (Ryzen 7 3700X, sixteen threads) read 1.4 to 2.7% combined with
    /// programs running, so 5% is about twice its ordinary figure.
    /// </summary>
    public const double DriverTimeInfoPercent = 5;

    /// <summary>Above this the same finding is a warning. Judgement again: a sixth of the processor gone before any program runs.</summary>
    public const double DriverTimeWarningPercent = 15;

    /// <summary>
    /// Windows' performance limit counts as "below 100" under this, so a reading of 99.6 from averaging a
    /// brief dip is not reported.
    /// </summary>
    public const double HeldBackBelowPercent = 99;

    /// <summary>
    /// Waiting threads per logical processor at which the queue is reported. From the description Windows
    /// ships with the counter itself: "A sustained processor queue of less than 10 threads per processor is
    /// normally acceptable, dependent of the workload."
    /// </summary>
    public const double QueuePerProcessor = 10;

    /// <summary>A rule needs a reading in at least this share of the window before it averages them.</summary>
    private const double MinCoverage = 0.5;

    // --- counter rules ---

    public static Finding? DriverTime(RuleContext c)
    {
        if (Known(c, s => s.Cpu.DpcPercent) is not { } dpc || Known(c, s => s.Cpu.InterruptPercent) is not { } interrupt) return null;
        double total = dpc + interrupt;
        if (total < DriverTimeInfoPercent) return null;

        int threads = c.Latest.Cpu.CorePercent.Length;
        string spread = threads > 1
            ? $" That is an average over all {threads} threads; if one thread carries most of it, that thread is losing far more."
            : "";
        return new Finding
        {
            Severity = total >= DriverTimeWarningPercent ? Severity.Warning : Severity.Info,
            Title = "Device drivers are taking processor time",
            Evidence = $"Over the last {c.Seconds} s, {total:0.0}% of all processor time went to drivers' deferred work ({dpc:0.0}%) and hardware interrupts ({interrupt:0.0}%).{spread}",
            // Unelevated, Windows gives the total and nothing about whose it is. The advice says what can find
            // out, and that the finding itself does not point at any particular driver.
            Advice = "This work runs ahead of every program, so in bursts it is felt as stutter or crackling audio. Heavy network, disk or USB activity raises it legitimately. "
                     + "Without administrator rights Windows does not say which driver it is, and PcTuner cannot name one. "
                     + "Microsoft's own trace can: run as administrator, \"tracelog -dpcisr\" records it and \"tracerpt\" reports the time per driver. "
                     + "LatencyMon shows the same, but it loads its own kernel driver, which a game's anti-cheat may refuse to run beside. "
                     + "Once a driver is named, look for an update from the device's maker, or go back to the last version that behaved.",
        };
    }

    public static Finding? ProcessorHeldBack(RuleContext c)
    {
        if (Known(c, s => s.Cpu.PerformanceLimitPercent) is not { } limit || limit >= HeldBackBelowPercent) return null;

        double cpu = c.Avg(s => s.Cpu.TotalPercent);
        // A ceiling on an idle processor is how power saving is meant to work. It only matters under load.
        if (cpu < c.Settings.ClockLowOnlyAboveCpuPercent) return null;

        return new Finding
        {
            Severity = Severity.Info,
            Title = "Processor speed is being capped",
            Evidence = $"Windows reports a processor performance limit of {limit:0}% of maximum while the CPU was {cpu:0}% busy over the last {c.Seconds} s.",
            Advice = "Something is putting a ceiling on processor speed. Windows does not say what, and Microsoft does not document this figure, so treat it as a pointer. "
                     + "On a laptop the usual causes are heat, running on battery, or the maker's quiet or battery-saving mode. On a desktop, check that the power plan's \"Maximum processor state\" is 100% "
                     + "(Control Panel, Power Options, Change advanced power settings, Processor power management) and that the cooler is keeping up.",
        };
    }

    public static Finding? ProcessorQueue(RuleContext c)
    {
        int processors = c.Latest.Cpu.CorePercent.Length;
        if (processors == 0 || Known(c, s => s.Cpu.QueueLength) is not { } queue) return null;

        double each = queue / processors;
        if (each < QueuePerProcessor) return null;

        string users = string.Join(", ", c.ByProgram(p => p.CpuPercent, _ => true).Take(3).Where(u => u.Value > 0)
            .Select(u => $"{RuleContext.Short(u.Name)} {u.Value:0}%"));
        return new Finding
        {
            Severity = Severity.Info,
            Title = "Threads are queuing for the processor",
            Evidence = $"On average {queue:0} threads were ready to run and waiting for a processor over the last {c.Seconds} s: {each:0} for each of the {processors} threads the CPU can run at once."
                       + (users.Length > 0 ? $" Using the most CPU: {users}." : ""),
            Advice = "More work is ready than the processor can take, so everything waits its turn, a game included. Windows' own guidance is that fewer than 10 waiting per processor is normally acceptable. "
                     + "Close or pause what is using the CPU while playing; exports, compiles and scans are the usual cause.",
        };
    }

    // --- findings from the setup audit ---

    /// <summary>
    /// Which Attention facts become findings, most useful first. Facts not listed stay in the setup view only.
    /// Left out on purpose because Analysis/Rules.cs already raises them: the power plan ("power-saver"), a
    /// display below its top refresh rate ("refresh-rate-low") and a game on a hard disk ("app-on-hard-disk").
    /// </summary>
    private static readonly (string IdPrefix, bool OnlyWhilePlaying, Severity Severity, Func<MachineFact, string> Title, bool ValueIsEvidence)[] Relevant =
    [
        // A drive raising a warning or worn out: data is at risk whatever is running.
        ("drive-", false, Severity.Warning, f => $"A drive needs attention: {f.Name}", true),
        // Caps what programs can commit.
        ("page-file", false, Severity.Info, _ => "The page file is off", false),
        ("volume-", false, Severity.Info, f => $"{f.Name} is almost out of space", true),
        // Frame-rate matters: only worth a card while something is rendering.
        ("ram-speed", true, Severity.Info, _ => "Memory may be running below its rated speed", true),
        ("game-mode", true, Severity.Info, _ => "Game Mode is off", false),
        ("battery-wear", false, Severity.Info, _ => "The battery is worn", true),
    ];

    /// <summary>How many setup findings may show at once, so the audit cannot crowd out what is happening now.</summary>
    public const int MaxMachineFindings = 3;

    public static List<Finding> FromMachine(MachineInfo machine, WorkloadInfo workload)
    {
        bool playing = workload.PrimaryPid != 0;
        var findings = new List<Finding>();
        foreach (var (prefix, onlyWhilePlaying, severity, title, valueIsEvidence) in Relevant)
        {
            if (onlyWhilePlaying && !playing) continue;
            foreach (var fact in machine.Facts)
            {
                if (findings.Count == MaxMachineFindings) return findings;
                if (fact.State != FactState.Attention || !fact.Id.StartsWith(prefix, StringComparison.Ordinal)) continue;
                findings.Add(new Finding
                {
                    Id = "machine:" + fact.Id,
                    Severity = severity,
                    Title = title(fact),
                    // Where the value is a reading ("9 GB free of 500 GB"), it is the first thing to show.
                    Evidence = valueIsEvidence ? $"{fact.Value}. {fact.Detail}" : fact.Detail,
                    Advice = fact.Advice,
                });
            }
        }
        return findings;
    }

    /// <summary>
    /// Average of a counter over the samples that have it. Null when too few do: the counters are empty for
    /// the first sample, and for good on a PC that lacks one, and an average of nothing must not read as zero.
    /// </summary>
    private static double? Known(RuleContext c, Func<Snapshot, double?> value)
    {
        double sum = 0;
        int count = 0;
        foreach (var snapshot in c.Window)
        {
            if (value(snapshot) is not { } v) continue;
            sum += v;
            count++;
        }
        return count > 0 && count >= c.Window.Count * MinCoverage ? sum / count : null;
    }
}
