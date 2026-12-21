using PcTuner.Core.Metrics;
using PcTuner.Core.Store;

namespace PcTuner.Core.Watch;

/// <summary>
/// The user's own alerts: "tell me when chrome's private memory is above 8 GB for two minutes". Each second
/// the collector asks every enabled alert's metric for its newest value; an alert fires once its condition
/// has held for as long as the user asked, and shows as a finding that is clearly theirs, not the analysis'.
///
/// - No reading is not a reading of zero. While a metric has no value the condition is neither true nor
///   false: the hold timer waits, and an alert that is firing stays as it is.
/// - Only what the user set, and how often it has fired, is kept on disk (through <see cref="SafeFile{T}"/>).
///   Whether it is firing is found out again after a restart, by holding for the full time again.
/// - The collector is the only writer of the file.
/// </summary>
public sealed class AlertBook
{
    public const int Schema = 1;
    public const int MaxAlerts = 32;
    /// <summary>Room for "app:", the longest program name allowed, and what is measured.</summary>
    public const int MaxMetricLength = 130;
    /// <summary>The part after the last colon of a program metric ("private", "workingset") is a short word.</summary>
    public const int MaxWhatLength = 20;
    public const double MinForSeconds = 0;
    public const double MaxForSeconds = 24 * 60 * 60;
    /// <summary>
    /// How far back past its threshold a value must come before a firing alert clears, as a share of the
    /// threshold. Without it a value sitting on the line would fire and clear every other second. It is a
    /// share and not an amount because metrics run from fractions to billions of bytes; with a threshold of
    /// zero it is therefore nothing, which is right for figures that cannot go below zero.
    /// </summary>
    public const double HysteresisShare = 0.02;
    /// <summary>
    /// Firing is written to disk at most this often. An alert with no hold time on a jumpy metric can fire
    /// every few seconds, and each save flushes to the disk.
    /// </summary>
    public const double SaveEverySeconds = 30;

    private const string ProgramPrefix = "app:";

    private sealed class Stored
    {
        public List<AlertRule> Alerts { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly SafeFile<Stored>? _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<AlertRule> _rules = [];
    /// <summary>Seconds each alert's condition has held without a break. Not part of the wire type, so kept beside it.</summary>
    private readonly Dictionary<string, double> _held = new(StringComparer.Ordinal);
    private DateTimeOffset _saved;
    private bool _unsaved;

    /// <summary>Grows when an alert is set or removed and when one starts or stops firing. Not for a new latest value alone.</summary>
    public int Version { get; private set; }

    /// <summary>What happened when the stored alerts were read, for the log and for tests.</summary>
    public LoadOutcome LastLoad { get; } = LoadOutcome.Missing;

    /// <param name="path">The file the alerts are kept in. Null keeps them in memory only.</param>
    /// <param name="clock">Asked only by <see cref="Set"/> and <see cref="Remove"/>, which carry no time of their own, to date the save.</param>
    public AlertBook(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        if (path is null) return;

        _file = new SafeFile<Stored>(path, Schema);
        var stored = _file.Load();
        LastLoad = _file.LastLoad;
        if (stored?.Alerts is null) return;

        // A whole file is not the same as a sensible one: every rule goes through the same checks as a new one.
        int refused = 0;
        foreach (var rule in stored.Alerts)
        {
            if (rule is null || !WatchText.IsId(rule.Id) || _rules.Count >= MaxAlerts || _rules.Exists(r => r.Id == rule.Id) || Refusal(rule) is not null)
            {
                refused++;
                continue;
            }
            var kept = UserPart(rule);
            kept.Id = rule.Id;
            kept.TimesFired = Math.Max(0, rule.TimesFired);
            kept.LastFired = rule.LastFired;
            _rules.Add(kept);
        }
        if (refused > 0) Log.Warn($"{refused} stored alerts could not be used and were dropped");
    }

    // --- commands ---

    /// <summary>
    /// Adds an alert (empty <see cref="AlertRule.Id"/>) or changes one. Only what a user sets is taken from
    /// <paramref name="rule"/>; whether it is firing and how often it has fired are the collector's to say.
    /// Returns the alert as kept, or null with one plain sentence in <paramref name="refusal"/>.
    /// </summary>
    public AlertRule? Set(AlertRule rule, out string? refusal)
    {
        refusal = rule is null ? "No alert was given." : Refusal(rule);
        if (refusal is not null) return null;

        lock (_gate)
        {
            var kept = UserPart(rule!);
            if (string.IsNullOrEmpty(rule!.Id))
            {
                if (_rules.Count >= MaxAlerts)
                {
                    refusal = $"There are already {MaxAlerts} alerts, which is the most. Remove one first.";
                    return null;
                }
                kept.Id = WatchText.NewId();
                _rules.Add(kept);
            }
            else
            {
                // An id is only ever one this book handed out. It ends up inside a finding's id, so a made-up
                // one is refused and never adopted.
                int i = _rules.FindIndex(r => r.Id == rule.Id);
                if (i < 0)
                {
                    refusal = "That alert no longer exists.";
                    return null;
                }
                kept.Id = _rules[i].Id;
                kept.TimesFired = _rules[i].TimesFired;
                kept.LastFired = _rules[i].LastFired;
                // A changed alert is a new question: it has to hold for its full time again.
                _rules[i] = kept;
            }
            _held.Remove(kept.Id);
            Version++;
            Save(_clock());
            return Copy(kept);
        }
    }

    /// <summary>False when there is no such alert.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            if (_rules.RemoveAll(r => r.Id == id) == 0) return false;
            _held.Remove(id);
            Version++;
            Save(_clock());
            return true;
        }
    }

    /// <summary>Every alert with its current state, as copies the caller may keep. This is what goes in <see cref="WatchInfo.Alerts"/>.</summary>
    public IReadOnlyList<AlertRule> Rules
    {
        get { lock (_gate) return [.. _rules.Select(Copy)]; }
    }

    /// <summary>
    /// The file names that enabled alerts need figures for (metrics of the form "app:&lt;name&gt;:&lt;what&gt;"), so the
    /// metric recorder can be told to track those programs even when they are too small to be recorded otherwise.
    /// </summary>
    public IEnumerable<string> ProgramsNeeded
    {
        get
        {
            lock (_gate)
            {
                return [.. _rules.Where(r => r.Enabled).Select(r => ProgramOf(r.Metric)).OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
            }
        }
    }

    /// <summary>On shutdown: writes fire counts that have not been written yet.</summary>
    public void Flush(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_unsaved) Save(now);
        }
    }

    // --- checking ---

    /// <summary>
    /// Checks every enabled alert against the newest value of its metric.
    /// </summary>
    /// <param name="latestValueOf">The newest value of a metric id, or null when it has none right now.</param>
    /// <param name="elapsedSeconds">The time since the last check. A gap (the PC slept) adds nothing to a hold timer: nobody saw the condition hold through it.</param>
    public void Evaluate(Func<string, double?> latestValueOf, double elapsedSeconds, DateTimeOffset now)
    {
        lock (_gate)
        {
            double elapsed = elapsedSeconds > 0 && elapsedSeconds <= WatchRunner.GapSeconds ? elapsedSeconds : 0;
            foreach (var rule in _rules)
            {
                if (!rule.Enabled)
                {
                    rule.Latest = null;
                    _held.Remove(rule.Id);
                    if (rule.Firing) Clear(rule);
                    continue;
                }

                double? value = latestValueOf(rule.Metric);
                if (value is { } read && !double.IsFinite(read)) value = null;
                rule.Latest = value;
                // No reading: neither true nor false. The timer waits where it is.
                if (value is not { } v) continue;

                double held = _held.GetValueOrDefault(rule.Id);
                bool past = rule.Op == AlertOp.Above ? v > rule.Value : v < rule.Value;
                if (rule.Firing)
                {
                    double margin = Math.Abs(rule.Value) * HysteresisShare;
                    bool back = rule.Op == AlertOp.Above ? v <= rule.Value - margin : v >= rule.Value + margin;
                    if (back) Clear(rule);
                    else _held[rule.Id] = held + elapsed;
                }
                else if (past)
                {
                    _held[rule.Id] = held += elapsed;
                    if (held >= rule.ForSeconds)
                    {
                        rule.Firing = true;
                        rule.FiringSince = rule.LastFired = now;
                        rule.TimesFired++;
                        Version++;
                        _unsaved = true;
                    }
                }
                // One reading on the right side of the line and the count starts again: "for two minutes"
                // means two minutes without a break.
                else _held.Remove(rule.Id);
            }

            if (_unsaved && (now - _saved).Duration().TotalSeconds >= SaveEverySeconds) Save(now);
        }
    }

    private void Clear(AlertRule rule)
    {
        rule.Firing = false;
        rule.FiringSince = null;
        _held.Remove(rule.Id);
        Version++;
    }

    /// <summary>
    /// One finding per firing alert, worded so it is plainly the user's own alert and not something the
    /// analysis concluded. Always <see cref="Severity.Info"/>: the user chose the line, so how bad it is to
    /// cross it is theirs to judge.
    /// </summary>
    /// <param name="describe">What a metric id measures, for its name and unit. Null when the catalog does not know it; the id is shown then.</param>
    public IReadOnlyList<Finding> Findings(Func<string, MetricInfo?> describe)
    {
        lock (_gate)
        {
            var findings = new List<Finding>();
            foreach (var rule in _rules.Where(r => r.Firing))
            {
                var metric = describe(rule.Metric);
                // "chrome: private memory" reads better inside a sentence without its colon.
                string name = string.IsNullOrWhiteSpace(metric?.Name) ? rule.Metric : metric!.Name.Replace(": ", " ");
                string unit = metric?.Unit ?? "";
                string side = rule.Op == AlertOp.Above ? "above" : "below";
                string threshold = Format(rule.Value, unit);
                string now = rule.Latest is { } latest ? $"It is {Format(latest, unit)} now" : "There is no reading right now";
                findings.Add(new Finding
                {
                    Id = "alert:" + rule.Id,
                    Severity = Severity.Info,
                    Title = $"Your alert: {name} is {side} {threshold}",
                    Evidence = $"{now}. It has been {side} your limit of {threshold} for {WatchText.Duration(_held.GetValueOrDefault(rule.Id))}.",
                    Advice = "You set this alert yourself. It clears when the value comes back; change or remove it if it is no longer useful.",
                    // No Subject: that would put the user's own alert on a program's long-term record of problems.
                });
            }
            return findings;
        }
    }

    /// <summary>A value in the words its unit calls for: bytes as GB or MB, a rate per second, percent, degrees.</summary>
    internal static string Format(double value, string unit) => unit switch
    {
        "bytes" => WatchText.Bytes(value),
        "bytes/s" => WatchText.Bytes(value) + "/s",
        "%" => WatchText.Number(value) + "%",
        "°C" => WatchText.Number(value) + " °C",
        "count" => WatchText.Number(value, "0"),
        "" => WatchText.Number(value, "0.##"),
        _ => WatchText.Number(value, "0.##") + " " + unit,
    };

    // --- checks on what comes in ---

    /// <summary>Why a rule cannot be accepted, in one plain sentence; null when it can.</summary>
    private static string? Refusal(AlertRule rule)
    {
        if (!IsMetricId(rule.Metric)) return "That is not a metric an alert can be set on.";
        if (!Enum.IsDefined(rule.Op)) return "An alert is either for above a value or for below it.";
        if (!double.IsFinite(rule.Value)) return "The alert's value has to be a number.";
        // Written so that "not a number" fails it too.
        if (!(rule.ForSeconds >= MinForSeconds && rule.ForSeconds <= MaxForSeconds))
            return $"An alert can wait up to {WatchText.Duration(MaxForSeconds)} before it counts, and not less than no time at all.";
        return null;
    }

    /// <summary>
    /// True for text shaped like a metric id (the grammar is at the top of MetricInfo.cs). Whether such a
    /// metric exists is not checked: one for a program that is not running yet is still a fair alert.
    /// </summary>
    public static bool IsMetricId(string? id)
    {
        if (id is not { Length: > 0 and <= MaxMetricLength }) return false;
        if (!id.StartsWith(ProgramPrefix, StringComparison.Ordinal))
            return id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
        return ProgramOf(id) is not null;
    }

    /// <summary>The file name in "app:&lt;name&gt;:&lt;what&gt;", or null when the id is not a well-formed program metric.</summary>
    private static string? ProgramOf(string id)
    {
        if (!id.StartsWith(ProgramPrefix, StringComparison.Ordinal)) return null;
        // A file name can hold spaces, dots and brackets but never a colon, so the last colon ends it.
        int end = id.LastIndexOf(':');
        if (end <= ProgramPrefix.Length) return null;
        string name = id[ProgramPrefix.Length..end], what = id[(end + 1)..];
        if (what.Length is 0 or > MaxWhatLength || !what.All(char.IsAsciiLetterLower)) return null;
        return WatchText.IsProgramName(name, out _) ? name : null;
    }

    /// <summary>A fresh rule holding only what the user sets.</summary>
    private static AlertRule UserPart(AlertRule rule) => new()
    {
        Metric = rule.Metric, Op = rule.Op, Value = rule.Value, ForSeconds = rule.ForSeconds, Enabled = rule.Enabled,
    };

    private static AlertRule Copy(AlertRule rule) => new()
    {
        Id = rule.Id, Metric = rule.Metric, Op = rule.Op, Value = rule.Value, ForSeconds = rule.ForSeconds, Enabled = rule.Enabled,
        Firing = rule.Firing, FiringSince = rule.FiringSince, LastFired = rule.LastFired, TimesFired = rule.TimesFired, Latest = rule.Latest,
    };

    private void Save(DateTimeOffset now)
    {
        _saved = now;
        if (_file is null || _file.Newer)
        {
            _unsaved = false; // nowhere to write it, so nothing is waiting
            return;
        }

        var stored = new Stored
        {
            Alerts = [.. _rules.Select(r =>
            {
                var kept = UserPart(r);
                kept.Id = r.Id;
                kept.TimesFired = r.TimesFired;
                kept.LastFired = r.LastFired;
                return kept;
            })],
        };
        // A failed write is logged by the file and tried again from the next check, once the save interval has passed.
        _unsaved = !_file.Save(stored, now);
    }
}
