using PcTuner.Core.Store;

namespace PcTuner.Core.Hold;

/// <summary>
/// Puts a program on hold and lets it go again.
///
/// A hold suspends every process of the program and asks Windows to take their memory out of RAM. The
/// program is not ended and nothing in it is changed: released, it carries on from the same instruction,
/// with the same windows, tabs and unsaved work. What comes back is processor time and RAM, the RAM only
/// as far as Windows can compress the pages it takes away (measured on this project: nearly all of 1.5 GB
/// of ordinary data, almost none of 1.5 GB of random data, with free RAM to spare). What does NOT
/// come back is commit (the page-file promise): Windows keeps that until the program itself frees memory
/// or ends, and nothing outside the program can change it.
///
/// The rules that keep this safe:
///
/// - All or nothing. Every process of the program is opened first; if Windows refuses one (elevated,
///   protected), nothing is suspended. If a suspend fails part way, the ones already stopped are resumed.
///   A half-stopped program is the dangerous state, because its running half waits on its stopped half.
/// - Written down first. The processes about to be stopped go into the journal before the first one is
///   touched. However the collector ends, the next start reads the journal and resumes them.
/// - Never past the collector. Leaving normally releases everything: a held program with nobody to release
///   it would look hung for good.
/// - The exact process. A process is named by its id and its start time together, and its file name is
///   checked again, so a journal entry can never resume or stop some other process that inherited the id.
/// </summary>
public sealed class HoldEngine
{
    public const int Schema = 1;
    public const int MaxHolds = 8;
    public const int MaxProcesses = 400;     // per program; nothing sane has more
    public const int KeepRecent = 10;
    public const double MaxMinutes = 24 * 60;
    // Processes a program starts while it is being stopped are caught by looking again; this many times.
    private const int Sweeps = 3;

    public sealed class Entry
    {
        public HoldRecord Record { get; set; } = new();
        public List<Member> Members { get; set; } = [];
        /// <summary>A release was asked for and part of it has not come back yet: tried again every second.</summary>
        public bool Releasing { get; set; }
        public int ReleaseTries { get; set; }
    }

    public sealed class Member
    {
        public int Pid { get; set; }
        public long CreateTime { get; set; }
    }

    public sealed class Journal
    {
        public List<Entry> Held { get; set; } = [];
        public List<HoldRecord> Recent { get; set; } = [];
    }

    private readonly IProcessControl _control;
    private readonly SafeFile<Journal>? _file;
    private readonly Lock _gate = new();
    private Journal _journal = new();
    private int _version;

    /// <summary>Grows whenever what a screen would show has changed.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <param name="path">Where the journal is kept; null keeps it in memory only (tests).</param>
    public HoldEngine(IProcessControl control, string? path)
    {
        _control = control;
        _file = path is null ? null : new SafeFile<Journal>(path, Schema, maxBytes: 1 << 20);
    }

    /// <summary>Tries at letting go of a part that will not resume before the hold is written off (about a minute).</summary>
    public const int MaxReleaseTries = 60;

    /// <summary>Set to a sentence to refuse every new hold (releases always work).</summary>
    public string? Unavailable { get; set; }

    private bool _closing;

    /// <summary>
    /// Call when the collector is going: from here on nothing new is held, so a hold that was being started
    /// as the collector left cannot land after the last release and outlive it.
    /// </summary>
    public void Close()
    {
        lock (_gate) _closing = true;
    }

    /// <summary>True while a release of this hold (or of any, for an empty id) is waiting on a part that has not come back.</summary>
    public bool IsReleasing(string id)
    {
        lock (_gate) return _journal.Held.Exists(e => e.Releasing && (id.Length == 0 || e.Record.Id == id));
    }

    public bool AnyHeld { get { lock (_gate) return _journal.Held.Count > 0; } }

    public IReadOnlySet<string> HeldPrograms
    {
        get { lock (_gate) return _journal.Held.Select(e => e.Record.Program).ToHashSet(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>
    /// Call once at start. Anything the journal says was held is resumed: the collector that held it is gone,
    /// so nobody else will. Returns how many programs were let go.
    /// </summary>
    public int Recover(DateTimeOffset now)
    {
        lock (_gate)
        {
            var loaded = _file?.Load();
            if (loaded is null) return 0;
            // The journal is a file anyone running as this user could have edited: take only what is well formed.
            _journal = new Journal { Recent = [.. (loaded.Recent ?? []).Where(r => r is not null && HoldRules.IsProgramName(r.Program)).Take(KeepRecent)] };
            int released = 0;
            foreach (var entry in (loaded.Held ?? []).Where(e => e?.Record is not null && HoldRules.IsProgramName(e.Record.Program)).Take(MaxHolds))
            {
                entry.Members = [.. (entry.Members ?? []).Where(m => m is not null).Take(MaxProcesses)];
                List<Member> left;
                try
                {
                    left = ResumeAll(entry);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // One entry that cannot be worked through must not cost the others their release.
                    Log.Error($"releasing {entry.Record.Program} at start failed; it will be tried again", e);
                    left = entry.Members;
                }
                if (left.Count > 0)
                {
                    // Still stopped: it stays on the list and is tried again every second.
                    entry.Members = left;
                    entry.Releasing = true;
                    entry.ReleaseTries = 0;
                    // Its own id here, whatever the file said: an empty or shared one must not reach other holds.
                    entry.Record.Id = Guid.NewGuid().ToString("N")[..12];
                    entry.Record.State = HoldState.Held;
                    entry.Record.Until = null;
                    entry.Record.Note = "Being released: part of it has not come back yet. PcTuner keeps trying.";
                    _journal.Held.Add(entry);
                    continue;
                }
                entry.Record.State = HoldState.Released;
                entry.Record.Note = "Released when PcTuner started again: it had stopped while this was on hold.";
                Remember(entry.Record);
                released++;
            }
            Save(now);
            if (released > 0) Interlocked.Increment(ref _version);
            return released;
        }
    }

    /// <summary>Whether a program may be held right now, and what the user should know before doing it.</summary>
    public HoldCheck Check(string program, Snapshot? latest)
    {
        var check = new HoldCheck { Program = program ?? "" };
        string primary = latest?.Workload.PrimaryName ?? "";
        if (Unavailable is { } off)
        {
            check.Reason = off;
            return check;
        }
        if (HoldRules.Refusal(check.Program, primary) is { } refusal)
        {
            check.Reason = refusal;
            return check;
        }
        lock (_gate)
        {
            if (_journal.Held.Exists(e => Same(e.Record.Program, program!)))
            {
                check.Reason = $"{program} is already on hold.";
                return check;
            }
            if (_journal.Held.Count >= MaxHolds)
            {
                check.Reason = $"{MaxHolds} programs are on hold already. Release one first.";
                return check;
            }
        }

        var pids = _control.Find(program!);
        if (pids.Count == 0)
        {
            check.Reason = $"{program} is not running.";
            return check;
        }
        if (pids.Count > MaxProcesses)
        {
            check.Reason = $"{program} has {pids.Count} processes, more than PcTuner will stop at once.";
            return check;
        }
        long workingSet = 0;
        foreach (int pid in pids)
        {
            using var process = _control.Open(pid);
            if (process is null)
            {
                // Gone since the list was taken is fine; refused is not.
                if (_control.NameOf(pid) is null) continue;
                check.Reason = $"Windows will not let PcTuner stop every part of {program} (it runs with higher rights, or is protected). Holding only some of it could hang it, so it is left alone.";
                return check;
            }
            if (process.SessionId != _control.OwnSession)
            {
                check.Reason = $"{program} also runs outside your desktop session (as a service or for another user), so it is left alone.";
                return check;
            }
            if (pid == _control.OwnPid)
            {
                check.Reason = "PcTuner cannot hold itself.";
                return check;
            }
            workingSet += process.WorkingSetBytes;
            check.Processes++;
        }
        if (check.Processes == 0)
        {
            check.Reason = $"{program} is not running.";
            return check;
        }
        check.Allowed = true;
        check.WorkingSetBytes = workingSet;
        check.PrivateBytes = latest is null ? 0 : (latest.AllProcesses ?? latest.Processes).Where(p => Same(p.Name, program!)).Sum(p => p.PrivateBytes);
        check.Reason = "It will stop exactly where it is until you release it. Its window will say \"Not responding\" meanwhile. "
            + "You get back its processor time and its memory is squeezed out of the way: Windows compresses it, so how much RAM that frees depends on what is in it (a lot for most apps, little for video or already-packed data), and it takes about ten seconds to show. Its page-file commit does not change. Calls, downloads and sign-ins inside it may time out.";
        if (IsBrowser(program!))
            check.Reason += " For a browser there is a gentler way that also gives commit back and keeps it usable: its own Memory Saver (or sleeping tabs) unloads tabs you are not looking at and reloads them when you return.";
        return check;
    }

    private static readonly string[] Browsers = ["chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe"];

    private static bool IsBrowser(string program) => Array.Exists(Browsers, b => string.Equals(b, program, StringComparison.OrdinalIgnoreCase));

    /// <summary>Holds a program. Returns the record, or null with the reason.</summary>
    public HoldRecord? Start(string program, double minutes, Snapshot? latest, DateTimeOffset now, out string refusal)
    {
        refusal = "";
        if (!double.IsFinite(minutes) || minutes < 0 || minutes > MaxMinutes)
        {
            refusal = "The time limit must be between 0 (until released) and 24 hours.";
            return null;
        }
        var check = Check(program, latest);
        if (!check.Allowed)
        {
            refusal = check.Reason;
            return null;
        }

        lock (_gate)
        {
            // Asked again inside the lock: the check above ran outside it and the world may have moved on.
            if (_closing || Unavailable is not null)
            {
                refusal = Unavailable ?? "PcTuner is closing, so nothing was stopped.";
                return null;
            }
            var entry = new Entry
            {
                Record = new HoldRecord
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Program = program,
                    Since = now,
                    State = HoldState.Held,
                    PrivateBytes = check.PrivateBytes,
                    Until = minutes > 0 ? now.AddMinutes(minutes) : null,
                },
            };
            var opened = new List<IHeldProcess>();
            try
            {
                for (int sweep = 0; sweep < Sweeps; sweep++)
                {
                    var fresh = new List<IHeldProcess>();
                    foreach (int pid in _control.Find(program))
                    {
                        if (opened.Exists(p => p.Pid == pid)) continue;
                        var process = _control.Open(pid);
                        if (process is null)
                        {
                            if (_control.NameOf(pid) is null) continue;
                            refusal = $"Windows refused access to part of {program}, so nothing was stopped.";
                            foreach (var p in fresh) p.Dispose();
                            Undo(opened, entry, now);
                            return null;
                        }
                        // The list gave an id; the handle says what that id is now. Only the handle is believed.
                        string? wrong = null;
                        if (!Same(process.ImageName, program))
                        {
                            if (!Same(_control.NameOf(pid) ?? "", program))
                            {
                                process.Dispose(); // the id has passed to another program since the list: not ours
                                continue;
                            }
                            wrong = $"PcTuner could not confirm what part of {program} is, so nothing was stopped.";
                        }
                        else if (pid == _control.OwnPid) wrong = "PcTuner cannot hold itself.";
                        else if (process.SessionId != _control.OwnSession) wrong = $"{program} also runs outside your desktop session, so nothing was stopped.";
                        if (wrong is not null)
                        {
                            refusal = wrong;
                            process.Dispose();
                            foreach (var p in fresh) p.Dispose();
                            Undo(opened, entry, now);
                            return null;
                        }
                        fresh.Add(process);
                    }
                    if (fresh.Count == 0) break;
                    if (opened.Count + fresh.Count > MaxProcesses)
                    {
                        refusal = $"{program} keeps starting processes; nothing was stopped.";
                        foreach (var p in fresh) p.Dispose();
                        Undo(opened, entry, now);
                        return null;
                    }

                    // Written down before anything is stopped: see the class comment.
                    entry.Members.AddRange(fresh.Select(p => new Member { Pid = p.Pid, CreateTime = p.CreateTime }));
                    if (sweep == 0) _journal.Held.Add(entry);
                    if (!Save(now) && _file is not null)
                    {
                        refusal = "The hold could not be written down first, so nothing was stopped.";
                        foreach (var p in fresh) p.Dispose();
                        Undo(opened, entry, now);
                        return null;
                    }

                    for (int i = 0; i < fresh.Count; i++)
                    {
                        long before = fresh[i].WorkingSetBytes;
                        if (!fresh[i].Suspend())
                        {
                            // Only what was really stopped is resumed: this one and the rest never were.
                            refusal = $"Part of {program} could not be stopped, so all of it was let go again.";
                            for (int j = i; j < fresh.Count; j++) fresh[j].Dispose();
                            Undo(opened, entry, now);
                            return null;
                        }
                        entry.Record.WorkingSetBeforeBytes += before;
                        opened.Add(fresh[i]);
                    }
                }

                // Only now, with every thread stopped, is its memory handed back: a running process would
                // simply fault it straight in again.
                long after = 0;
                foreach (var process in opened)
                {
                    process.Trim();
                    after += process.WorkingSetBytes;
                }
                entry.Record.Processes = opened.Count;
                entry.Record.WorkingSetNowBytes = after;
                entry.Record.Note = "On hold. Release it to carry on exactly where it stopped.";
                Save(now);
                Interlocked.Increment(ref _version);
                return Copy(entry.Record);
            }
            finally
            {
                foreach (var process in opened) process.Dispose();
            }
        }
    }

    /// <summary>Releases one hold, or all of them when <paramref name="id"/> is empty. Returns how many were released.</summary>
    public int Release(string id, DateTimeOffset now, string note = "Released.")
    {
        lock (_gate) return ReleaseThese(_journal.Held.Where(e => id.Length == 0 || e.Record.Id == id).Select(e => (e, note)).ToList(), now, counted: false);
    }

    // Inside the lock. Only the once-a-second tick counts tries, so a burst of release commands cannot
    // use up the minute a stuck part is given.
    private int ReleaseThese(List<(Entry Entry, string Note)> entries, DateTimeOffset now, bool counted)
    {
        {
            int released = 0;
            foreach (var (entry, note) in entries)
            {
                var left = ResumeAll(entry);
                if (counted && left.Count > 0) entry.ReleaseTries++;
                // After the minute, a part that still opens but will not resume is never given up on. Only
                // ids that cannot be opened at all (most likely passed on to something that is not ours) are.
                if (left.Count > 0 && entry.ReleaseTries >= MaxReleaseTries) left = [.. left.Where(Opens)];
                if (left.Count > 0)
                {
                    // Not back yet. It stays written down, so this collector or the next keeps trying.
                    entry.Members = left;
                    entry.Releasing = true;
                    entry.Record.Until = null;
                    entry.Record.Processes = left.Count;
                    entry.Record.Note = "Being released: part of it has not come back yet. PcTuner keeps trying.";
                    continue;
                }
                string said = entry.ReleaseTries >= MaxReleaseTries ? "PcTuner could not confirm that all of it is running again. If it stays frozen, restart it." : note;
                released++;
                _journal.Held.Remove(entry);
                entry.Record.State = HoldState.Released;
                entry.Record.Note = said;
                entry.Record.Until = null;
                Remember(entry.Record);
            }
            if (entries.Count > 0)
            {
                Save(now);
                Interlocked.Increment(ref _version);
            }
            return released;
        }
    }

    /// <summary>
    /// Call about once a second. Lets go of holds whose time is up, of programs that have ended, and of a
    /// program the user has just brought to the front: clicking a held program's window is the plainest way
    /// of saying "I want this back".
    /// </summary>
    public void Tick(DateTimeOffset now, int foregroundPid = 0)
    {
        List<(Entry Entry, string Note)> due = [];
        lock (_gate)
        {
            foreach (var entry in _journal.Held)
            {
                if (entry.Releasing) due.Add((entry, "Released."));
                else if (entry.Record.Until is { } until && now >= until) due.Add((entry, "Released: its time was up."));
                else if (foregroundPid != 0 && entry.Members.Exists(m => m.Pid == foregroundPid)) due.Add((entry, "Released: you brought it to the front."));
                else
                {
                    long workingSet = 0;
                    int alive = 0;
                    foreach (var member in entry.Members)
                    {
                        using var process = _control.Open(member.Pid);
                        if (process is null || process.CreateTime != member.CreateTime) continue;
                        alive++;
                        workingSet += process.WorkingSetBytes;
                    }
                    if (alive == 0) due.Add((entry, "It ended while on hold."));
                    else if (entry.Record.WorkingSetNowBytes != workingSet || entry.Record.Processes != alive)
                    {
                        entry.Record.WorkingSetNowBytes = workingSet;
                        entry.Record.Processes = alive;
                        Interlocked.Increment(ref _version);
                    }
                }
            }
            if (due.Count > 0) ReleaseThese(due, now, counted: true);
        }
    }

    public HoldInfo Report()
    {
        lock (_gate) return new HoldInfo { Held = [.. _journal.Held.Select(e => Copy(e.Record))], Recent = [.. _journal.Recent.Select(Copy)] };
    }

    // --- inside the lock ---

    private void Undo(List<IHeldProcess> stopped, Entry entry, DateTimeOffset now)
    {
        var stuck = new List<Member>();
        for (int i = stopped.Count - 1; i >= 0; i--)
            if (!stopped[i].Resume() && !stopped[i].HasExited) stuck.Add(new Member { Pid = stopped[i].Pid, CreateTime = stopped[i].CreateTime });
        _journal.Held.Remove(entry);
        if (stuck.Count > 0)
        {
            // Something that was stopped would not start again. It stays written down and is tried every second.
            entry.Members = stuck;
            entry.Releasing = true;
            entry.Record.State = HoldState.Held;
            entry.Record.Until = null;
            entry.Record.Processes = stuck.Count;
            entry.Record.Note = "Being released: part of it has not come back yet. PcTuner keeps trying.";
            _journal.Held.Add(entry);
            Interlocked.Increment(ref _version);
        }
        Save(now);
    }

    private bool Opens(Member member)
    {
        using var process = _control.Open(member.Pid);
        return process is not null;
    }

    /// <summary>Resumes every part, and returns the parts that are still there and still stopped.</summary>
    private List<Member> ResumeAll(Entry entry)
    {
        var left = new List<Member>();
        // Last stopped, first released.
        foreach (var member in entry.Members.AsEnumerable().Reverse().Take(MaxProcesses))
        {
            try
            {
                using var process = _control.Open(member.Pid);
                if (process is null)
                {
                    // Gone is finished with; there but refused is not, and must not be forgotten.
                    if (_control.Exists(member.Pid)) left.Add(member);
                    continue;
                }
                // An id and a start time name one process for good. A different start time means the id has
                // passed to something else, which is not ours to touch. One that has ended needs nothing.
                if (process.CreateTime != member.CreateTime || process.HasExited) continue;
                // With administrator rights the journal could point at things an ordinary program may not
                // touch, so there the name has to match as well.
                if (Environment.IsPrivilegedProcess && !Same(process.ImageName, entry.Record.Program)) continue;
                if (!process.Resume()) left.Add(member);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // This one is tried again; the ones already resumed are not.
                left.Add(member);
            }
        }
        left.Reverse();
        return left;
    }

    private void Remember(HoldRecord record)
    {
        _journal.Recent.Insert(0, Copy(record));
        if (_journal.Recent.Count > KeepRecent) _journal.Recent.RemoveRange(KeepRecent, _journal.Recent.Count - KeepRecent);
    }

    private bool Save(DateTimeOffset now) => _file?.Save(_journal, now) ?? false;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static HoldRecord Copy(HoldRecord r) => new()
    {
        Id = r.Id, Program = r.Program, Since = r.Since, State = r.State, Processes = r.Processes,
        WorkingSetBeforeBytes = r.WorkingSetBeforeBytes, WorkingSetNowBytes = r.WorkingSetNowBytes,
        PrivateBytes = r.PrivateBytes, Until = r.Until, Note = r.Note,
    };
}
