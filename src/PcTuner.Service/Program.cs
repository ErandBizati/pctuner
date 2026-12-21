using System.Diagnostics;
using System.Text.Json;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Health;
using PcTuner.Core.Machine;
using PcTuner.Core.Store;
using PcTuner.Service;

// PcTuner.Service            sample once a second and publish snapshots on the named pipe
// PcTuner.Service --parent <pid>  the same, until that process (the dashboard that started it) is gone
// PcTuner.Service --health [minutes] read the logs, services and devices once, look for restart loops for that
//                                   long, print what was found, and exit. Nothing is saved.
// PcTuner.Service --dump [n] print n snapshots (default 1), one JSON object per line, and exit
// PcTuner.Service --machine  read how the PC is set up once, print it, and exit. Nothing is saved or changed.
// PcTuner.Service --scan C: [--out path] [--parent pid]  map one fixed drive at idle priority with background I/O,
//                                         save the map (default <data folder>\drives\C.map), print progress lines,
//                                         and exit; stops with nothing written when the --parent process exits.
//                                         Started by the dashboard; see ScanCommand for the lines and exit codes.

if (args is ["--scan", ..])
{
    // Before anything else: no log, no mutex, no stores. This process only scans and writes its map.
    // The lines are UTF-8, so a path with any character reaches the dashboard as it is.
    try
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }
    catch (IOException)
    {
    }
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cancel.Cancel();
    };
    // Written with WriteFile, not through Console.Out: the console stream takes a write to a pipe nobody reads
    // any more as a success, and the scan must notice that its dashboard has gone.
    var output = PcTuner.Core.Storage.ScanCommand.OpenStandardOutput();
    Environment.ExitCode = PcTuner.Core.Storage.ScanCommand.Run(args[1..], output, cancel.Token);
    return;
}

if (args is ["--health", ..])
{
    using var once = new HealthMonitor(new HealthJournal());
    once.RunOnce(args.Length > 1 && double.TryParse(args[1], out double minutes) ? minutes : 0, Console.Error.WriteLine);
    foreach (var i in once.Journal.Problems(DateTimeOffset.Now))
    {
        Console.WriteLine($"[{i.Severity}] {i.Title}  x{i.Count}  last {i.LastSeen:MM-dd HH:mm:ss}  ({i.Source})");
        Console.WriteLine($"    {i.Detail}{(i.Near.Length > 0 ? $"  Near: {i.Near}" : "")}");
    }
    return;
}

if (args is ["--machine", ..])
{
    var info = new MachineProbe().Read();
    Console.WriteLine($"{info.Windows}, up {info.UptimeHours:0.0} h");
    foreach (var f in info.Facts) Console.WriteLine($"[{f.State}] {f.Group} / {f.Name}: {f.Value}{(f.Detail.Length > 0 ? "  -- " + f.Detail : "")}");
    foreach (var d in info.Drives) Console.WriteLine(JsonSerializer.Serialize(d, SnapshotJson.Options));
    foreach (var v in info.Volumes) Console.WriteLine(JsonSerializer.Serialize(v, SnapshotJson.Options));
    Console.WriteLine($"{info.Startup.Count} start-up items, {info.Startup.Count(i => i.Enabled)} enabled");
    return;
}

bool dump = args is ["--dump", ..];
if (!dump) Log.Start("collector");
AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception, collector is exiting", e.ExceptionObject as Exception);

RuleSettings settings;
try
{
    settings = RuleSettings.Load(Path.Combine(AppContext.BaseDirectory, "rules.json"));
}
catch (JsonException e)
{
    // A typo in a hand-edited thresholds file should not stop monitoring.
    Log.Error("rules.json could not be read; using built-in defaults", e);
    settings = new RuleSettings();
}

using var collector = SnapshotCollector.CreateDefault(settings, frames: !dump);
// A dump keeps its spikes in memory only, so its cost includes the watch's.
if (dump) collector.Spikes = new PcTuner.Core.Spikes.SpikeWatch(settings, new PcTuner.Core.Spikes.SpikeJournal());
// Sound and devices. In a dump the journal is in memory only, like the spikes, so its cost is in the figures too.
using var sound = settings.DeviceWatch ? new PcTuner.Core.Devices.WindowsSoundSource() : null;
if (dump) collector.Devices = new PcTuner.Core.Devices.DeviceWatch(settings, new PcTuner.Core.Devices.DeviceJournal(), sound);
collector.Collect(); // prime the rate counters

if (dump)
{
    int count = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 1;
    for (int i = 0; i < count; )
    {
        Thread.Sleep(1000);
        var sample = collector.Collect();
        if (sample.Priming) continue; // the PC slept mid-dump; this one only restarted the counters
        Console.WriteLine(JsonSerializer.Serialize(sample, SnapshotJson.Options));
        i++;
    }
    return;
}

using var single = new Mutex(initiallyOwned: true, "PcTuner.Service" + SnapshotJson.Instance, out bool first);
if (!first)
{
    Console.Error.WriteLine("PcTuner.Service is already running.");
    Log.Info("another collector is already running; exiting");
    return;
}

// As early as it can be done: once the sensors are open and this is known to be the only collector, and
// before the stores are read. Programs a collector that died left on hold are let go.
try
{
    int freed = new PcTuner.Core.Hold.HoldEngine(new PcTuner.Core.Hold.WindowsProcessControl(), DataFolder.PathOf("holds.json")).Recover(DateTimeOffset.Now);
    if (freed > 0) Log.Info($"released {freed} program(s) left on hold by a collector that stopped");
}
catch (Exception e) when (e is not OutOfMemoryException)
{
    Log.Error("releasing programs left on hold failed", e);
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

// The collector is the only writer of these files; the dashboard reads what is sent to it.
var ledger = new Ledger(Ledger.DefaultPath);
collector.Ledger = ledger;
collector.History = new HistoryStore(DataFolder.PathOf("history"));
Log.Info($"record: {ledger.LoadOutcome}");
var spikes = new PcTuner.Core.Spikes.SpikeJournal(PcTuner.Core.Spikes.SpikeJournal.DefaultPath);
collector.Spikes = new PcTuner.Core.Spikes.SpikeWatch(settings, spikes);
Log.Info($"spikes: {spikes.LoadOutcome}");
var devices = new PcTuner.Core.Devices.DeviceJournal(PcTuner.Core.Devices.DeviceJournal.DefaultPath);
collector.Devices = new PcTuner.Core.Devices.DeviceWatch(settings, devices, sound);
Log.Info($"devices: {devices.LoadOutcome}{(sound is null ? "; the sound and device watch is switched off in rules.json" : "")}");

using var health = new HealthMonitor(new HealthJournal(HealthJournal.DefaultPath));
// A fault that is about one program (a crash, a hang, a restart loop) also goes on that program's record.
health.Journal.Added += s =>
{
    if (s.Program.Length > 0 && s.Offence is { } kind) ledger.Note(new Offence(s.Program, kind, s.At, s.Count, "times", s.Title));
};
collector.Health = health;
health.Start();

_ = Task.Factory.StartNew(AuditMachine, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

// Records every metric, runs the watches, alerts and holds, and answers a dashboard's commands.
var brain = PcTuner.Core.Control.Brain.CreateDefault();
// Picks up anything the early release above could not finish, and keeps trying it.
try
{
    brain.Start(DateTimeOffset.Now);
}
catch (Exception e) when (e is not OutOfMemoryException)
{
    Log.Error("reading the holds failed", e);
}
collector.Brain = brain;
// A program on hold must never outlive its collector, whichever way the collector leaves.
AppDomain.CurrentDomain.ProcessExit += (_, _) => brain.ReleaseHolds(DateTimeOffset.Now);
AppDomain.CurrentDomain.UnhandledException += (_, _) => brain.ReleaseHolds(DateTimeOffset.Now);

var server = new SnapshotPipeServer(brain);
_ = server.AcceptClientsAsync(stop.Token);

if (ParentWatch.PidFrom(args) is { } parent) _ = StopWithAsync(parent);

byte[] newline = "\n"u8.ToArray();
bool unsendable = false;
int lastAccepted = 0;
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
try
{
    while (await timer.WaitForNextTickAsync(stop.Token))
    {
        // Sampling continues with no UI attached so rates stay correct the moment one connects.
        var snapshot = collector.Collect();
        // A dashboard that has just connected gets the slow parts with the next sample.
        int accepted = server.Accepted;
        if (accepted != lastAccepted) collector.ResendSlowParts();
        lastAccepted = accepted;
        if (snapshot.Priming || !server.HasClients) continue;

        byte[] json;
        try
        {
            json = JsonSerializer.SerializeToUtf8Bytes(snapshot, SnapshotJson.Options);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // One sample that cannot be written must cost that sample, not the collector. Said once.
            if (!unsendable) Log.Error("a sample could not be written for the dashboard and was skipped", e);
            unsendable = true;
            continue;
        }
        await server.BroadcastAsync((byte[])[.. json, .. newline], stop.Token);
    }
}
catch (OperationCanceledException)
{
}
brain.Shutdown(DateTimeOffset.Now);
collector.SaveStores();
Log.Info("stopped");

// How the PC is set up changes rarely and some of it is slow to read, so it is read on its own thread,
// at low priority, every ten minutes. It only reads.
void AuditMachine()
{
    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
    var probe = new MachineProbe();
    while (!stop.IsCancellationRequested)
    {
        try
        {
            collector.Machine = probe.Read();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("reading the PC's setup failed", e);
        }
        if (stop.Token.WaitHandle.WaitOne(TimeSpan.FromMinutes(10))) return;
    }
}

async Task StopWithAsync(int pid)
{
    try
    {
        using var self = Process.GetCurrentProcess();
        await ParentWatch.ExitedAsync(pid, self.StartTime, stop.Token);
    }
    catch (OperationCanceledException)
    {
        return; // stopping anyway
    }

    // A watch that is still running, or a program on hold, keeps the collector going with no window: the
    // watch finishes and writes its report, and a hold stays until it is released from a reopened window
    // or its time is up. A dashboard that has connected since keeps it going too.
    if (brain.Lingering || server.HasClients)
    {
        Log.Info($"the dashboard (pid {pid}) is gone; staying while a watch runs, a program is on hold or another window is connected");
        try
        {
            while (brain.Lingering || server.HasClients) await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    Log.Info($"the dashboard (pid {pid}) is gone; stopping");
    stop.Cancel();
    // A sampler stuck inside a driver call cannot be cancelled and would keep the process alive.
    await Task.Delay(TimeSpan.FromSeconds(5));
    Log.Warn("sampling did not stop in time; exiting");
    brain.ReleaseHolds(DateTimeOffset.Now);
    collector.SaveStores();
    collector.StopFrameCapture();
    Environment.Exit(0);
}
