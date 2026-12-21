using System.Text.Json;
using PcTuner.Core;

namespace PcTuner.Tests;

public class RobustnessTests
{
    private sealed class Counting(Action<Snapshot> fill) : ISampler
    {
        public int Calls;

        public void Sample(Snapshot snapshot, double elapsedSeconds)
        {
            Calls++;
            fill(snapshot);
        }

        public void Dispose() { }
    }

    [Fact]
    public void One_failing_sampler_does_not_cost_the_other_readings()
    {
        var broken = new Counting(_ => throw new InvalidOperationException("driver went away"));
        var working = new Counting(s => s.Cpu.TotalPercent = 42);
        using var collector = new SnapshotCollector([broken, working]);

        Assert.Equal(42, collector.Collect().Cpu.TotalPercent);
    }

    [Fact]
    public void A_sampler_that_keeps_failing_is_switched_off_and_one_that_recovers_is_not()
    {
        int attempt = 0;
        var broken = new Counting(_ => throw new InvalidOperationException());
        var flaky = new Counting(_ => { if (++attempt is 2 or 3) throw new InvalidOperationException(); });
        using var collector = new SnapshotCollector([broken, flaky]);

        for (int i = 0; i < 12; i++) collector.Collect();

        Assert.Equal(5, broken.Calls);  // tried five times, then left alone
        Assert.Equal(12, flaky.Calls); // two failures in a row is not five; it kept running
    }

    [Fact]
    public void A_sample_after_sleep_restarts_the_rates_instead_of_averaging_over_the_gap()
    {
        // The clock keeps counting while the PC sleeps, so the first sample after an hour's sleep arrives
        // with an hour of "elapsed". It must be treated like the very first sample.
        double[] times = [0, 1, 2, 3602, 3603, 3604];
        int at = 0;
        var elapsed = new List<double>();
        var sampler = new Recording(elapsed);
        using var collector = new SnapshotCollector([sampler], seconds: () => times[Math.Min(at, times.Length - 1)]);

        var priming = new List<bool>();
        for (; at < times.Length; at++) priming.Add(collector.Collect().Priming);

        Assert.Equal([0, 1, 1, 0, 1, 1], elapsed);
        Assert.Equal([true, false, false, true, false, false], priming);
    }

    [Fact]
    public void A_slow_sample_is_not_mistaken_for_sleep()
    {
        double[] times = [0, 1, 9, 10];
        int at = 0;
        var elapsed = new List<double>();
        using var collector = new SnapshotCollector([new Recording(elapsed)], seconds: () => times[Math.Min(at, times.Length - 1)]);

        for (; at < times.Length; at++) collector.Collect();

        Assert.Equal([0, 1, 8, 1], elapsed);
    }

    [Fact]
    public void The_primary_app_is_remembered_across_a_sleep()
    {
        double[] times = [0, 1, 2, 3, 4, 3604, 3605];
        int at = 0;
        var game = new Counting(s =>
        {
            s.Gpus.Add(new GpuInfo { UtilPercent = 60, VramTotalBytes = 8L << 30, VramUsedBytes = 4L << 30 });
            s.Processes.Add(Scenario.Game());
        });
        var analyzer = new PcTuner.Core.Analysis.Analyzer(new PcTuner.Core.Analysis.RuleSettings(), new FakeProbe { ForegroundPid = Scenario.GamePid });
        using var collector = new SnapshotCollector([game], analyzer, () => times[Math.Min(at, times.Length - 1)]);

        var primary = new List<int>();
        for (; at < times.Length; at++) { collector.Collect(); primary.Add(collector.PrimaryPid); }

        Assert.Equal(Scenario.GamePid, primary[4]);  // detected before the sleep
        Assert.Equal(Scenario.GamePid, primary[5]);  // the first sample after it was not analysed, and did not forget
        Assert.Equal(Scenario.GamePid, primary[6]);
    }

    private sealed class Recording(List<double> elapsed) : ISampler
    {
        public void Sample(Snapshot snapshot, double elapsedSeconds) => elapsed.Add(elapsedSeconds);
        public void Dispose() { }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{\"time\":\"2026-01-01T00:00:00Z\",\"cpu\":{\"totalPerc")] // a write cut off mid-line
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"cpu\":\"wrong type\"}")]
    public void A_line_that_is_not_a_snapshot_is_skipped_not_thrown(string line)
    {
        Assert.Null(SnapshotJson.Parse(line));
    }

    [Fact]
    public void A_snapshot_from_a_newer_or_older_collector_still_reads()
    {
        // Unknown fields are ignored and missing ones take their defaults, so mixed builds degrade gently.
        var snapshot = SnapshotJson.Parse("{\"cpu\":{\"totalPercent\":12.5,\"fieldFromTheFuture\":true},\"somethingNew\":[1]}");

        Assert.NotNull(snapshot);
        Assert.Equal(12.5, snapshot.Cpu.TotalPercent);
        Assert.Empty(snapshot.Findings);
        Assert.Empty(snapshot.Processes);
    }

    [Fact]
    public void A_snapshot_survives_the_trip_through_the_pipe_format()
    {
        var original = Scenario.Snap(cpu: 55, processes: [Scenario.Background(7, "App.exe", writeMb: 2, handles: 321)]);
        original.Findings.Add(new Finding { Id = "x", Severity = Severity.Critical, Title = "t" });

        var copy = SnapshotJson.Parse(JsonSerializer.Serialize(original, SnapshotJson.Options))!;

        Assert.Equal(55, copy.Cpu.TotalPercent);
        Assert.Equal(321, copy.Processes[0].Handles);
        Assert.Equal(2 * (1 << 20), copy.Processes[0].WriteBytesPerSec);
        Assert.Equal(Severity.Critical, copy.Findings[0].Severity);
        Assert.Equal(0, copy.Processes[0].CreateTime); // collector-side identity, deliberately not sent
    }
}
