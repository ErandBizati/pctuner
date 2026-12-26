using System.Diagnostics;
using System.IO;
using PcTuner.Core;
using PcTuner.Core.Frames;
using PcTuner.Core.Metrics;
using Xunit.Abstractions;

namespace PcTuner.Tests;

/// <summary>The recorder: two grains, gaps, programs coming and going, the day files, and the compare arithmetic.</summary>
public class MetricStoreTests(ITestOutputHelper output)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const long Gb = 1L << 30;
    private const string Today = "2026-12-01.pcm";

    private static MetricStore New(string? folder = null, DateTimeOffset? now = null) => new(folder, () => now ?? Noon, Zone);

    private static ProcessInfo Proc(string name, double cpu = 0, double privateGb = 0, double gpu = 0, double writeMb = 0, int pid = 1) => new()
    {
        Pid = pid, Name = name, CpuPercent = cpu, PrivateBytes = (long)(privateGb * Gb), GpuPercent = gpu, WriteBytesPerSec = writeMb * (1 << 20), Handles = 100,
    };

    private static Snapshot Snap(double cpu = 20, params ProcessInfo[] processes) => Scenario.Snap(cpu, processes: processes);

    /// <summary>One sample a second. <paramref name="make"/> is given the number of the second; the time is set here.</summary>
    private static DateTimeOffset Run(MetricStore store, DateTimeOffset from, int seconds, Func<int, Snapshot>? make = null)
    {
        for (int i = 0; i < seconds; i++)
        {
            var s = make?.Invoke(i) ?? Snap();
            s.Time = from.AddSeconds(i);
            store.Observe(s, 1);
        }
        return from.AddSeconds(seconds);
    }

    private static Series One(MetricStore store, string id, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        var set = store.Query([id], from, to, MetricStore.MaxQueryPoints);
        Assert.Empty(set.Unknown);
        return Assert.Single(set.Series);
    }

    /// <summary>The last 15 minutes second by second: 900 values, the newest last.</summary>
    private static float[] Seconds(MetricStore store, string id) => One(store, id).Values;

    /// <summary>Minute by minute from <paramref name="from"/> (which must be more than 15 minutes back) to the newest sample.</summary>
    private static float[] Minutes(MetricStore store, string id, DateTimeOffset from, DateTimeOffset? to = null)
    {
        // Asked from a day earlier, so the answer is by the minute however short the stretch itself is.
        var set = store.Query([id], from.AddDays(-1), to, MetricStore.MaxQueryPoints);
        Assert.Empty(set.Unknown);
        Assert.Equal(60, set.StepSeconds);
        return Assert.Single(set.Series).Values[(int)(from - set.Start).TotalMinutes..];
    }

    // --- seconds ---

    [Fact]
    public void Each_second_is_a_point_and_what_came_before_the_first_is_a_gap()
    {
        var store = New();
        Run(store, Noon, 60, i => Snap(cpu: i));

        var set = store.Query(["cpu.total"], null, null, MetricStore.MaxQueryPoints);
        var series = Assert.Single(set.Series);
        Assert.Equal(1, set.StepSeconds);
        Assert.Equal(Noon.AddSeconds(59 - 899), set.Start);
        Assert.Equal(900, series.Values.Length);
        Assert.Equal(59, series.Values[899]);
        Assert.Equal(0, series.Values[840]);
        Assert.All(series.Values[..840], v => Assert.True(float.IsNaN(v)));
        Assert.Equal("cpu.total", series.Id);
        Assert.Equal("%", series.Unit);
        Assert.Equal(0, series.Min);
        Assert.Equal(59, series.Max);
        Assert.Equal(29.5, series.Mean);
    }

    [Fact]
    public void Seconds_roll_over_after_15_minutes_and_minutes_take_over()
    {
        var store = New();
        var end = Run(store, Noon, 20 * 60, i => Snap(cpu: i / 60)); // each minute's CPU is the minute's number

        var seconds = Seconds(store, "cpu.total");
        Assert.All(seconds, v => Assert.True(float.IsFinite(v)));
        Assert.Equal(5, seconds[0]);    // 15 minutes back: the first five minutes are no longer there second by second
        Assert.Equal(19, seconds[899]);

        var set = store.Query(["cpu.total"], Noon, end, MetricStore.MaxQueryPoints);
        Assert.Equal(60, set.StepSeconds);
        Assert.Equal(Noon, set.Start);
        var minutes = set.Series[0].Values;
        Assert.Equal(20, minutes.Length);
        for (int m = 0; m < 20; m++) Assert.Equal(m, minutes[m]); // the twentieth is still being watched, and is there
    }

    [Fact]
    public void A_stretch_is_answered_by_the_second_only_when_all_of_it_is_within_15_minutes()
    {
        var store = New();
        var end = Run(store, Noon, 20 * 60);

        Assert.Equal(1, store.Query(["cpu.total"], end.AddMinutes(-10), null, 2000).StepSeconds);
        Assert.Equal(1, store.Query(["cpu.total"], end.AddSeconds(-900), null, 2000).StepSeconds);
        // A second or two of slack: the asker's clock and the newest sample are never quite the same.
        Assert.Equal(1, store.Query(["cpu.total"], end.AddSeconds(-902), null, 2000).StepSeconds);
        Assert.Equal(60, store.Query(["cpu.total"], end.AddSeconds(-905), null, 2000).StepSeconds);

        // Ten minutes from long ago are ten minutes, not six hundred seconds of nothing.
        var old = store.Query(["cpu.total"], Noon.AddMinutes(2), Noon.AddMinutes(4), 2000);
        Assert.Equal(60, old.StepSeconds);
        Assert.Equal(Noon.AddMinutes(2), old.Start);
        Assert.Equal([20f, 20f, 20f], old.Series[0].Values);
    }

    [Fact]
    public void A_timer_that_runs_a_little_slow_leaves_no_holes()
    {
        var store = New();
        for (int i = 0; i < 300; i++)
        {
            var s = Snap(cpu: 30);
            s.Time = Noon.AddSeconds(i * 1.02);
            store.Observe(s, 1.02);
        }
        // One sample took 2.6 s (a slow sensor). It covers the seconds it took.
        var late = Snap(cpu: 30);
        late.Time = Noon.AddSeconds(299 * 1.02 + 2.6);
        store.Observe(late, 2.6);

        Assert.All(Seconds(store, "cpu.total")[^300..], v => Assert.Equal(30, v));
    }

    [Fact]
    public void Seconds_no_sample_covers_are_gaps()
    {
        var store = New();
        Run(store, Noon, 10, _ => Snap(cpu: 30));
        // The next sample says it covers one second, but arrives thirty later.
        Run(store, Noon.AddSeconds(40), 10, _ => Snap(cpu: 30));

        var seconds = Seconds(store, "cpu.total");
        Assert.All(seconds[^10..], v => Assert.Equal(30, v));
        Assert.All(seconds[^40..^10], v => Assert.True(float.IsNaN(v)));
        Assert.All(seconds[^50..^40], v => Assert.Equal(30, v));
    }

    // --- minutes ---

    [Fact]
    public void A_minutes_mean_weighs_each_sample_by_the_time_it_covers()
    {
        var store = New();
        var a = Snap(cpu: 10);
        a.Time = Noon;
        store.Observe(a, 1);
        var b = Snap(cpu: 40);
        b.Time = Noon.AddSeconds(3);
        store.Observe(b, 3);

        // (10 x 1 + 40 x 3) / 4, while the minute is still open and after it has closed.
        Assert.Equal(32.5f, Minutes(store, "cpu.total", Noon.AddHours(-1))[^1]);
        Run(store, Noon.AddMinutes(1), 1, _ => Snap(cpu: 99));
        var minutes = Minutes(store, "cpu.total", Noon.AddHours(-1));
        Assert.Equal(32.5f, minutes[^2]);
        Assert.Equal(99f, minutes[^1]);
        Assert.All(minutes[..^2], v => Assert.True(float.IsNaN(v)));
    }

    [Fact]
    public void Sleep_is_a_gap_and_the_sample_that_spans_it_is_not_poured_into_a_minute()
    {
        var store = New();
        Run(store, Noon, 120, _ => Snap(cpu: 50));

        // Two hours asleep. A sample claiming to cover them would be 7,200 seconds of "100%" in one minute.
        var waking = Snap(cpu: 100);
        waking.Time = Noon.AddHours(2);
        store.Observe(waking, 7200);
        var end = Run(store, Noon.AddHours(2).AddSeconds(1), 59, _ => Snap(cpu: 50));

        var minutes = Minutes(store, "cpu.total", Noon, end);
        Assert.Equal(121, minutes.Length);
        Assert.Equal(50, minutes[0]);
        Assert.Equal(50, minutes[1]);
        Assert.All(minutes[2..120], v => Assert.True(float.IsNaN(v)));
        Assert.Equal(50, minutes[120]);

        var seconds = Seconds(store, "cpu.total");
        Assert.All(seconds[^59..], v => Assert.Equal(50, v));
        Assert.All(seconds[..^59], v => Assert.True(float.IsNaN(v)));

        var whole = One(store, "cpu.total", Noon, end);
        Assert.Equal(50, whole.Min);
        Assert.Equal(50, whole.Max);
        Assert.Equal(50, whole.Mean); // the gap is not counted as zero
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_sample_that_covers_no_time_or_too_much_is_not_recorded(double elapsed)
    {
        var store = New();
        var s = Snap(cpu: 77);
        s.Time = Noon;
        store.Observe(s, elapsed);
        Assert.Equal(["cpu.total"], store.Query(["cpu.total"], null, null, 100).Unknown);
        Assert.Equal(0, store.SeriesCount);
    }

    [Fact]
    public void A_priming_sample_and_a_missing_snapshot_are_not_recorded()
    {
        var store = New();
        var s = Snap(cpu: 77);
        s.Time = Noon;
        s.Priming = true;
        store.Observe(s, 1);
        store.Observe(null!, 1);
        Assert.Equal(0, store.SeriesCount);
    }

    [Fact]
    public void A_reading_that_is_missing_or_not_a_number_is_a_gap_not_a_zero()
    {
        var store = New();
        Run(store, Noon, 30, i =>
        {
            var s = Snap(cpu: i is >= 10 and < 20 ? double.NaN : 40);
            if (i >= 20) s.Gpus[0].TemperatureC = 65;
            return s;
        });

        var cpu = Seconds(store, "cpu.total");
        Assert.All(cpu[^30..^20], v => Assert.Equal(40, v));
        Assert.All(cpu[^20..^10], v => Assert.True(float.IsNaN(v)));
        Assert.All(cpu[^10..], v => Assert.Equal(40, v));

        // The sensor gave nothing for 20 seconds: no series until it did, and gaps before.
        var temperature = Seconds(store, "gpu.0.temp");
        Assert.All(temperature[^10..], v => Assert.Equal(65, v));
        Assert.All(temperature[..^10], v => Assert.True(float.IsNaN(v)));

        // A sensor that never gave anything is not on record at all.
        Assert.Equal(["gpu.0.power"], store.Query(["gpu.0.power"], null, null, 100).Unknown);
        Assert.Equal(40, One(store, "cpu.total", Noon.AddHours(-1)).Mean);
    }

    [Fact]
    public void The_clock_being_set_back_or_far_forward_breaks_nothing()
    {
        var store = New();
        Run(store, Noon, 100, _ => Snap(cpu: 10));
        Run(store, Noon.AddSeconds(-50), 5, _ => Snap(cpu: 20));

        var seconds = Seconds(store, "cpu.total");
        Assert.All(seconds[^5..], v => Assert.Equal(20, v));
        Assert.All(seconds[..^5], v => Assert.True(float.IsNaN(v))); // the old seconds no longer line up, so they are gone

        Run(store, Noon.AddYears(30), 5, _ => Snap(cpu: 30));
        Run(store, new DateTimeOffset(1960, 1, 1, 0, 0, 0, TimeSpan.Zero), 5, _ => Snap(cpu: 40));
        Run(store, Noon, 5, _ => Snap(cpu: 50));
        Assert.Equal(50, Seconds(store, "cpu.total")[^1]);
        Assert.True(store.RecordedBytes <= MetricStore.MaxBytes);
    }

    // --- asking ---

    [Fact]
    public void More_points_than_asked_for_are_averaged_and_a_point_is_a_gap_only_if_all_of_it_was()
    {
        var store = New();
        Run(store, Noon, 900, i => Snap(cpu: i < 9 || i == 13 ? double.NaN : i));

        var set = store.Query(["cpu.total"], null, null, 100);
        var series = set.Series[0];
        Assert.Equal(9, set.StepSeconds);
        Assert.Equal(100, series.Values.Length);
        Assert.True(float.IsNaN(series.Values[0]));                              // seconds 0 to 8: nothing
        Assert.Equal((9 + 10 + 11 + 12 + 14 + 15 + 16 + 17) / 8f, series.Values[1]); // second 13 left out, not counted as 0
        Assert.Equal(895f, series.Values[99]);
        Assert.Equal(9, series.Min);   // of the points themselves, not of the averages
        Assert.Equal(899, series.Max);

        Assert.Equal(7, store.Query(["cpu.total"], null, null, 7).Series[0].Values.Length);
        Assert.Single(store.Query(["cpu.total"], null, null, 1).Series[0].Values);
        Assert.Equal(450, store.Query(["cpu.total"], null, null, 0).Series[0].Values.Length);   // the default, 600, means pairs
        Assert.Equal(450, store.Query(["cpu.total"], null, null, int.MinValue).Series[0].Values.Length);
        Assert.Equal(900, store.Query(["cpu.total"], null, null, int.MaxValue).Series[0].Values.Length);
    }

    [Fact]
    public void A_week_of_minutes_comes_back_in_at_most_the_most_points_allowed()
    {
        var store = New();
        Run(store, Noon, 5);
        var set = store.Query(["cpu.total"], Noon.AddDays(-30), null, int.MaxValue);
        Assert.Equal(60 * 6, set.StepSeconds); // 10,080 minutes in groups of 6
        Assert.Equal(1680, set.Series[0].Values.Length);
        Assert.Equal(20, set.Series[0].Values[^1]);
        Assert.True(set.Start >= Noon.AddDays(-7));
    }

    [Fact]
    public void Every_series_of_one_answer_shares_one_time_axis()
    {
        var store = New();
        Run(store, Noon, 120, i => Snap(cpu: 20, Proc("a.exe", cpu: 5, privateGb: 1)));
        var set = store.Query(["cpu.total", "mem.used", "app:a.exe:cpu", "gpu.0.util"], Noon.AddHours(-2), null, 50);
        Assert.Equal(4, set.Series.Count);
        Assert.All(set.Series, s => Assert.Equal(set.Series[0].Values.Length, s.Values.Length));
    }

    [Fact]
    public void Unknown_ids_are_named_and_no_more_than_eight_are_answered()
    {
        var store = New();
        Run(store, Noon, 5);

        var set = store.Query(["cpu.total", "nonsense", "app:nothere.exe:cpu", "gpu.3.util", "../../x", null!, "mem.used"], null, null, 10);
        Assert.Equal(["cpu.total", "mem.used"], set.Series.Select(s => s.Id));
        Assert.Equal(["nonsense", "app:nothere.exe:cpu", "gpu.3.util", "../../x"], set.Unknown);

        string[] many = [.. Enumerable.Range(0, 12).Select(i => $"cpu.core.{i}")];
        set = store.Query(many, null, null, 10);
        Assert.Equal(many[..8], set.Series.Select(s => s.Id));
        Assert.Equal(many[8..], set.Unknown); // asked for, not answered

        // The id comes back as it was asked, so the answer can be matched to the question.
        Run(store, Noon.AddSeconds(5), 120, _ => Snap(20, Proc("Chrome.exe", cpu: 5, privateGb: 1)));
        var asked = store.Query(["app:CHROME.EXE:cpu"], null, null, 10);
        Assert.Equal("app:CHROME.EXE:cpu", asked.Series[0].Id);
        Assert.Equal("Chrome: CPU", asked.Series[0].Name);
    }

    [Fact]
    public void No_argument_however_wrong_makes_a_query_throw()
    {
        var store = New();
        Run(store, Noon, 30);
        DateTimeOffset?[] times = [null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, Noon, Noon.AddDays(-400), Noon.AddDays(400), Noon.AddSeconds(29), Noon.AddTicks(1)];
        int[] points = [int.MinValue, -1, 0, 1, 2, 2000, 2001, int.MaxValue];
        string[] ids = ["cpu.total", new string('x', 1_000_000), "", "\0", "app:\ud800:cpu", "cpu.total"];

        foreach (var from in times)
            foreach (var to in times)
                foreach (int max in points)
                {
                    var set = store.Query(ids, from, to, max);
                    Assert.InRange(set.StepSeconds, 1, 7 * 24 * 3600);
                    Assert.All(set.Series, s => Assert.InRange(s.Values.Length, 1, MetricStore.MaxQueryPoints));
                    Assert.Equal(2, set.Series.Count);
                    Assert.All(set.Unknown, id => Assert.True(id.Length <= MetricCatalog.MaxIdLength));
                }

        Assert.Empty(store.Query(null, null, null, 0).Series);
        Assert.Empty(store.Query([], null, null, 0).Series);
        var flood = store.Query([.. Enumerable.Repeat("nonsense", 100_000)], null, null, 0);
        Assert.Equal(MetricStore.MaxUnknownListed, flood.Unknown.Count);

        // Backwards, or empty: the 15 minutes up to "to". Those reach past the seconds on record, so by the minute.
        var backwards = store.Query(["cpu.total"], Noon.AddSeconds(20), Noon.AddSeconds(10), 2000);
        Assert.Equal(60, backwards.StepSeconds);
        Assert.Equal(Noon.AddMinutes(-15), backwards.Start);
        Assert.Equal(16, backwards.Series[0].Values.Length);
        Assert.Equal(20, backwards.Series[0].Values[^1]);
        Assert.Equal(900, store.Query(["cpu.total"], Noon.AddSeconds(40), Noon.AddSeconds(35), 2000).Series[0].Values.Length);

        // An empty store answers too.
        var empty = New().Query(["cpu.total"], null, null, 100);
        Assert.Empty(empty.Series);
        Assert.Equal(["cpu.total"], empty.Unknown);
    }

    [Fact]
    public void With_nothing_recorded_in_the_stretch_min_max_and_mean_are_not_numbers()
    {
        var store = New();
        Run(store, Noon, 5);
        var series = One(store, "cpu.total", Noon.AddDays(-3), Noon.AddDays(-2));
        Assert.All(series.Values, v => Assert.True(float.IsNaN(v)));
        Assert.True(double.IsNaN(series.Min) && double.IsNaN(series.Max) && double.IsNaN(series.Mean));
    }

    // --- programs ---

    private static Snapshot Desk(int second, bool game = true)
    {
        var processes = new List<ProcessInfo>
        {
            Proc("chrome.exe", cpu: 3, privateGb: 2, pid: 1), Proc("Chrome.exe", cpu: 2, privateGb: 1, pid: 2),
            Proc("Editor.exe", cpu: 1, privateGb: 0.5, writeMb: 2, pid: 3),
        };
        if (game) processes.Add(Proc("Game.exe", cpu: 10 + second % 2, privateGb: 4, gpu: 60, pid: 4));
        // Twenty that never lead in anything.
        for (int i = 0; i < 20; i++) processes.Add(Proc($"small{i}.exe", cpu: 0.01, privateGb: 0.001, pid: 100 + i));
        return Snap(20, [.. processes]);
    }

    [Fact]
    public void The_programs_that_lead_a_minute_get_a_recording_and_the_rest_do_not()
    {
        var store = New();
        var end = Run(store, Noon, 150, i => Desk(i));

        var tracked = store.TrackedPrograms();
        Assert.Contains("chrome.exe", tracked);
        Assert.Contains("Game.exe", tracked);
        Assert.Contains("Editor.exe", tracked);
        Assert.DoesNotContain(tracked, name => name.StartsWith("small"));
        Assert.Equal(["app:small3.exe:cpu"], store.Query(["app:small3.exe:cpu"], null, null, 10).Unknown);

        // A program is all its processes, whatever the case of the name. Its first minute is on record even
        // though it was only chosen at that minute's end; its seconds begin when it was chosen.
        var minutes = Minutes(store, "app:CHROME.exe:cpu", Noon, end);
        Assert.Equal([5f, 5f, 5f], minutes);
        Assert.Equal([3f * Gb, 3f * Gb, 3f * Gb], Minutes(store, "app:chrome.exe:private", Noon, end));
        Assert.Equal([2f, 2f, 2f], Minutes(store, "app:chrome.exe:processes", Noon, end));
        Assert.Equal(10.5f, Minutes(store, "app:Game.exe:cpu", Noon, end)[0]);

        var seconds = Seconds(store, "app:chrome.exe:cpu");
        Assert.All(seconds[^90..], v => Assert.Equal(5, v));
        Assert.All(seconds[..^90], v => Assert.True(float.IsNaN(v)));
    }

    [Fact]
    public void A_program_that_is_not_running_is_a_gap_in_every_one_of_its_series()
    {
        var store = New();
        Assert.True(store.Pin("Game.exe"));
        var end = Run(store, Noon, 240, i => Desk(i, game: i is < 60 or >= 180));

        foreach (string what in new[] { "cpu", "private", "gpu", "handles", "processes", "write" })
        {
            var seconds = Seconds(store, $"app:Game.exe:{what}");
            Assert.All(seconds[^60..], v => Assert.True(float.IsFinite(v)));
            Assert.All(seconds[^180..^60], v => Assert.True(float.IsNaN(v)));
            Assert.All(seconds[^240..^180], v => Assert.True(float.IsFinite(v)));

            var minutes = Minutes(store, $"app:Game.exe:{what}", Noon, end);
            Assert.True(float.IsFinite(minutes[0]) && float.IsNaN(minutes[1]) && float.IsNaN(minutes[2]) && float.IsFinite(minutes[3]), what);
        }
        Assert.Equal(1, Seconds(store, "app:Game.exe:processes")[^1]);
        Assert.Equal(0, Seconds(store, "app:Game.exe:write")[^1]); // running and writing nothing is a real zero
    }

    [Fact]
    public void A_program_whose_name_cannot_stand_in_an_id_is_never_recorded()
    {
        var store = New();
        Run(store, Noon, 130, _ => Snap(20,
            Proc("C:\\evil\\path.exe", cpu: 90, privateGb: 9), Proc("..", cpu: 80, privateGb: 8), Proc("a:b", cpu: 70, privateGb: 7),
            Proc("", cpu: 60), Proc(null!, cpu: 60), Proc(new string('n', 500), cpu: 50, privateGb: 5), Proc("fine.exe", cpu: 1, privateGb: 1)));
        Assert.Equal(["fine.exe"], store.TrackedPrograms());
        Assert.All(store.Catalog(null).Metrics, m => Assert.True(MetricCatalog.TryParse(m.Id, out _), m.Id));
    }

    [Fact]
    public void When_every_place_is_taken_the_program_notable_longest_ago_goes_and_pinned_ones_stay()
    {
        var store = New();
        Assert.True(store.Pin("keep.exe"));

        // Sixty minutes, one sample each. In minute m only "p<m>.exe" does anything; "keep.exe" never does.
        for (int m = 0; m < 60; m++)
        {
            var s = Snap(20, Proc($"p{m}.exe", cpu: 50, privateGb: 1), Proc("keep.exe"));
            s.Time = Noon.AddMinutes(m);
            store.Observe(s, 1);
            Assert.True(store.TrackedPrograms().Count <= MetricStore.MaxPrograms);
        }
        store.Flush(Noon.AddHours(1));

        var tracked = store.TrackedPrograms();
        Assert.Equal(MetricStore.MaxPrograms, tracked.Count);
        Assert.Contains("keep.exe", tracked);
        string[] newest = [.. Enumerable.Range(60 - (MetricStore.MaxPrograms - 1), MetricStore.MaxPrograms - 1).Select(m => $"p{m}.exe")];
        Assert.Equal(newest.Order(), tracked.Where(n => n != "keep.exe").Order());

        // An evicted program's recording went with it.
        Assert.Equal(["app:p0.exe:cpu"], store.Query(["app:p0.exe:cpu"], Noon, null, 100).Unknown);
        Assert.True(store.SeriesCount <= MetricStore.MaxSeries);
    }

    [Fact]
    public void A_newcomer_does_not_push_out_a_program_that_led_the_same_minute()
    {
        var store = New();
        // 30 programs all busy every minute: only 24 fit, and the six that do not get in must not churn the rest.
        Snapshot Busy() => Snap(20, [.. Enumerable.Range(0, 30).Select(i => Proc($"b{i:00}.exe", cpu: 30 - i, privateGb: 1 + (i * 7 % 30), gpu: i * 11 % 30, writeMb: i * 13 % 30))]);
        Run(store, Noon, 600, _ => Busy());
        var first = store.TrackedPrograms();
        Run(store, Noon.AddSeconds(600), 600, _ => Busy());
        Assert.Equal(first, store.TrackedPrograms());
        Assert.InRange(first.Count, MetricStore.NotablePerMeasure, MetricStore.MaxPrograms);
    }

    [Fact]
    public void Pinning_is_bounded_and_takes_only_a_bare_file_name()
    {
        var store = New();
        Assert.False(store.Pin(null));
        Assert.False(store.Pin(""));
        Assert.False(store.Pin(".."));
        Assert.False(store.Pin("C:\\Windows\\notepad.exe"));
        Assert.False(store.Pin("app:notepad.exe:cpu"));
        Assert.False(store.Pin(new string('a', 200)));

        for (int i = 0; i < MetricStore.MaxPinned; i++) Assert.True(store.Pin($"pin{i}.exe"));
        Assert.True(store.Pin("PIN0.EXE")); // already pinned, under another case
        Assert.False(store.Pin("onemore.exe"));
        Assert.Equal(MetricStore.MaxPinned, store.TrackedPrograms().Count);

        store.Unpin("pin0.exe");
        store.Unpin("never-pinned.exe");
        store.Unpin(null);
        Assert.True(store.Pin("onemore.exe"));
        Assert.True(MetricStore.MaxPinned < MetricStore.MaxPrograms); // or pinned programs could fill every place for good
    }

    [Fact]
    public void A_flood_of_program_names_cannot_grow_the_store()
    {
        var store = New();
        int n = 0;
        Run(store, Noon, 180, _ => Snap(20, [.. Enumerable.Range(0, 300).Select(_ => Proc($"flood{n++}.exe", cpu: 1, privateGb: 1))]));
        Assert.True(store.TrackedPrograms().Count <= MetricStore.MaxPrograms);
        Assert.True(store.SeriesCount <= MetricStore.MaxSeries);
        Assert.True(store.RecordedBytes <= MetricStore.MaxBytes);
    }

    // --- the memory bound ---

    [Fact]
    public void The_stated_memory_bound_is_what_the_constants_add_up_to()
    {
        Assert.Equal(400, MetricStore.MaxSeries);
        Assert.Equal(49_680, 900 * 4 + 16 * 720 * 4);
        Assert.Equal(400L * 49_680 + 46_080, MetricStore.MaxBytes); // 19.9 MB
        Assert.True(MetricStore.MaxBytes < 20_000_000);
        Assert.True(MetricCatalog.MaxSystemMetrics <= MetricStore.MaxSystemSeries, "one PC's system metrics must all fit");
    }

    [Fact]
    public void Eight_days_of_the_largest_pc_with_every_place_taken_stay_inside_the_bound()
    {
        var store = New();
        Snapshot Full(int minute)
        {
            var s = Snap(20, [.. Enumerable.Range(0, MetricStore.MaxPrograms).Select(i => Proc($"prog{i:00}.exe", cpu: (i + minute) % 40, privateGb: 1 + (i + minute) % 37, gpu: (i * 3 + minute) % 31, writeMb: (i * 5 + minute) % 29))]);
            s.Cpu.CorePercent = [.. Enumerable.Repeat(10.0, 200)];
            s.Cpu.DpcPercent = s.Cpu.InterruptPercent = s.Cpu.PerformanceLimitPercent = s.Cpu.QueueLength = s.Cpu.ContextSwitchesPerSec = s.Cpu.TemperatureC = 1;
            s.Memory.PrivateBytes = s.Memory.KernelBytes = s.Memory.PageFileBytes = s.Memory.PageFileUsedBytes = Gb;
            s.Gpus = [.. Enumerable.Range(0, 6).Select(_ => new GpuInfo
            {
                UtilPercent = 1, VramTotalBytes = Gb, VramUsedBytes = 1, TemperatureC = 1, PowerWatts = 1, FanPercent = 1, EncoderPercent = 1, DecoderPercent = 1, CoreClockMhz = 1,
            })];
            // Disks come and go: over the days, more different ones than there is room for.
            s.Disks = [.. Enumerable.Range(0, 12).Select(i => new DiskInfo { Name = $"{i} {(char)('C' + (i + minute / 1440 * 3) % 24)}:", ActivePercent = 1 })];
            s.Network = new NetworkInfo { Adapter = "Ethernet" };
            s.Frames = new FrameInfo { Fps = 60 };
            s.Self = new SelfInfo { CpuPercent = 1, WorkingSetBytes = 1, SampleMilliseconds = 1 };
            return s;
        }

        // One sample a minute is enough to fill every minute of every series.
        int minutes = 8 * 24 * 60;
        for (int m = 0; m < minutes; m++)
        {
            var s = Full(m);
            s.Time = Noon.AddMinutes(m);
            store.Observe(s, 1);
        }
        store.Flush(Noon.AddMinutes(minutes));

        Assert.Equal(MetricStore.MaxPrograms, store.TrackedPrograms().Count);
        Assert.InRange(store.SeriesCount, 380, MetricStore.MaxSeries);
        long bytes = store.RecordedBytes;
        output.WriteLine($"{store.SeriesCount} series, {bytes / 1e6:0.0} MB recorded; the bound is {MetricStore.MaxBytes / 1e6:0.0} MB");
        Assert.True(bytes <= MetricStore.MaxBytes, $"{bytes} bytes");
        Assert.True(bytes > MetricStore.MaxBytes * 3 / 4, "the test should come close to the bound, or it proves little");

        // And the week is really there: the first minute still inside it, and the last.
        var week = One(store, "cpu.total", Noon.AddMinutes(minutes - MetricStore.MinutesKept), null);
        Assert.Equal(20, week.Min);
        Assert.Equal(20, week.Values[0]);
        Assert.Equal(20, week.Values[^1]);
    }

    // --- the newest value ---

    [Fact]
    public void Latest_is_the_newest_samples_value_or_nothing()
    {
        var store = New();
        Assert.Null(store.Latest("cpu.total"));
        Run(store, Noon, 5, i => Snap(cpu: 10 + i));

        Assert.Equal(14, store.Latest("cpu.total"));
        Assert.Equal(16.0 * Gb, store.Latest("mem.used"));
        Assert.Null(store.Latest("gpu.0.temp"));     // no sensor
        Assert.Null(store.Latest("gpu.3.util"));     // no such card
        Assert.Null(store.Latest("nonsense"));
        Assert.Null(store.Latest(null));
        Assert.Null(store.Latest("app:..\\x.exe:cpu"));
        Assert.Null(store.Latest(new string('x', 100_000)));

        // A reading that stops is nothing, not its last value.
        Run(store, Noon.AddSeconds(5), 1, _ => Snap(cpu: double.NaN));
        Assert.Null(store.Latest("cpu.total"));
    }

    [Fact]
    public void Latest_for_a_program_without_a_recording_pins_it_and_answers_from_the_next_sample()
    {
        var store = New();
        Run(store, Noon, 3, i => Desk(i));
        Assert.DoesNotContain("small7.exe", store.TrackedPrograms());

        Assert.Null(store.Latest("app:small7.exe:private"));
        Assert.Contains("small7.exe", store.TrackedPrograms());
        Run(store, Noon.AddSeconds(3), 1, i => Desk(i));
        Assert.Equal((long)(0.001 * Gb), store.Latest("app:small7.exe:private"));
        Assert.Equal(1, store.Latest("app:SMALL7.EXE:processes"));

        // Not running: nothing, though it stays pinned and keeps its place under pressure.
        Assert.Null(store.Latest("app:notrunning.exe:cpu"));
        Run(store, Noon.AddSeconds(4), 1, i => Desk(i));
        Assert.Null(store.Latest("app:notrunning.exe:cpu"));
        for (int m = 1; m < 60; m++)
        {
            var s = Snap(20, Proc($"p{m}.exe", cpu: 50, privateGb: 1));
            s.Time = Noon.AddMinutes(m);
            store.Observe(s, 1);
        }
        Assert.Contains("small7.exe", store.TrackedPrograms());
        Assert.Contains("notrunning.exe", store.TrackedPrograms());

        // The pins it takes are bounded like any other.
        for (int i = 0; i < 50; i++) store.Latest($"app:alert{i}.exe:cpu");
        Assert.Equal(MetricStore.MaxPinned - 2, store.TrackedPrograms().Count(n => n.StartsWith("alert")));
        Assert.True(store.TrackedPrograms().Count <= MetricStore.MaxPrograms);
    }

    // --- the catalog ---

    [Fact]
    public void The_catalog_lists_what_exists_on_this_pc_with_its_newest_value()
    {
        var store = New();
        Snapshot latest = Desk(0);
        Run(store, Noon, 130, i => latest = Desk(i));

        var catalog = store.Catalog(latest);
        Assert.Equal(900, catalog.SecondsKept);
        Assert.Equal(7 * 24 * 60, catalog.MinutesKept);
        var byId = catalog.Metrics.ToDictionary(m => m.Id);
        Assert.Equal(catalog.Metrics.Count, byId.Count);

        Assert.Equal(20, byId["cpu.total"].Latest);
        Assert.Equal(30, byId["gpu.0.util"].Latest);
        Assert.Equal(5, byId["disk.C.busy"].Latest);
        Assert.Equal("cpu.total", catalog.Metrics[0].Id);
        Assert.True(byId.ContainsKey("cpu.core.15"));
        Assert.False(byId.ContainsKey("gpu.0.temp"));   // no such sensor here
        Assert.False(byId.ContainsKey("frames.fps"));   // no frame capture
        Assert.False(byId.ContainsKey("cpu.temp"));

        // Tracked programs, then the rest of the snapshot's list, each with all ten measures.
        Assert.Equal(5, byId["app:chrome.exe:cpu"].Latest);
        Assert.Equal(2, byId["app:chrome.exe:processes"].Latest);
        Assert.Equal("Programs", byId["app:Game.exe:gpu"].Group);
        Assert.True(byId.ContainsKey("app:small0.exe:handles"));
        Assert.Equal(10, catalog.Metrics.Count(m => m.Id.StartsWith("app:small0.exe:")));
        Assert.False(byId.ContainsKey("app:Chrome.exe:cpu")); // one program, one spelling

        Assert.All(catalog.Metrics, m => Assert.True(MetricCatalog.TryParse(m.Id, out _), m.Id));
        Assert.All(catalog.Metrics, m => Assert.True(m.Latest is null || double.IsFinite(m.Latest.Value)));

        // A tracked program that is not running now is listed, with no value.
        var without = store.Catalog(Desk(0, game: false)).Metrics.Single(m => m.Id == "app:Game.exe:cpu");
        Assert.Null(without.Latest);

        // And every tracked program's id is one a query answers.
        var set = store.Query(["app:Game.exe:cpu", "cpu.core.15", "disk.C.busy"], null, null, 10);
        Assert.Empty(set.Unknown);
    }

    [Fact]
    public void The_catalog_is_bounded_whatever_the_snapshot_holds()
    {
        var store = New();
        var huge = Snap(20, [.. Enumerable.Range(0, 3000).Select(i => Proc($"many{i}.exe", cpu: 1, privateGb: 1))]);
        huge.Programs = [.. Enumerable.Range(0, 3000).Select(i => new ProgramUse { Name = $"more{i}.exe" })];
        Run(store, Noon, 130, _ => huge);

        var catalog = store.Catalog(huge);
        int programs = catalog.Metrics.Count(m => m.Group == "Programs") / 10;
        Assert.Equal(MetricStore.MaxCatalogPrograms, programs);
        Assert.True(catalog.Metrics.Count <= MetricStore.MaxSystemSeries + MetricStore.MaxCatalogPrograms * 10);

        // No snapshot at all, and an empty one: still an answer.
        Assert.All(store.Catalog(null).Metrics, m => Assert.Null(m.Latest));
        Assert.NotEmpty(store.Catalog(new Snapshot { Processes = null!, Gpus = null!, Disks = null!, Cpu = null!, Memory = null! }).Metrics);
        Assert.Empty(New().Catalog(null).Metrics);
    }

    // --- the day files ---

    private static DateTimeOffset TenMinutes(MetricStore store)
    {
        var end = Run(store, Noon, 600, i => Snap(cpu: i / 60 * 10, Proc("chrome.exe", cpu: 1 + i / 60, privateGb: 2), Proc("Editor.exe", cpu: 0.5, privateGb: 1, writeMb: 3)));
        store.Flush(end);
        return end;
    }

    private static readonly string[] Kept = ["cpu.total", "mem.used", "gpu.0.util", "disk.C.busy", "cpu.core.7", "app:chrome.exe:cpu", "app:chrome.exe:private", "app:Editor.exe:write", "app:Editor.exe:processes"];

    [Fact]
    public void The_minutes_are_still_there_after_a_restart()
    {
        using var folder = new TempFolder();
        var first = New(folder.Path);
        var end = TenMinutes(first);
        Assert.True(File.Exists(folder.File(Today)));
        long size = new FileInfo(folder.File(Today)).Length;
        output.WriteLine($"ten minutes of {first.SeriesCount} series: {size} bytes on disk");
        Assert.InRange(size, 1000, 40_000);

        var second = New(folder.Path, end);
        Assert.Equal(0, second.DamagedRecords);
        Assert.Equal(first.TrackedPrograms().Order(), second.TrackedPrograms().Order());
        foreach (string id in Kept)
        {
            var before = Minutes(first, id, Noon, end);
            var after = Minutes(second, id, Noon, end)[..10];
            Assert.Equal(before, after);
            Assert.All(after[..10], v => Assert.True(float.IsFinite(v), id));
        }
        Assert.Equal([0f, 10f, 20f, 30f, 40f, 50f, 60f, 70f, 80f, 90f], Minutes(second, "cpu.total", Noon, end)[..10]);

        // Seconds are memory only: after a restart there are none.
        Assert.All(second.Query(["cpu.total"], null, null, 2000).Series[0].Values, v => Assert.True(float.IsNaN(v)));

        // The catalog knows the metrics before the first sample of the new run.
        Assert.Contains(second.Catalog(null).Metrics, m => m.Id == "app:chrome.exe:cpu");
    }

    [Fact]
    public void With_more_programs_on_disk_than_places_a_restart_keeps_the_most_recent()
    {
        using var folder = new TempFolder();
        var first = New(folder.Path);
        // Yesterday and today, a different program leads each minute: 40 in all, "p39.exe" the last.
        for (int m = 0; m < 40; m++)
        {
            var s = Snap(20, Proc($"p{m}.exe", cpu: 50, privateGb: 1));
            s.Time = Noon.AddDays(m < 15 ? -1 : 0).AddMinutes(m);
            first.Observe(s, 1);
        }
        first.Flush(Noon.AddMinutes(40));

        var second = New(folder.Path, Noon.AddMinutes(40));
        string[] newest = [.. Enumerable.Range(40 - MetricStore.MaxPrograms, MetricStore.MaxPrograms).Select(m => $"p{m}.exe")];
        Assert.Equal(newest.Order(), second.TrackedPrograms().Order());
        Assert.Equal(first.TrackedPrograms().Order(), second.TrackedPrograms().Order());
        Assert.Equal(50, Minutes(second, "app:p39.exe:cpu", Noon)[39]);
        Assert.Equal(50, Minutes(second, "app:p16.exe:cpu", Noon)[16]);
        Assert.Equal(["app:p15.exe:cpu", "app:p0.exe:cpu"], second.Query(["app:p15.exe:cpu", "app:p0.exe:cpu"], Noon, null, 10).Unknown);

        // The next program to lead takes the place of the one that led longest ago, as if there had been no restart.
        var next = Snap(20, Proc("new.exe", cpu: 50, privateGb: 1));
        next.Time = Noon.AddMinutes(41);
        second.Observe(next, 1);
        second.Flush(Noon.AddMinutes(42));
        Assert.Contains("new.exe", second.TrackedPrograms());
        Assert.DoesNotContain("p16.exe", second.TrackedPrograms());
        Assert.Contains("p17.exe", second.TrackedPrograms());
    }

    [Fact]
    public void A_store_without_a_folder_writes_nothing()
    {
        using var folder = new TempFolder();
        var previous = Directory.GetCurrentDirectory();
        var store = New();
        TenMinutes(store);
        Assert.Empty(Directory.GetFiles(folder.Path));
        Assert.Empty(Directory.GetFiles(previous, "*.pcm"));
    }

    [Fact]
    public void Two_parts_of_one_minute_either_side_of_a_restart_are_weighed_together()
    {
        using var folder = new TempFolder();
        var first = New(folder.Path);
        Run(first, Noon, 20, _ => Snap(cpu: 10));
        first.Flush(Noon.AddSeconds(20));

        var second = New(folder.Path, Noon.AddSeconds(30));
        Assert.Equal(10, Minutes(second, "cpu.total", Noon.AddHours(-1))[^1]);
        Run(second, Noon.AddSeconds(30), 10, _ => Snap(cpu: 40));
        Assert.Equal(20, Minutes(second, "cpu.total", Noon.AddHours(-1))[^1]); // (10 x 20 + 40 x 10) / 30, with the minute still open
        Run(second, Noon.AddSeconds(40), 10, _ => Snap(cpu: 40));
        second.Flush(Noon.AddSeconds(50));

        var third = New(folder.Path, Noon.AddMinutes(1));
        Assert.Equal(25, Minutes(third, "cpu.total", Noon.AddHours(-1))[^2]); // (10 x 20 + 40 x 20) / 40
    }

    [Fact]
    public void A_file_cut_short_costs_the_minute_that_was_being_written_and_can_still_be_added_to()
    {
        using var folder = new TempFolder();
        var end = TenMinutes(New(folder.Path));
        byte[] whole = File.ReadAllBytes(folder.File(Today));
        File.WriteAllBytes(folder.File(Today), whole[..^5]);

        var second = New(folder.Path, end);
        Assert.Equal(1, second.DamagedRecords);
        var minutes = Minutes(second, "cpu.total", Noon, end);
        Assert.Equal([0f, 10f, 20f, 30f, 40f, 50f, 60f, 70f, 80f], minutes[..9]);
        Assert.True(float.IsNaN(minutes[9]));

        // The next minute goes in after the torn one and is read back.
        Run(second, end, 60, _ => Snap(cpu: 55));
        second.Flush(end.AddMinutes(1));
        var third = New(folder.Path, end.AddMinutes(1));
        Assert.Equal(1, third.DamagedRecords);
        minutes = Minutes(third, "cpu.total", Noon, end.AddMinutes(1));
        Assert.Equal(80, minutes[8]);
        Assert.True(float.IsNaN(minutes[9]));
        Assert.Equal(55, minutes[10]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_damaged_byte_costs_one_minute_and_no_more(int quarter)
    {
        using var folder = new TempFolder();
        var end = TenMinutes(New(folder.Path));
        byte[] bytes = File.ReadAllBytes(folder.File(Today));
        // The names are all at the start of the file (the first quarter is not touched), so any byte further
        // in belongs to one minute's record.
        bytes[bytes.Length / 2 + (quarter - 2) * bytes.Length / 8] ^= 0x40;
        File.WriteAllBytes(folder.File(Today), bytes);

        var store = New(folder.Path, end);
        Assert.Equal(1, store.DamagedRecords);
        var minutes = Minutes(store, "cpu.total", Noon, end)[..10];
        Assert.Equal(1, minutes.Count(float.IsNaN));
        for (int m = 0; m < 10; m++) Assert.True(float.IsNaN(minutes[m]) || minutes[m] == m * 10);
        Assert.False(File.Exists(folder.File(Today + ".damaged"))); // the file is still ours; only a record was lost
    }

    [Fact]
    public void Every_byte_of_a_file_can_be_damaged_or_cut_without_the_store_failing()
    {
        using var folder = new TempFolder();
        string path = folder.File(Today);
        var first = New(folder.Path);
        Run(first, Noon, 180, i => Desk(i));
        first.Flush(Noon.AddMinutes(3));
        byte[] good = File.ReadAllBytes(path);

        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            byte[] bad = (byte[])good.Clone();
            switch (round % 3)
            {
                case 0: bad[random.Next(bad.Length)] ^= (byte)(1 << random.Next(8)); break;
                case 1: bad = bad[..random.Next(bad.Length)]; break;
                default: random.NextBytes(bad.AsSpan(random.Next(bad.Length - 64), 64)); break;
            }
            File.WriteAllBytes(path, bad);
            File.Delete(path + ".damaged");

            var store = New(folder.Path, Noon.AddMinutes(3));
            Assert.True(store.SeriesCount <= MetricStore.MaxSeries);
            Assert.All(store.Catalog(null).Metrics, m => Assert.True(MetricCatalog.TryParse(m.Id, out _)));
            // Whatever survived is a value that was written: this recording only ever held these.
            foreach (var series in store.Query(["cpu.total", "app:chrome.exe:cpu"], Noon, Noon.AddMinutes(3), 100).Series)
                Assert.All(series.Values, v => Assert.True(float.IsNaN(v) || v is 20 or 5, $"round {round}: {v}"));
        }
    }

    [Theory]
    [InlineData("this is not a metric history file, it only has its name")]
    [InlineData("")]
    [InlineData("PCT")]
    public void A_file_that_is_not_ours_is_set_aside_and_a_fresh_one_started(string content)
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File(Today), content);

        var store = New(folder.Path);
        Assert.False(File.Exists(folder.File(Today)));
        Assert.Equal(content, File.ReadAllText(folder.File(Today + ".damaged")));

        var end = TenMinutes(store);
        Assert.Equal(90, Minutes(New(folder.Path, end), "cpu.total", Noon, end)[9]);
    }

    [Fact]
    public void A_file_that_goes_bad_while_the_collector_runs_is_set_aside_at_the_next_minute()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        Run(store, Noon, 60, _ => Snap(cpu: 10));
        File.WriteAllText(folder.File(Today), "overwritten by something else");
        var end = Run(store, Noon.AddMinutes(1), 120, _ => Snap(cpu: 30));
        store.Flush(end);

        Assert.True(File.Exists(folder.File(Today + ".damaged")));
        var minutes = Minutes(New(folder.Path, end), "cpu.total", Noon, end);
        Assert.Equal(30, minutes[1]);
        Assert.Equal(30, minutes[2]);
        Assert.Equal(10, Minutes(store, "cpu.total", Noon, end)[0]); // memory never depended on the file
    }

    private static byte[] FromANewerBuild()
    {
        byte[] bytes = new byte[200];
        new Random(3).NextBytes(bytes);
        "PCTM"u8.CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), 2); // layout 2; this build writes 1
        return bytes;
    }

    private static byte[] FromThisBuild()
    {
        byte[] bytes = new byte[8];
        "PCTM"u8.CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), 1);
        return bytes;
    }

    [Fact]
    public void A_file_from_a_newer_build_is_not_read_not_added_to_and_not_moved()
    {
        using var folder = new TempFolder();
        byte[] newer = FromANewerBuild();
        File.WriteAllBytes(folder.File(Today), newer);

        var store = New(folder.Path);
        Assert.Equal(0, store.DamagedRecords);
        Assert.Equal(0, store.SeriesCount);
        var end = TenMinutes(store);

        Assert.Equal(newer, File.ReadAllBytes(folder.File(Today)));
        Assert.Equal([folder.File(Today)], Directory.GetFiles(folder.Path));
        // The recording carries on in memory.
        Assert.Equal(90, Minutes(store, "cpu.total", Noon, end)[9]);
    }

    [Fact]
    public void Old_days_are_deleted_but_never_a_newer_builds_and_never_a_file_with_another_name()
    {
        using var folder = new TempFolder();
        File.WriteAllBytes(folder.File("2026-11-23.pcm"), FromThisBuild());          // 8 days old
        File.WriteAllBytes(folder.File("2026-11-24.pcm"), FromThisBuild());          // 7 days old: the week still reaches into it
        File.WriteAllBytes(folder.File("2026-11-01.pcm"), FromANewerBuild());
        File.WriteAllText(folder.File("2026-11-02.pcm.damaged"), "junk");
        File.WriteAllText(folder.File("2026-11-30.pcm.damaged"), "junk");
        File.WriteAllText(folder.File("2026-11-03.jsonl"), "another store's");
        File.WriteAllText(folder.File("notes.pcm"), "not a day");
        File.WriteAllText(folder.File("2026-11-04.pcm.bak"), "not ours");

        _ = New(folder.Path);
        string[] left = [.. Directory.GetFiles(folder.Path).Select(Path.GetFileName).Order()!];
        Assert.Equal(["2026-11-01.pcm", "2026-11-03.jsonl", "2026-11-04.pcm.bak", "2026-11-24.pcm", "2026-11-30.pcm.damaged", "notes.pcm"], left);
    }

    [Fact]
    public void Old_days_go_while_the_collector_runs_too_and_what_is_older_than_a_week_is_not_read_back()
    {
        using var folder = new TempFolder();
        var clock = Noon;
        var store = new MetricStore(folder.Path, () => clock, Zone);
        Run(store, Noon, 120);
        store.Flush(Noon.AddMinutes(2));
        Assert.True(File.Exists(folder.File(Today)));

        clock = Noon.AddDays(8);
        Assert.Empty(New(folder.Path, Noon.AddDays(6)).Query(["cpu.total"], Noon, Noon.AddMinutes(2), 10).Unknown);
        Run(store, clock, 120);
        store.Flush(clock.AddMinutes(2));
        Assert.False(File.Exists(folder.File(Today)));
        Assert.True(File.Exists(folder.File("2026-12-09.pcm")));

        var later = New(folder.Path, Noon.AddDays(20));
        Assert.Equal(0, later.SeriesCount);
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void A_day_file_that_has_reached_its_limit_gets_nothing_more()
    {
        using var folder = new TempFolder();
        byte[] full = new byte[(4 << 20) + 1];
        FromThisBuild().CopyTo(full, 0);
        File.WriteAllBytes(folder.File(Today), full);

        var store = New(folder.Path);
        TenMinutes(store);
        Assert.Equal(full.Length, new FileInfo(folder.File(Today)).Length);
        Assert.Equal(10, Minutes(store, "cpu.total", Noon).Count(float.IsFinite));
    }

    [Fact]
    public void A_full_day_at_every_cap_fits_the_days_limit()
    {
        // The arithmetic the file's comment states: 1,440 minutes of 400 values, 6 bytes each, plus the frame.
        const int frame = 7 + 8, minuteFixed = 14;
        long day = 1440L * (frame + minuteFixed + MetricStore.MaxSeries * 6);
        Assert.Equal(3_497_760, day);
        Assert.True(day + 200_000 < 4L << 20); // with room for the names
    }

    // --- cost ---

    [Fact]
    public void Observe_is_cheap_with_300_processes()
    {
        string[] names = [.. Enumerable.Range(0, 120).Select(i => $"program{i:000}.exe")];
        var processes = Enumerable.Range(0, 300).Select(i => new ProcessInfo
        {
            Pid = 1000 + i, Name = names[i % names.Length], CpuPercent = i % 7 * 0.3, PrivateBytes = (50L + i) << 20, WorkingSetBytes = (40L + i) << 20,
            Handles = 200 + i, GpuPercent = i % 11 == 0 ? 3 : 0, WriteBytesPerSec = i % 5 * 1000, ReadBytesPerSec = i % 3 * 1000, VramBytes = i % 11 == 0 ? 100 << 20 : 0,
        }).ToList();
        var snapshot = Scenario.Snap(processes: []);
        snapshot.Processes = [.. processes.Take(30)];
        snapshot.AllProcesses = processes;
        snapshot.Gpus[0].TemperatureC = 60;
        snapshot.Network = new NetworkInfo { Adapter = "Ethernet", ReceiveBytesPerSec = 1 };

        using var folder = new TempFolder();
        var (median, bytes) = Measure(New(folder.Path), snapshot, "with day files");
        Measure(New(), snapshot, "memory only");

        // Loose on purpose: other tests run at the same time. The figures written out are the measurement.
        Assert.True(median < 2000, "an ordinary Observe should take microseconds, not milliseconds");
        Assert.True(bytes < 256, "an ordinary Observe should allocate next to nothing");
    }

    private (double MedianMicros, double BytesPerCall) Measure(MetricStore store, Snapshot snapshot, string what)
    {
        var at = Noon;
        void Step()
        {
            at = at.AddSeconds(1);
            snapshot.Time = at;
            store.Observe(snapshot, 1);
        }

        for (int i = 0; i < 600; i++) Step(); // warm up: code compiled, programs chosen, every list at its size

        var steady = new List<double>();
        var boundary = new List<double>();
        long steadyBytes = 0, boundaryBytes = 0;
        for (int i = 0; i < 3000; i++)
        {
            bool newMinute = at.AddSeconds(1).Minute != at.Minute;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            Step();
            double micros = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (newMinute)
            {
                boundary.Add(micros);
                boundaryBytes += bytes;
            }
            else
            {
                steady.Add(micros);
                steadyBytes += bytes;
            }
        }
        steady.Sort();
        boundary.Sort();

        output.WriteLine($"Observe, 300 processes, {store.SeriesCount} series, {what}:");
        output.WriteLine($"  ordinary second: median {steady[steady.Count / 2]:0.0} us, mean {steady.Average():0.0} us, worst {steady[^1]:0.0} us, {steadyBytes / (double)steady.Count:0.0} bytes allocated a call");
        output.WriteLine($"  first second of a minute (the minute before is closed): median {boundary[boundary.Count / 2]:0.0} us, worst {boundary[^1]:0.0} us, {boundaryBytes / (double)boundary.Count:0} bytes allocated a call");
        return (steady[steady.Count / 2], steadyBytes / (double)steady.Count);
    }

    [Fact]
    public async Task Sampling_and_asking_at_the_same_time_do_not_trip_over_each_other()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        using var stop = new CancellationTokenSource();
        Snapshot latest = Desk(0);

        // A thread of its own: on a busy build server a shared one may not come free until the sampling is over.
        var asking = Task.Factory.StartNew(() =>
        {
            int asked = 0;
            while (!stop.IsCancellationRequested)
            {
                var set = store.Query(["cpu.total", "app:chrome.exe:cpu", "app:Game.exe:private"], asked % 2 == 0 ? null : Noon, null, 300);
                Assert.All(set.Series, s => Assert.All(s.Values, v => Assert.True(float.IsNaN(v) || v >= 0)));
                Assert.All(store.Catalog(latest).Metrics, m => Assert.NotEqual("", m.Id));
                store.Latest("app:chrome.exe:cpu");
                store.Pin("Editor.exe");
                _ = store.RecordedBytes;
                asked++;
            }
            return asked;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        for (int i = 0; i < 3 * 3600; i++)
        {
            var s = Desk(i, game: i % 500 < 400);
            s.Time = Noon.AddSeconds(i);
            store.Observe(s, 1);
            latest = s;
        }
        stop.Cancel();
        Assert.True(await asking > 0);
        store.Flush(Noon.AddHours(3));
        Assert.Equal(0, New(folder.Path, Noon.AddHours(3)).DamagedRecords);
    }

    // --- compare ---

    private static float[] Wave(int n, Func<int, double> f) => [.. Enumerable.Range(0, n).Select(i => (float)f(i))];

    [Fact]
    public void Correlation_is_pearsons_over_the_points_both_series_have()
    {
        float[] a = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        Assert.Equal(1.0, SeriesMath.Correlation(a, Wave(10, i => 3 * i + 7))!.Value, 12);
        Assert.Equal(-1.0, SeriesMath.Correlation(a, Wave(10, i => -2.5 * i))!.Value, 12);

        // Worked by hand: x = 1..10, y below. Sum of xy = 327, of y = 49, of y squared = 289, so
        // Sxy = 327 - 10 x 5.5 x 4.9 = 57.5, Sxx = 82.5, Syy = 289 - 240.1 = 48.9, and r = 57.5 / sqrt(82.5 x 48.9).
        float[] y = [2, 1, 4, 3, 6, 5, 6, 8, 7, 7];
        Assert.Equal(57.5 / Math.Sqrt(82.5 * 48.9), SeriesMath.Correlation(a, y)!.Value, 9);
        Assert.Equal(SeriesMath.Correlation(a, y), SeriesMath.Correlation(y, a));

        // Gaps are left out, not counted as zero: the same ten pairs with gaps spread between them.
        float[] gappedA = [1, float.NaN, 2, 3, 4, 5, 99, 6, 7, 8, 9, 10, float.NaN];
        float[] gappedY = [2, 50, 1, 4, 3, 6, float.NaN, 5, 6, 8, 7, 7, float.NaN];
        Assert.Equal(SeriesMath.Correlation(a, y)!.Value, SeriesMath.Correlation(gappedA, gappedY)!.Value, 12);

        // Bytes in the billions do not lose the answer.
        Assert.Equal(1.0, SeriesMath.Correlation(Wave(100, i => 16e9 + i * 4096), Wave(100, i => 8e9 + i * 8192))!.Value, 6);
    }

    [Fact]
    public void Correlation_is_withheld_when_there_is_too_little_to_go_on()
    {
        float[] nine = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        Assert.Null(SeriesMath.Correlation(nine, nine));                                        // fewer than ten points
        Assert.Null(SeriesMath.Correlation([], []));
        Assert.Null(SeriesMath.Correlation(Wave(50, i => i), Wave(50, _ => 5)));                // a flat line
        Assert.Null(SeriesMath.Correlation(Wave(50, i => i), Wave(50, _ => double.NaN)));
        Assert.Null(SeriesMath.Correlation(Wave(50, i => i < 25 ? i : double.NaN), Wave(50, i => i < 25 ? double.NaN : i))); // never both at once
        Assert.NotNull(SeriesMath.Correlation(Wave(50, i => i), Wave(10, i => i * i)));         // different lengths: the common part
        Assert.Null(SeriesMath.Correlation(Wave(50, i => i % 2 == 0 ? float.PositiveInfinity : i), Wave(50, i => i % 2 == 1 ? float.NegativeInfinity : i)));
    }

    [Fact]
    public void The_lag_search_finds_a_shift_that_is_really_there()
    {
        // Irregular bursts, so only the right shift lines them up.
        var random = new Random(11);
        double[] noise = [.. Enumerable.Range(0, 400).Select(_ => random.NextDouble() < 0.1 ? 50 + 50 * random.NextDouble() : random.NextDouble())];
        var first = Wave(300, i => noise[i + 20]);
        var follows = Wave(300, i => noise[i + 20 - 7]); // the same, seven points later

        var lag = SeriesMath.BestLag(first, follows)!.Value;
        Assert.Equal(7, lag.Lag);
        Assert.True(lag.Correlation > 0.99);
        Assert.True(Math.Abs(lag.AtZero) < 0.3);

        Assert.Equal(-7, SeriesMath.BestLag(follows, first)!.Value.Lag);        // the other way round
        Assert.Equal(0, SeriesMath.BestLag(first, follows, maxLag: 3)!.Value.Lag); // out of reach: no lead claimed
        Assert.Equal(7, SeriesMath.BestLag(first, follows, maxLag: 100_000)!.Value.Lag); // the reach is capped, not trusted

        // Opposite movement, shifted: found by its strength, reported with its sign.
        var mirror = Wave(300, i => -noise[i + 20 - 4]);
        var opposite = SeriesMath.BestLag(first, mirror)!.Value;
        Assert.Equal(4, opposite.Lag);
        Assert.True(opposite.Correlation < -0.99);
    }

    [Fact]
    public void The_lag_search_claims_no_lead_it_cannot_support()
    {
        var random = new Random(5);
        var a = Wave(300, _ => random.NextDouble());
        var b = Wave(300, _ => random.NextDouble());

        // Unrelated noise: the best of 121 tries is still weak, so no shift is reported.
        var unrelated = SeriesMath.BestLag(a, b)!.Value;
        Assert.Equal(0, unrelated.Lag);
        Assert.Equal(unrelated.AtZero, unrelated.Correlation);

        // Moving together already: no shift does better.
        Assert.Equal(new LagResult(0, 1, 1), SeriesMath.BestLag(a, a)!.Value);

        // Two things that both simply rose: every shift fits, and that is not a lead.
        Assert.Equal(0, SeriesMath.BestLag(Wave(300, i => i), Wave(300, i => 2.0 * i + 5))!.Value.Lag);

        // Nothing to compare at all.
        Assert.Null(SeriesMath.BestLag(a, Wave(300, _ => 1)));
        Assert.Null(SeriesMath.BestLag([], []));
        Assert.Equal(0, SeriesMath.BestLag(a, a, maxLag: -5)!.Value.Lag);
    }

    [Fact]
    public void Two_recorded_series_can_be_compared_straight_from_a_query()
    {
        var store = New();
        Run(store, Noon, 600, i =>
        {
            var s = Snap(cpu: 20 + 10 * Math.Sin(i / 20.0));
            s.Gpus[0].UtilPercent = 50 - 10 * Math.Sin(i / 20.0);
            return s;
        });
        var set = store.Query(["cpu.total", "gpu.0.util"], null, null, 2000);
        double r = SeriesMath.Correlation(set.Series[0].Values, set.Series[1].Values)!.Value; // 300 of the 900 seconds are gaps
        Assert.Equal(-1.0, r, 5);
    }
}
