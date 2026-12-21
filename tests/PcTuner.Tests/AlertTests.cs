using System.IO;
using PcTuner.Core;
using PcTuner.Core.Metrics;
using PcTuner.Core.Store;
using PcTuner.Core.Watch;

namespace PcTuner.Tests;

/// <summary>The user's own alerts: when they fire, when they clear, what they say, and what they accept.</summary>
public class AlertTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const double Gb = 1L << 30, Mb = 1L << 20;
    private const string Cpu = "cpu.total";

    private static AlertRule Rule(string metric = Cpu, AlertOp op = AlertOp.Above, double value = 80, double forSeconds = 5, bool enabled = true) =>
        new() { Metric = metric, Op = op, Value = value, ForSeconds = forSeconds, Enabled = enabled };

    private static AlertRule Added(AlertBook book, AlertRule rule)
    {
        var kept = book.Set(rule, out string? refusal);
        Assert.Null(refusal);
        return kept!;
    }

    /// <summary>Feeds one value a second, starting at <paramref name="second"/>+1, and returns the second reached.</summary>
    private static int Feed(AlertBook book, int second, params double?[] values)
    {
        foreach (double? value in values)
        {
            second++;
            book.Evaluate(_ => value, 1, T0.AddSeconds(second));
        }
        return second;
    }

    private static AlertRule Only(AlertBook book) => Assert.Single(book.Rules);

    // --- firing ---

    [Fact]
    public void An_alert_fires_only_after_its_condition_has_held_for_the_time_asked()
    {
        var book = new AlertBook();
        var rule = Added(book, Rule());
        Assert.False(rule.Firing);
        Assert.Equal(WatchText.IdLength, rule.Id.Length);

        int at = Feed(book, 0, 90, 90, 90, 90);
        Assert.False(Only(book).Firing);
        Assert.Equal(90, Only(book).Latest);
        Assert.Empty(book.Findings(_ => null));
        int before = book.Version;

        at = Feed(book, at, 90);
        var firing = Only(book);
        Assert.True(firing.Firing);
        Assert.Equal(T0.AddSeconds(5), firing.FiringSince);
        Assert.Equal(T0.AddSeconds(5), firing.LastFired);
        Assert.Equal(1, firing.TimesFired);
        Assert.True(book.Version > before);

        // Still firing is not firing again.
        Feed(book, at, 95, 99, 100);
        Assert.Equal(1, Only(book).TimesFired);
        Assert.Equal(T0.AddSeconds(5), Only(book).FiringSince);
    }

    [Fact]
    public void A_break_in_the_condition_starts_the_wait_again()
    {
        var book = new AlertBook();
        Added(book, Rule());

        int at = Feed(book, 0, 90, 90, 90, 70, 90, 90, 90, 90);
        Assert.False(Only(book).Firing);
        Feed(book, at, 90);
        Assert.True(Only(book).Firing);
        Assert.Equal(T0.AddSeconds(9), Only(book).FiringSince);
    }

    [Fact]
    public void A_value_exactly_on_the_line_is_neither_above_nor_below()
    {
        var book = new AlertBook();
        Added(book, Rule(forSeconds: 0));
        Added(book, Rule(op: AlertOp.Below, forSeconds: 0));
        Feed(book, 0, 80, 80);
        Assert.All(book.Rules, r => Assert.False(r.Firing));
    }

    [Fact]
    public void An_alert_with_no_wait_fires_at_once()
    {
        var book = new AlertBook();
        Added(book, Rule(op: AlertOp.Below, value: 10, forSeconds: 0));
        Feed(book, 0, 9);
        Assert.True(Only(book).Firing);
    }

    [Fact]
    public void A_firing_alert_does_not_flap_when_the_value_sits_on_the_line()
    {
        var book = new AlertBook();
        Added(book, Rule(value: 100, forSeconds: 0));
        double margin = 100 * AlertBook.HysteresisShare;

        int at = Feed(book, 0, 101);
        Assert.True(Only(book).Firing);
        int version = book.Version;

        // Hovering around the line, never far enough back to clear.
        at = Feed(book, at, 99.9, 100.1, 100, 99.5, 100 - margin + 0.01, 101);
        Assert.True(Only(book).Firing);
        Assert.Equal(1, Only(book).TimesFired);
        Assert.Equal(version, book.Version);

        at = Feed(book, at, 100 - margin);
        Assert.False(Only(book).Firing);
        Assert.Null(Only(book).FiringSince);
        Assert.Equal(T0.AddSeconds(1), Only(book).LastFired); // when it last fired is remembered

        Feed(book, at, 100.5);
        Assert.True(Only(book).Firing);
        Assert.Equal(2, Only(book).TimesFired);
    }

    [Fact]
    public void Hysteresis_works_the_other_way_for_a_below_alert()
    {
        var book = new AlertBook();
        Added(book, Rule(op: AlertOp.Below, value: 10, forSeconds: 0));

        int at = Feed(book, 0, 9, 10.1, 10.19);
        Assert.True(Only(book).Firing);
        Feed(book, at, 10.2);
        Assert.False(Only(book).Firing);
    }

    [Fact]
    public void An_alert_above_zero_can_still_clear()
    {
        // A share of zero is zero: asking a count to go below nothing before clearing would never clear.
        var book = new AlertBook();
        Added(book, Rule(value: 0, forSeconds: 0));
        int at = Feed(book, 0, 3);
        Assert.True(Only(book).Firing);
        Feed(book, at, 0);
        Assert.False(Only(book).Firing);
    }

    [Fact]
    public void A_missing_reading_pauses_the_wait_and_neither_fires_nor_clears()
    {
        var book = new AlertBook();
        Added(book, Rule());

        int at = Feed(book, 0, 90, 90, 90, null, null, double.NaN, null, double.PositiveInfinity);
        Assert.False(Only(book).Firing);
        Assert.Null(Only(book).Latest);

        // Two more seconds of the condition make the five; the gap neither counted nor reset it.
        at = Feed(book, at, 90);
        Assert.False(Only(book).Firing);
        at = Feed(book, at, 90);
        Assert.True(Only(book).Firing);

        // No reading while firing: it stays as it is.
        at = Feed(book, at, null, null, null);
        Assert.True(Only(book).Firing);
        Assert.Null(Only(book).Latest);
        Assert.Equal(1, Only(book).TimesFired);
        Assert.Contains("There is no reading right now", Assert.Single(book.Findings(_ => null)).Evidence);
    }

    [Theory]
    [InlineData(3600.0)]
    [InlineData(10.5)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Time_nobody_watched_does_not_count_towards_the_wait(double elapsed)
    {
        var book = new AlertBook();
        Added(book, Rule(forSeconds: 5));
        Feed(book, 0, 90, 90);
        book.Evaluate(_ => 90, elapsed, T0.AddHours(1)); // the PC slept
        Assert.False(Only(book).Firing);
        Feed(book, 3600, 90, 90);
        Assert.False(Only(book).Firing);
        Feed(book, 3602, 90);
        Assert.True(Only(book).Firing);
    }

    [Fact]
    public void A_disabled_alert_is_not_checked_and_disabling_clears_it()
    {
        var book = new AlertBook();
        var rule = Added(book, Rule(forSeconds: 0, enabled: false));
        int asked = 0;
        book.Evaluate(_ => { asked++; return 99; }, 1, T0.AddSeconds(1));
        Assert.Equal(0, asked);
        Assert.False(Only(book).Firing);
        Assert.Null(Only(book).Latest);

        rule.Enabled = true;
        Added(book, rule);
        Feed(book, 1, 99);
        Assert.True(Only(book).Firing);

        rule.Enabled = false;
        Added(book, rule);
        Assert.False(Only(book).Firing);
        Assert.Empty(book.Findings(_ => null));
        Assert.Equal(1, Only(book).TimesFired);
    }

    [Fact]
    public void Each_alert_is_asked_for_its_own_metric()
    {
        var book = new AlertBook();
        var cpu = Added(book, Rule(forSeconds: 0));
        var memory = Added(book, Rule("app:chrome.exe:private", value: 8 * Gb, forSeconds: 0));
        var values = new Dictionary<string, double?> { [Cpu] = 50, ["app:chrome.exe:private"] = 9 * Gb };
        book.Evaluate(id => values[id], 1, T0.AddSeconds(1));

        Assert.False(book.Rules.Single(r => r.Id == cpu.Id).Firing);
        Assert.True(book.Rules.Single(r => r.Id == memory.Id).Firing);
    }

    // --- setting ---

    [Fact]
    public void Only_what_a_user_sets_is_taken_from_a_rule()
    {
        var book = new AlertBook();
        var hostile = Rule();
        hostile.Firing = true;
        hostile.FiringSince = T0;
        hostile.LastFired = T0;
        hostile.TimesFired = 1_000_000;
        hostile.Latest = 42;

        var kept = Added(book, hostile);
        Assert.False(kept.Firing);
        Assert.Null(kept.FiringSince);
        Assert.Null(kept.LastFired);
        Assert.Equal(0, kept.TimesFired);
        Assert.Null(kept.Latest);
        Assert.Empty(book.Findings(_ => null));
    }

    [Fact]
    public void Changing_an_alert_keeps_its_id_and_history_and_makes_it_wait_again()
    {
        var book = new AlertBook();
        var rule = Added(book, Rule(forSeconds: 2));
        int at = Feed(book, 0, 90, 90);
        Assert.True(Only(book).Firing);

        rule.Value = 85;
        rule.TimesFired = 77; // not the caller's to say
        var changed = Added(book, rule);
        Assert.Equal(rule.Id, changed.Id);
        Assert.Equal(85, changed.Value);
        Assert.Equal(1, changed.TimesFired);
        Assert.Equal(T0.AddSeconds(2), changed.LastFired);
        Assert.False(changed.Firing);

        at = Feed(book, at, 90);
        Assert.False(Only(book).Firing);
        Feed(book, at, 90);
        Assert.True(Only(book).Firing);
        Assert.Equal(2, Only(book).TimesFired);
    }

    [Fact]
    public void What_set_returns_and_what_rules_returns_are_copies()
    {
        var book = new AlertBook();
        var kept = Added(book, Rule());
        kept.Value = -1;
        book.Rules[0].Metric = "changed";
        Assert.Equal(80, Only(book).Value);
        Assert.Equal(Cpu, Only(book).Metric);
    }

    [Fact]
    public void An_id_the_book_did_not_hand_out_is_refused()
    {
        var book = new AlertBook();
        var rule = Rule();
        rule.Id = "x\"><script>";
        Assert.Null(book.Set(rule, out string? refusal));
        Assert.Equal("That alert no longer exists.", refusal);
        Assert.Empty(book.Rules);
        Assert.Equal(0, book.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("cpu total")]
    [InlineData("cpu.total\n")]
    [InlineData("cpu/total")]
    [InlineData(@"..\..\secrets")]
    [InlineData("cpu.total; rm -rf")]
    [InlineData("gpu.0.temp\0")]
    [InlineData("app:")]
    [InlineData("app::cpu")]
    [InlineData("app:chrome.exe")]
    [InlineData("app:chrome.exe:")]
    [InlineData("app:chrome.exe:Private")]
    [InlineData("app:chrome.exe:private memory")]
    [InlineData("app:chrome.exe:cpu2")]
    [InlineData(@"app:C:\Windows\cmd.exe:cpu")]
    [InlineData(@"app:..\chrome.exe:cpu")]
    [InlineData("app:..:cpu")]
    [InlineData("app:chrome*.exe:cpu")]
    [InlineData("app:chrome.exe :cpu")]
    [InlineData("app:chrome\n.exe:cpu")]
    [InlineData("app:chrome.exe:averyveryverylongwordthatisnotametric")]
    [InlineData("APP:chrome.exe:cpu")]
    public void A_metric_that_is_not_shaped_like_one_is_refused(string? metric)
    {
        var book = new AlertBook();
        Assert.Null(book.Set(Rule(metric!), out string? refusal));
        Assert.Equal("That is not a metric an alert can be set on.", refusal);
        Assert.Empty(book.Rules);
        Assert.False(AlertBook.IsMetricId(metric));
    }

    [Theory]
    [InlineData("cpu.total")]
    [InlineData("cpu.core.3")]
    [InlineData("gpu.0.temp")]
    [InlineData("disk.C.busy")]
    [InlineData("frames.p99")]
    [InlineData("app:chrome.exe:private")]
    [InlineData("app:My App (x86) v1.2.exe:workingset")]
    [InlineData("app:System:handles")]
    public void Metrics_from_the_catalog_grammar_are_accepted(string metric)
    {
        var book = new AlertBook();
        Assert.NotNull(book.Set(Rule(metric), out string? refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void A_metric_id_that_is_too_long_is_refused()
    {
        var book = new AlertBook();
        Assert.Null(book.Set(Rule(new string('a', AlertBook.MaxMetricLength + 1)), out _));
        Assert.Null(book.Set(Rule("app:" + new string('a', WatchText.MaxProgramLength + 1) + ":cpu"), out _));
        Assert.NotNull(book.Set(Rule(new string('a', AlertBook.MaxMetricLength)), out _));
        Assert.NotNull(book.Set(Rule("app:" + new string('a', WatchText.MaxProgramLength) + ":workingset"), out _));
    }

    [Theory]
    [InlineData(double.NaN, 5.0)]
    [InlineData(double.PositiveInfinity, 5.0)]
    [InlineData(double.NegativeInfinity, 5.0)]
    [InlineData(80.0, -1.0)]
    [InlineData(80.0, double.NaN)]
    [InlineData(80.0, double.PositiveInfinity)]
    [InlineData(80.0, AlertBook.MaxForSeconds + 1)]
    [InlineData(80.0, 1e300)]
    public void A_value_or_wait_that_is_not_a_sensible_number_is_refused(double value, double forSeconds)
    {
        var book = new AlertBook();
        Assert.Null(book.Set(Rule(value: value, forSeconds: forSeconds), out string? refusal));
        Assert.False(string.IsNullOrWhiteSpace(refusal));
        Assert.Empty(book.Rules);
    }

    [Fact]
    public void An_operator_that_does_not_exist_and_a_missing_rule_are_refused()
    {
        var book = new AlertBook();
        Assert.Null(book.Set(Rule(op: (AlertOp)7), out string? refusal));
        Assert.NotNull(refusal);
        Assert.Null(book.Set(null!, out refusal));
        Assert.NotNull(refusal);
    }

    [Fact]
    public void The_limits_themselves_are_accepted()
    {
        var book = new AlertBook();
        Assert.NotNull(book.Set(Rule(value: -273.15, forSeconds: AlertBook.MinForSeconds), out _));
        Assert.NotNull(book.Set(Rule(value: 1e18, forSeconds: AlertBook.MaxForSeconds), out _));
    }

    [Fact]
    public void Only_so_many_alerts_can_exist_but_changing_one_still_works_at_the_limit()
    {
        var book = new AlertBook();
        AlertRule last = new();
        for (int i = 0; i < AlertBook.MaxAlerts; i++) last = Added(book, Rule(value: i));

        Assert.Null(book.Set(Rule(), out string? refusal));
        Assert.Contains("Remove one first", refusal);
        Assert.Equal(AlertBook.MaxAlerts, book.Rules.Count);

        last.Value = 99;
        Added(book, last);
        Assert.True(book.Remove(last.Id));
        Assert.False(book.Remove(last.Id));
        Assert.False(book.Remove("nosuchalert"));
        Added(book, Rule());
    }

    // --- the findings ---

    private static MetricInfo Info(string name, string unit) => new() { Name = name, Unit = unit };

    private static Finding Fired(AlertBook book, AlertRule rule, double value, int seconds, MetricInfo? info)
    {
        var kept = Added(book, rule);
        for (int i = 1; i <= seconds; i++) book.Evaluate(id => id == rule.Metric ? value : null, 1, T0.AddSeconds(i));
        return Assert.Single(book.Findings(id => id == rule.Metric ? info : null), f => f.Id == "alert:" + kept.Id);
    }

    [Fact]
    public void A_firing_alert_is_a_finding_that_is_plainly_the_users_own()
    {
        var book = new AlertBook();
        var finding = Fired(book, Rule("app:chrome.exe:private", value: 8 * Gb, forSeconds: 120), 8.4 * Gb, 180, Info("chrome: private memory", "bytes"));

        Assert.Equal("Your alert: chrome private memory is above 8.0 GB", finding.Title);
        Assert.Equal("It is 8.4 GB now. It has been above your limit of 8.0 GB for 3 minutes.", finding.Evidence);
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Equal("alert:" + Only(book).Id, finding.Id);
        Assert.Equal("", finding.Subject);
        Assert.Contains("You set this alert yourself", finding.Advice);
    }

    [Theory]
    [InlineData("bytes", 512 * Mb, 300 * Mb, "512 MB", "300 MB")]
    [InlineData("bytes", 1.5 * Gb, 100 * 1024.0, "1.5 GB", "100 KB")]
    [InlineData("bytes/s", 20 * Mb, 12 * Mb, "20 MB/s", "12 MB/s")]
    [InlineData("%", 20.0, 12.34, "20%", "12.3%")]
    [InlineData("°C", 85.0, 79.5, "85 °C", "79.5 °C")]
    [InlineData("count", 5000.0, 4999.0, "5000", "4999")]
    [InlineData("fps", 60.0, 48.25, "60 fps", "48.25 fps")]
    [InlineData("", 60.0, 48.256, "60", "48.26")]
    public void Values_are_written_in_the_words_of_their_unit(string unit, double threshold, double value, string thresholdText, string valueText)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE"); // writes 12,3
            var finding = Fired(new AlertBook(), Rule("some.metric", AlertOp.Below, threshold, forSeconds: 0), value, 45, Info("Some figure", unit));
            Assert.Equal($"Your alert: Some figure is below {thresholdText}", finding.Title);
            Assert.Equal($"It is {valueText} now. It has been below your limit of {thresholdText} for 45 seconds.", finding.Evidence);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_metric_the_catalog_does_not_know_is_shown_by_its_id()
    {
        var finding = Fired(new AlertBook(), Rule("gpu.0.power", value: 300, forSeconds: 0), 320.5, 1, null);
        Assert.Equal("Your alert: gpu.0.power is above 300", finding.Title);
        Assert.StartsWith("It is 320.5 now.", finding.Evidence);
    }

    [Fact]
    public void Only_firing_alerts_are_findings()
    {
        var book = new AlertBook();
        Added(book, Rule(value: 50, forSeconds: 0));
        Added(book, Rule(value: 95, forSeconds: 0));
        Added(book, Rule(value: 10, forSeconds: 60));
        Feed(book, 0, 90);
        Assert.Single(book.Findings(_ => null));
    }

    // --- programs the recorder must track ---

    [Fact]
    public void Programs_named_by_enabled_alerts_are_listed_once_each()
    {
        var book = new AlertBook();
        Assert.Empty(book.ProgramsNeeded);
        Added(book, Rule("app:chrome.exe:private"));
        Added(book, Rule("app:Chrome.exe:cpu"));
        Added(book, Rule("cpu.total"));
        Added(book, Rule("app:My App (x86).exe:handles"));
        Added(book, Rule("app:off.exe:cpu", enabled: false));

        Assert.Equal(new[] { "chrome.exe", "My App (x86).exe" }, book.ProgramsNeeded);
    }

    // --- the file ---

    [Fact]
    public void Alerts_survive_a_restart_but_firing_is_found_out_again()
    {
        using var folder = new TempFolder();
        string path = folder.File("alerts.json");

        var first = new AlertBook(path, () => T0);
        var memory = Added(first, Rule("app:chrome.exe:private", value: 8 * Gb, forSeconds: 2));
        var idle = Added(first, Rule(op: AlertOp.Below, value: 5, forSeconds: 600, enabled: false));
        Feed(first, 0, 9 * Gb, 9 * Gb);
        Assert.True(first.Rules[0].Firing);
        first.Flush(T0.AddSeconds(2));

        var second = new AlertBook(path, () => T0);
        Assert.Equal(LoadOutcome.Read, second.LastLoad);
        Assert.Equal(2, second.Rules.Count);
        var back = second.Rules[0];
        Assert.Equal(memory.Id, back.Id);
        Assert.Equal("app:chrome.exe:private", back.Metric);
        Assert.Equal(AlertOp.Above, back.Op);
        Assert.Equal(8 * Gb, back.Value);
        Assert.Equal(2, back.ForSeconds);
        Assert.True(back.Enabled);
        Assert.Equal(1, back.TimesFired);
        Assert.Equal(T0.AddSeconds(2), back.LastFired);
        Assert.False(back.Firing);
        Assert.Null(back.FiringSince);
        Assert.Null(back.Latest);
        Assert.Equal(idle.Id, second.Rules[1].Id);
        Assert.Equal(AlertOp.Below, second.Rules[1].Op);
        Assert.False(second.Rules[1].Enabled);
        Assert.Empty(second.Findings(_ => null));

        // It has to hold for its full time again before it fires.
        int at = Feed(second, 10, 9 * Gb);
        Assert.False(second.Rules[0].Firing);
        Feed(second, at, 9 * Gb);
        Assert.True(second.Rules[0].Firing);
        Assert.Equal(2, second.Rules[0].TimesFired);

        Assert.True(second.Remove(memory.Id));
        Assert.Equal(idle.Id, Assert.Single(new AlertBook(path).Rules).Id);
    }

    [Fact]
    public void Firing_is_written_now_and_then_without_a_flush()
    {
        using var folder = new TempFolder();
        string path = folder.File("alerts.json");
        var book = new AlertBook(path, () => T0);
        Added(book, Rule(forSeconds: 0));

        Feed(book, 0, 90);
        Assert.Equal(0, Assert.Single(new AlertBook(path).Rules).TimesFired); // too soon after the last save
        for (int i = 2; i <= AlertBook.SaveEverySeconds; i++) book.Evaluate(_ => 90, 1, T0.AddSeconds(i));
        Assert.Equal(1, Assert.Single(new AlertBook(path).Rules).TimesFired);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_book_starts_empty()
    {
        using var folder = new TempFolder();
        string path = folder.File("alerts.json");
        File.WriteAllText(path, "not json at all");

        var book = new AlertBook(path, () => T0);
        Assert.Equal(LoadOutcome.Damaged, book.LastLoad);
        Assert.Empty(book.Rules);
        Assert.Single(Directory.GetFiles(folder.Path, "alerts.json.damaged-*"));

        Added(book, Rule());
        Assert.Single(new AlertBook(path).Rules);
    }

    /// <summary>The same shape as the book's own file, so a test can write what a hand edit might.</summary>
    private sealed class FileDoc
    {
        public List<AlertRule?> Alerts { get; set; } = [];
    }

    [Fact]
    public void A_whole_file_holding_nonsense_is_not_trusted()
    {
        using var folder = new TempFolder();
        string path = folder.File("alerts.json");
        static AlertRule Stored(string id, string metric = Cpu, double forSeconds = 5, int fired = 3) =>
            new() { Id = id, Metric = metric, Value = 80, ForSeconds = forSeconds, Firing = true, FiringSince = T0, Latest = 5, TimesFired = fired };

        var doc = new FileDoc
        {
            Alerts =
            [
                null,
                Stored(""),
                Stored("x\"><script>"),
                Stored("bad1", @"app:..\evil.exe:cpu"),
                Stored("bad2", forSeconds: -5),
                Stored("good1"),
                Stored("good1", "gpu.0.temp"), // the same id twice
                Stored("good2", fired: -9),
            ],
        };
        for (int i = 0; i < AlertBook.MaxAlerts + 10; i++) doc.Alerts.Add(Stored("more" + i));
        Assert.True(new SafeFile<FileDoc>(path, AlertBook.Schema).Save(doc, T0));

        var book = new AlertBook(path, () => T0);
        var rules = book.Rules;
        Assert.Equal(AlertBook.MaxAlerts, rules.Count);
        Assert.Equal("good1", rules[0].Id);
        Assert.Equal(Cpu, rules[0].Metric);
        Assert.Equal(3, rules[0].TimesFired);
        Assert.Equal("good2", rules[1].Id);
        Assert.Equal(0, rules[1].TimesFired);
        Assert.All(rules, r => Assert.False(r.Firing)); // never believed from a file
        Assert.All(rules, r => Assert.Null(r.Latest));
        Assert.Empty(book.Findings(_ => null));
    }
}
