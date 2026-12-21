namespace PcTuner.Core.Hold;

/// <summary>
/// A machine that is only pretended, for the demo and for unattended capture runs: it knows the programs in
/// the newest sample and "holds" them by remembering that it did. Nothing real is ever touched through it.
/// </summary>
public sealed class PretendProcessControl : IProcessControl
{
    private sealed class Pretend
    {
        public int Pid;
        public string Name = "";
        public long WorkingSet;
        public bool Held;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<int, Pretend> _processes = [];

    public int OwnPid => -1;
    public int OwnSession => 1;

    /// <summary>Takes the processes of a sample as the machine's.</summary>
    public void See(Snapshot s)
    {
        lock (_gate)
        {
            var seen = new HashSet<int>();
            foreach (var p in s.AllProcesses ?? s.Processes)
            {
                if (p.Pid <= 4) continue;
                seen.Add(p.Pid);
                if (!_processes.TryGetValue(p.Pid, out var pretend)) _processes[p.Pid] = pretend = new Pretend { Pid = p.Pid, Name = p.Name };
                if (!pretend.Held) pretend.WorkingSet = p.WorkingSetBytes;
            }
            foreach (int gone in _processes.Keys.Where(pid => !seen.Contains(pid)).ToList()) _processes.Remove(gone);
        }
    }

    public IReadOnlyList<int> Find(string fileName)
    {
        lock (_gate) return [.. _processes.Values.Where(p => string.Equals(p.Name, fileName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid)];
    }

    public string? NameOf(int pid)
    {
        lock (_gate) return _processes.GetValueOrDefault(pid)?.Name;
    }

    public bool Exists(int pid) => NameOf(pid) is not null;

    public IHeldProcess? Open(int pid)
    {
        lock (_gate) return _processes.TryGetValue(pid, out var p) ? new Handle(this, p) : null;
    }

    private sealed class Handle(PretendProcessControl owner, Pretend p) : IHeldProcess
    {
        public int Pid => p.Pid;
        public long CreateTime => p.Pid; // steady for the life of the pretence
        public int SessionId => 1;
        public string ImageName => p.Name;
        public bool HasExited => false;
        public long WorkingSetBytes { get { lock (owner._gate) return p.WorkingSet; } }
        public bool Suspend() { lock (owner._gate) p.Held = true; return true; }
        public bool Resume() { lock (owner._gate) p.Held = false; return true; }
        public bool Trim() { lock (owner._gate) { if (p.Held) p.WorkingSet /= 20; } return true; }
        public void Dispose() { }
    }
}
