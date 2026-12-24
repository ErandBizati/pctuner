using System.Text.Json;

namespace PcTuner.Core.Analysis;

/// <summary>
/// Every threshold the analysis uses. Defaults live here; a <c>rules.json</c> next to the service overrides
/// any of them, so tuning for different hardware never needs a rebuild.
/// </summary>
public sealed class RuleSettings
{
    // Timing. Rules look at averages over the window, and a finding must hold (or stay gone) for a few
    // samples before it appears (or clears), so one noisy second cannot flip a card on and off.
    /// <summary>
    /// Measure the frame timing of the app in focus. On by default; the cost while a game presents has not been
    /// measured in a game, so this is the switch to turn it off with if it is ever suspected.
    /// </summary>
    public bool FrameCapture { get; set; } = true;

    public int WindowSamples { get; set; } = 10;
    public int RaiseAfterSamples { get; set; } = 3;
    public int ClearAfterSamples { get; set; } = 6;

    // CPU
    public double CpuSaturatedPercent { get; set; } = 90;
    public double ThreadLimitedPercent { get; set; } = 90;
    public double ClockLowPercentOfNominal { get; set; } = 60;
    public double ClockLowOnlyAboveCpuPercent { get; set; } = 70;

    // GPU
    public double GpuSaturatedPercent { get; set; } = 95;
    public double VramFullPercent { get; set; } = 92;
    public double EncoderOverloadedPercent { get; set; } = 85;

    // Memory and disk
    public double CommitWarningPercent { get; set; } = 90;
    public double CommitCriticalPercent { get; set; } = 97;
    public double DiskSaturatedPercent { get; set; } = 90;

    // Display
    public int RefreshRateMinGainHz { get; set; } = 5;

    // Background contention, judged only while a primary app is running.
    public double BackgroundCpuPercent { get; set; } = 20;
    public double BackgroundCpuOnlyAboveCpuPercent { get; set; } = 75;
    public double BackgroundGpuPercent { get; set; } = 10;
    public double BackgroundGpuWarningAboveGpuPercent { get; set; } = 90;
    // The compositor's GPU use is not something the user can close. PcTuner itself is deliberately not on
    // this list: if its own dashboard takes GPU time from a game, it should say so like any other app.
    public string[] NeverBackground { get; set; } = ["dwm.exe", "System"];

    // Long-term checks. These look at minutes of history for every process, not just the heavy ones, to
    // catch things that never show up in a top-consumers list: a steady writer, a slow leak, a stuck process.
    public int WriterWindowMinutes { get; set; } = 20;
    // Half a megabyte a second is about 43 GB a day. The NVIDIA driver logging bug of November 2026 was
    // reproduced at about 1.4 MB/s, and a browser's session saving at well under 0.5, so this sits between.
    public double WriterMinMbPerSec { get; set; } = 0.5;
    // Extra context for a program that is known to have done this. Keyed by process name; the note is
    // appended to the finding. Entries here are reported cases, so each says where it stands.
    public Dictionary<string, string> WriterNotes
    {
        get => _writerNotes;
        // Read from rules.json, the dictionary arrives case-sensitive, and process names are not. Copied
        // entry by entry so two keys that differ only in case cannot stop the file loading.
        set
        {
            _writerNotes = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, note) in value) _writerNotes[name] = note;
        }
    }

    private Dictionary<string, string> _writerNotes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NVDisplay.Container.exe"] =
            "NVIDIA's hotfix driver 621.35 fixes excessive background writes to a driver log file (NVIDIA support answer 5940). Press reports name Game Ready drivers 621.14 and 621.24 as the affected ones; NVIDIA's page does not say. Check your driver version in the NVIDIA app.",
        // Seen on the development PC on 2026-11-22 and confirmed in NVIDIA's own capture log: over four hours
        // of recording at 17.5 Mbit/s (about 2.1 MB/s) into a 375-second buffer in the temp folder, for as
        // long as the Xbox app was in front.
        ["nvcontainer.exe"] =
            "This process runs NVIDIA's overlay. Steady writing from it is usually Instant Replay, which keeps the last few minutes of the screen in a temporary file for as long as it counts the app in front as a game; on one PC that included the Xbox app. If you use Instant Replay, this is its normal cost. In the NVIDIA overlay's settings (Alt+Z by default) you can turn it off, shorten the replay, lower its quality, or move its temporary files to another drive.",
    };
    public int HogWindowMinutes { get; set; } = 10;
    public double HogMinPercentOfOneCore { get; set; } = 80;
    public double HogGpuMinPercent { get; set; } = 30;
    public int GrowthWindowMinutes { get; set; } = 30;
    public double GrowthMinMb { get; set; } = 512;
    public int HandleGrowthMin { get; set; } = 5000;
    public int HandleCountHigh { get; set; } = 50000;
    // Kernel bookkeeping rather than apps: "System" is where cached file writes are flushed from, so it
    // always looks like a writer, and the others are not something a user can close or fix.
    public string[] TrendIgnore { get; set; } = ["System", "Registry", "Memory Compression", "Secure System"];

    // Spikes. Each reading has a rolling usual level of about this many seconds; a spike is a rise well above
    // it, and ends when the reading falls back halfway. Nothing is judged until the level has this many
    // seconds behind it, after a start or a sleep.
    public double SpikeBaselineSeconds { get; set; } = 30;
    public double SpikeWarmupSeconds { get; set; } = 10;
    // The processor as a whole: this many points above its usual level, and above this level.
    public double SpikeCpuRisePoints { get; set; } = 20;
    public double SpikeCpuMinPercent { get; set; } = 50;
    // One logical processor: above this, when its usual level was below the second figure.
    public double SpikeCoreMinPercent { get; set; } = 90;
    public double SpikeCoreBaselineBelowPercent { get; set; } = 50;
    public double SpikeGpuRisePoints { get; set; } = 25;
    public double SpikeGpuMinPercent { get; set; } = 60;
    // A rise that lasts longer than this is a new level (a game loading, a build), not a spike: it is closed
    // and the usual level starts again from there.
    public double SpikeMaxSeconds { get; set; } = 60;
    // Drivers (DPC plus interrupt time) count as having risen when their share rose this many points.
    public double SpikeDriversRisePoints { get; set; } = 3;
    // A program that explains this many spikes within an hour while in the background gets a note on its record.
    public int SpikeBackgroundRepeats { get; set; } = 3;

    // Sound and devices. The watch works from what Windows reports as it happens plus one level reading a
    // second; set DeviceWatch to false to switch all of it off.
    public bool DeviceWatch { get; set; } = true;
    // Nothing is counted for this long after the collector starts, after the PC wakes, and around the display
    // switching off or on: devices come and go by the dozen then, and none of it is a fault.
    public double DeviceQuietStartSeconds { get; set; } = 120;
    public double DeviceQuietResumeSeconds { get; set; } = 90;
    public double DeviceQuietDisplaySeconds { get; set; } = 30;
    // "In use" means sound was measured on the device within this many seconds.
    public double SoundInUseSeconds { get; set; } = 10;
    // The default device going away this many times within this many minutes is flapping.
    public int SoundFlapCount { get; set; } = 3;
    public int SoundFlapWindowMinutes { get; set; } = 10;
    // A finding about something that has ended stays up this long, so it is still there when someone looks.
    public double SoundHoldMinutes { get; set; } = 10;
    // A default device that stays away longer than this was taken out on purpose; its finding is withdrawn.
    public double SoundLostGiveUpMinutes { get; set; } = 30;
    // Signs that sound may have stopped while the device is still listed. Each only asks for one short silent
    // test stream, at most once per SoundProbeEverySeconds: exact silence for this long right after sound,
    // or a level that stays the same to the last digit (or cannot be read) for this long.
    public double SoundSilentSeconds { get; set; } = 8;
    public double SoundFrozenSeconds { get; set; } = 8;
    public double SoundProbeEverySeconds { get; set; } = 120;
    // No reading from the audio service for this long is a sign in its own right.
    public double SoundNoAnswerSeconds { get; set; } = 6;
    public double SoundServiceStoppedSeconds { get; set; } = 10;
    // A USB device that leaves and comes back this many times within this many minutes is reconnecting; a
    // USB audio device that does so on this many separate occasions within this many days is worth a note too.
    public int UsbReconnectCount { get; set; } = 3;
    public int UsbReconnectWindowMinutes { get; set; } = 30;
    public int UsbRepeatOccasions { get; set; } = 3;
    public int UsbRepeatDays { get; set; } = 7;

    // Busy with nothing demanding running (no game or other heavy graphics program), counting only what
    // programs other than the window in front use. Each level has to hold for IdleHoldSeconds before it is
    // a finding, and to stay under four fifths of it for IdleClearSeconds before the finding goes.
    /// <summary>Percent of the graphics card's busiest engine, as Windows counts it.</summary>
    public double IdleGpuPercent { get; set; } = 30;
    /// <summary>Percent of the whole processor.</summary>
    public double IdleCpuPercent { get; set; } = 25;
    /// <summary>Percent of RAM in use. Cached memory is not in use, so this is what programs and Windows hold.</summary>
    public double IdleMemoryPercent { get; set; } = 85;
    public double IdleHoldSeconds { get; set; } = 60;
    public double IdleClearSeconds { get; set; } = 20;

    // Workload detection
    public double PrimaryMinGpuPercent { get; set; } = 10;
    public double PrimaryMinVramGb { get; set; } = 1;
    public string[] NeverPrimary { get; set; } = ["dwm.exe", "PcTuner.App.exe"];
    public double CaptureMinEncoderPercent { get; set; } = 3;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Loads overrides from a file; a missing file means defaults.</summary>
    public static RuleSettings Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<RuleSettings>(File.ReadAllText(path), JsonOptions) ?? new RuleSettings()
        : new RuleSettings();
}
