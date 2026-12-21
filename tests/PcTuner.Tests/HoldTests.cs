using System.IO;
using PcTuner.Core;
using PcTuner.Core.Hold;
using Xunit;

namespace PcTuner.Tests;

public class HoldTests
{
    /// <summary>A pretend machine: processes that count their suspends and can refuse.</summary>
    private sealed class FakeControl : IProcessControl
    {
        public sealed class Proc
        {
            public int Pid; public string Name = ""; public long Created; public int Session = 1; public long WorkingSet = 100 << 20;
            public int Suspended; public bool Deny, FailSuspend, FailResume, Trimmed; public int Opens, Resumes; public string? TrueName; public bool Exited;
        }

        public readonly List<Proc> All = [];
        public Action<FakeControl>? OnFind;
        public int OwnPid => 1;
        public int OwnSession => 1;

        public Proc Add(int pid, string name, long created = 1000, int session = 1)
        {
            var p = new Proc { Pid = pid, Name = name, Created = created + pid, Session = session };
            All.Add(p);
            return p;
        }

        public IReadOnlyList<int> Find(string fileName)
        {
            var found = All.Where(p => string.Equals(p.Name, fileName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid).ToList();
            OnFind?.Invoke(this);
            return found;
        }

        public readonly Dictionary<int, string> Renamed = [];
        public string? NameOf(int pid) => Renamed.TryGetValue(pid, out string? now) ? now : All.Find(p => p.Pid == pid)?.Name;
        public bool Exists(int pid) => All.Exists(p => p.Pid == pid);

        public IHeldProcess? Open(int pid)
        {
            var p = All.Find(x => x.Pid == pid);
            if (p is null || p.Deny) return null;
            p.Opens++;
            return new Handle(p);
        }

        private sealed class Handle(Proc p) : IHeldProcess
        {
            public int Pid => p.Pid;
            public long CreateTime => p.Created;
            public int SessionId => p.Session;
            public long WorkingSetBytes => p.WorkingSet;
            public string ImageName => p.TrueName ?? p.Name;
            public bool HasExited => p.Exited;
            public bool Suspend() { if (p.FailSuspend) return false; p.Suspended++; return true; }
            public bool Resume() { if (p.FailResume) return false; p.Resumes++; if (p.Suspended > 0) p.Suspended--; return true; }
            public bool Trim() { p.Trimmed = true; if (p.Suspended > 0) p.WorkingSet = 4 << 20; return true; }
            public void Dispose() { }
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private static string Scratch() => Path.Combine(Path.GetTempPath(), "pctuner-hold-" + Guid.NewGuid().ToString("N"), "holds.json");

    [Fact]
    public void Holding_stops_every_process_and_hands_back_memory()
    {
        var pc = new FakeControl();
        for (int i = 0; i < 5; i++) pc.Add(100 + i, "chrome.exe");
        pc.Add(200, "notepad.exe");
        var engine = new HoldEngine(pc, null);

        var record = engine.Start("chrome.exe", 0, null, Now, out string refusal);

        Assert.NotNull(record);
        Assert.Equal("", refusal);
        Assert.Equal(5, record!.Processes);
        Assert.Equal(500L << 20, record.WorkingSetBeforeBytes);
        Assert.Equal(20L << 20, record.WorkingSetNowBytes);
        Assert.All(pc.All.Where(p => p.Name == "chrome.exe"), p => { Assert.Equal(1, p.Suspended); Assert.True(p.Trimmed); });
        Assert.Equal(0, pc.All.Single(p => p.Name == "notepad.exe").Suspended);
        Assert.True(engine.AnyHeld);
        Assert.Contains("CHROME.EXE", engine.HeldPrograms);
    }

    [Fact]
    public void Releasing_resumes_each_exactly_once()
    {
        var pc = new FakeControl();
        for (int i = 0; i < 3; i++) pc.Add(100 + i, "app.exe");
        var engine = new HoldEngine(pc, null);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;

        Assert.Equal(1, engine.Release(record.Id, Now));

        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
        Assert.False(engine.AnyHeld);
        Assert.Equal(HoldState.Released, engine.Report().Recent[0].State);
        Assert.Equal(0, engine.Release(record.Id, Now));
    }

    [Fact]
    public void One_refused_process_means_nothing_is_stopped()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        pc.Add(101, "app.exe").Deny = true;
        var engine = new HoldEngine(pc, null);

        Assert.Null(engine.Start("app.exe", 0, null, Now, out string refusal));
        Assert.Contains("will not let", refusal);
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void A_suspend_that_fails_part_way_lets_the_rest_go_again()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        pc.Add(101, "app.exe");
        pc.Add(102, "app.exe").FailSuspend = true;
        var engine = new HoldEngine(pc, null);

        Assert.Null(engine.Start("app.exe", 0, null, Now, out string refusal));
        Assert.Contains("let go again", refusal);
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void A_process_started_during_the_hold_is_caught_too()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        int finds = 0;
        // The first Find is the check; the program spawns a child while the hold is in progress.
        pc.OnFind = c => { if (++finds == 2) c.Add(150, "app.exe"); };
        var engine = new HoldEngine(pc, null);

        var record = engine.Start("app.exe", 0, null, Now, out _);

        Assert.Equal(2, record!.Processes);
        Assert.All(pc.All, p => Assert.Equal(1, p.Suspended));
    }

    [Theory]
    [InlineData("explorer.exe")]
    [InlineData("csrss.exe")]
    [InlineData("dwm.exe")]
    [InlineData("svchost.exe")]
    [InlineData("MsMpEng.exe")]
    [InlineData("PcTuner.Service.exe")]
    [InlineData("vgc.exe")]
    [InlineData("EasyAntiCheat_EOS.exe")]
    [InlineData("..\\evil.exe")]
    [InlineData("C:\\Windows\\notepad.exe")]
    [InlineData("")]
    [InlineData("a*.exe")]
    public void What_must_never_be_held_is_refused(string program)
    {
        var pc = new FakeControl();
        pc.Add(100, program);
        var engine = new HoldEngine(pc, null);

        Assert.False(engine.Check(program, null).Allowed);
        Assert.Null(engine.Start(program, 0, null, Now, out string refusal));
        Assert.NotEqual("", refusal);
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
    }

    [Fact]
    public void The_app_the_pc_is_busy_with_is_refused()
    {
        var pc = new FakeControl();
        pc.Add(100, "game.exe");
        var engine = new HoldEngine(pc, null);
        var snapshot = new Snapshot { Workload = new WorkloadInfo { PrimaryPid = 100, PrimaryName = "game.exe" } };

        Assert.Null(engine.Start("game.exe", 0, snapshot, Now, out string refusal));
        Assert.Contains("never held", refusal);
    }

    [Fact]
    public void A_program_in_another_session_is_refused()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        pc.Add(101, "app.exe", session: 0);
        var engine = new HoldEngine(pc, null);

        Assert.Null(engine.Start("app.exe", 0, null, Now, out _));
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    [InlineData(1e9)]
    public void A_bad_time_limit_is_refused(double minutes)
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        Assert.Null(new HoldEngine(pc, null).Start("app.exe", minutes, null, Now, out _));
        Assert.Equal(0, pc.All[0].Suspended);
    }

    [Fact]
    public void Time_up_releases_by_itself()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        engine.Start("app.exe", 10, null, Now, out _);

        engine.Tick(Now.AddMinutes(9));
        Assert.True(engine.AnyHeld);
        engine.Tick(Now.AddMinutes(10));
        Assert.False(engine.AnyHeld);
        Assert.Equal(0, pc.All[0].Suspended);
    }

    [Fact]
    public void Bringing_it_to_the_front_releases_it()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        pc.Add(101, "app.exe");
        var engine = new HoldEngine(pc, null);
        engine.Start("app.exe", 0, null, Now, out _);

        engine.Tick(Now.AddSeconds(5), foregroundPid: 999);
        Assert.True(engine.AnyHeld);
        engine.Tick(Now.AddSeconds(6), foregroundPid: 101);
        Assert.False(engine.AnyHeld);
        Assert.Contains("front", engine.Report().Recent[0].Note);
    }

    [Fact]
    public void A_program_that_ends_on_hold_is_dropped()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        engine.Start("app.exe", 0, null, Now, out _);
        pc.All.Clear();

        engine.Tick(Now.AddSeconds(1));
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void A_restart_releases_what_the_last_run_held()
    {
        string path = Scratch();
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        pc.Add(101, "app.exe");
        new HoldEngine(pc, path).Start("app.exe", 0, null, Now, out _);
        Assert.All(pc.All, p => Assert.Equal(1, p.Suspended));

        // The collector was killed. A new one starts.
        var next = new HoldEngine(pc, path);
        Assert.Equal(1, next.Recover(Now.AddMinutes(1)));

        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
        Assert.False(next.AnyHeld);
        Assert.Contains("started again", next.Report().Recent[0].Note);
        // And it is not released twice.
        Assert.Equal(0, new HoldEngine(pc, path).Recover(Now.AddMinutes(2)));
    }

    [Fact]
    public void Recovery_never_touches_a_process_that_only_inherited_the_id()
    {
        string path = Scratch();
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        new HoldEngine(pc, path).Start("app.exe", 0, null, Now, out _);

        // The held program is gone and Windows gave its id to something else, which someone else has suspended.
        pc.All.Clear();
        var stranger = pc.Add(100, "other.exe", created: 5000);
        stranger.Suspended = 1;
        var sameNameNewer = pc.Add(100, "app.exe", created: 9000);
        pc.All.Remove(sameNameNewer);

        new HoldEngine(pc, path).Recover(Now);
        Assert.Equal(1, stranger.Suspended);
    }

    [Fact]
    public void A_journal_entry_whose_start_time_is_wrong_resumes_nothing()
    {
        string path = Scratch();
        var pc = new FakeControl();
        var held = pc.Add(100, "app.exe");
        new HoldEngine(pc, path).Start("app.exe", 0, null, Now, out _);
        // The id has passed to another process since: same number, different start time.
        held.Created++;

        new HoldEngine(pc, path).Recover(Now);
        Assert.Equal(1, held.Suspended);
    }

    [Fact]
    public void A_release_that_does_not_take_is_kept_and_tried_again()
    {
        string path = Scratch();
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var b = pc.Add(101, "app.exe");
        var engine = new HoldEngine(pc, path);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;
        b.FailResume = true;

        Assert.Equal(0, engine.Release(record.Id, Now));
        Assert.Equal(0, a.Suspended);
        Assert.Equal(1, b.Suspended);
        Assert.True(engine.AnyHeld);
        Assert.Contains("keeps trying", engine.Report().Held[0].Note);

        // A collector that starts while it is still stuck keeps it on the list too.
        var next = new HoldEngine(pc, path);
        next.Recover(Now);
        Assert.True(next.AnyHeld);

        b.FailResume = false;
        next.Tick(Now.AddSeconds(1));
        Assert.Equal(0, b.Suspended);
        Assert.Equal(0, a.Suspended);
        Assert.False(next.AnyHeld);
    }

    [Fact]
    public void A_process_that_cannot_be_opened_at_release_is_not_forgotten()
    {
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;
        a.Deny = true;

        Assert.Equal(0, engine.Release(record.Id, Now));
        Assert.True(engine.AnyHeld);
        a.Deny = false;
        engine.Tick(Now.AddSeconds(1));
        Assert.Equal(0, a.Suspended);
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void An_id_that_now_belongs_to_another_program_is_not_stopped()
    {
        var pc = new FakeControl();
        var real = pc.Add(100, "app.exe");
        var other = pc.Add(101, "app.exe");
        // The check sees two parts of app.exe. Between the list being taken for the hold and the id being
        // opened, 101 passes to another program: the list still says app.exe, the handle says bank.exe.
        int finds = 0;
        pc.OnFind = _ => { if (++finds == 2) { other.TrueName = "bank.exe"; pc.Renamed[101] = "bank.exe"; } };
        var engine = new HoldEngine(pc, null);

        var record = engine.Start("app.exe", 0, null, Now, out _);

        Assert.NotNull(record);
        Assert.Equal(1, real.Suspended);
        Assert.Equal(0, other.Suspended);
        Assert.Equal(1, record!.Processes);
    }

    [Fact]
    public void Nothing_is_resumed_more_often_than_it_was_stopped()
    {
        string path = Scratch();
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var b = pc.Add(101, "app.exe");
        var engine = new HoldEngine(pc, path);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;
        b.FailResume = true;
        engine.Release(record.Id, Now);
        engine.Release(record.Id, Now);
        engine.Tick(Now.AddSeconds(1));
        b.FailResume = false;
        engine.Tick(Now.AddSeconds(2));
        engine.Tick(Now.AddSeconds(3));
        // The next collector finds nothing left to do.
        new HoldEngine(pc, path).Recover(Now);

        Assert.Equal(1, a.Resumes);
        Assert.Equal(1, b.Resumes);
    }

    [Fact]
    public void A_part_that_opens_but_will_not_resume_is_never_given_up_on()
    {
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;
        a.FailResume = true;
        // A burst of release commands does not use up its minute.
        for (int i = 0; i < 200; i++) engine.Release(record.Id, Now);
        for (int i = 0; i < HoldEngine.MaxReleaseTries + 5; i++) engine.Tick(Now.AddSeconds(i));
        Assert.True(engine.AnyHeld);

        // An id that can no longer be opened at all is written off after the minute.
        a.Deny = true;
        engine.Tick(Now.AddSeconds(100));
        Assert.False(engine.AnyHeld);
        Assert.Contains("could not confirm", engine.Report().Recent[0].Note);
    }

    [Fact]
    public void A_part_that_has_ended_needs_no_release()
    {
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        var record = engine.Start("app.exe", 0, null, Now, out _)!;
        a.FailResume = true;
        a.Exited = true;

        Assert.Equal(1, engine.Release(record.Id, Now));
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void A_stored_hold_with_no_id_cannot_release_the_others()
    {
        string path = Scratch();
        var pc = new FakeControl();
        var stuck = pc.Add(100, "app.exe");
        var first = new HoldEngine(pc, path);
        first.Start("app.exe", 0, null, Now, out _);
        var file = new PcTuner.Core.Store.SafeFile<HoldEngine.Journal>(path, HoldEngine.Schema, maxBytes: 1 << 20);
        var journal = file.Load()!;
        journal.Held[0].Record.Id = "";
        file.Save(journal, Now);
        stuck.FailResume = true;

        var engine = new HoldEngine(pc, path);
        engine.Recover(Now);
        var other = pc.Add(200, "other.exe");
        Assert.NotNull(engine.Start("other.exe", 0, null, Now, out _));
        engine.Tick(Now.AddSeconds(1));

        Assert.Equal(1, other.Suspended);
        Assert.NotEqual("", engine.Report().Held[0].Id);
    }

    [Fact]
    public void Nothing_is_held_once_the_collector_is_closing()
    {
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null);
        engine.Close();

        Assert.Null(engine.Start("app.exe", 0, null, Now, out string refusal));
        Assert.Contains("closing", refusal);
        Assert.Equal(0, a.Suspended);
    }

    [Fact]
    public void A_handle_whose_name_disagrees_with_the_list_stops_nothing()
    {
        var pc = new FakeControl();
        var real = pc.Add(100, "app.exe");
        pc.Add(101, "app.exe").TrueName = "other.exe";
        var engine = new HoldEngine(pc, null);

        Assert.Null(engine.Start("app.exe", 0, null, Now, out string refusal));
        Assert.Contains("confirm", refusal);
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
        Assert.False(engine.AnyHeld);
    }

    [Fact]
    public void A_failed_stop_resumes_only_what_was_stopped()
    {
        var pc = new FakeControl();
        pc.Add(100, "app.exe");
        var second = pc.Add(101, "app.exe");
        second.FailSuspend = true;
        // Something else had already stopped it once: letting go must not undo that.
        second.Suspended = 1;
        var engine = new HoldEngine(pc, null);

        Assert.Null(engine.Start("app.exe", 0, null, Now, out _));
        Assert.Equal(1, second.Suspended);
        Assert.Equal(0, pc.All[0].Suspended);
    }

    [Fact]
    public void A_journal_with_holes_in_it_does_not_stop_the_start()
    {
        string path = Scratch();
        var pc = new FakeControl();
        var held = pc.Add(100, "app.exe");
        new HoldEngine(pc, path).Start("app.exe", 0, null, Now, out _);
        // Rewrite the journal by way of the engine's own file type, with a null list and a null member.
        var file = new PcTuner.Core.Store.SafeFile<HoldEngine.Journal>(path, HoldEngine.Schema, maxBytes: 1 << 20);
        var journal = file.Load()!;
        journal.Held.Add(new HoldEngine.Entry { Record = new HoldRecord { Id = "x", Program = "gone.exe" }, Members = null! });
        journal.Held[0].Members.Add(null!);
        file.Save(journal, Now);

        Assert.Equal(2, new HoldEngine(pc, path).Recover(Now));
        Assert.Equal(0, held.Suspended);
    }

    [Fact]
    public void Nothing_is_held_when_holding_is_switched_off()
    {
        var pc = new FakeControl();
        var a = pc.Add(100, "app.exe");
        var engine = new HoldEngine(pc, null) { Unavailable = "Not as administrator." };

        Assert.Null(engine.Start("app.exe", 0, null, Now, out string refusal));
        Assert.Equal("Not as administrator.", refusal);
        Assert.Equal(0, a.Suspended);
    }

    [Fact]
    public void Only_so_many_programs_can_be_held_and_never_the_same_one_twice()
    {
        var pc = new FakeControl();
        for (int i = 0; i <= HoldEngine.MaxHolds; i++) pc.Add(100 + i, $"app{i}.exe");
        var engine = new HoldEngine(pc, null);
        for (int i = 0; i < HoldEngine.MaxHolds; i++) Assert.NotNull(engine.Start($"app{i}.exe", 0, null, Now, out _));

        Assert.Null(engine.Start("app0.exe", 0, null, Now, out string twice));
        Assert.Contains("already", twice);
        Assert.Null(engine.Start($"app{HoldEngine.MaxHolds}.exe", 0, null, Now, out string full));
        Assert.Contains("Release one", full);
        Assert.Equal(HoldEngine.MaxHolds, engine.Release("", Now));
        Assert.All(pc.All, p => Assert.Equal(0, p.Suspended));
    }
}
