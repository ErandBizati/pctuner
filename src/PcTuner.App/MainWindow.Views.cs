using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Machine;
using PcTuner.Core.Store;

namespace PcTuner.App;

/// <summary>
/// The views added after the first three: the live 3D scene, the history, the record of what programs have
/// been caught doing, and the setup audit. All of them only report; the one place anything can be changed is
/// the list of changes in the setup view, and only when its button is pressed (see MainWindow.Fixes.cs).
/// </summary>
public partial class MainWindow
{
    private const int SkylineRows = 6;

    // One colour per row of the skyline, told apart by people with the common colour vision deficiencies
    // against the card's background; the first three are the memory view's.
    private static Color[] SkylineColors =>
    [
        Color.FromRgb(0x39, 0x87, 0xE5), Color.FromRgb(0xD9, 0x59, 0x26), Color.FromRgb(0x19, 0x9E, 0x70),
        Look.Memory, Color.FromRgb(0xE0, 0xB8, 0x3A), Look.Faint,
    ];

    private readonly Dictionary<string, SessionRow> _sessionRows = [];
    private readonly Dictionary<string, OffenderRow> _offenderRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FactRow> _factRows = [];
    private HashSet<string> _onRecord = new(StringComparer.OrdinalIgnoreCase);
    private LedgerInfo? _ledger;
    private TimelineInfo? _timeline;
    private MachineInfo? _machine;

    private void ShowSceneView(object sender, RoutedEventArgs e) => ShowView(View.Scene);
    private void ShowHistoryView(object sender, RoutedEventArgs e) => ShowView(View.History);
    private void ShowRecordView(object sender, RoutedEventArgs e) => ShowView(View.Record);
    private void ShowSetupView(object sender, RoutedEventArgs e) => ShowView(View.Setup);

    /// <summary>
    /// Keeps the newest of the things the collector sends only now and then, whichever view is showing, and
    /// the counts on their tabs.
    /// </summary>
    private void TakeSlowParts(Snapshot s)
    {
        TakeSpikes(s);
        if (s.Ledger is { } ledger)
        {
            _ledger = ledger;
            _onRecord = new(ledger.Offenders.Where(o => o.Score >= 25 || o.ActiveNow).Select(o => o.Program), StringComparer.OrdinalIgnoreCase);
            int active = ledger.Offenders.Count(o => o.ActiveNow) + ledger.Anomalies.Count;
            RecordTab.Content = active > 0 ? $"Record  {active}" : "Record";
            if (_view == View.Record) ShowRecord();
        }
        if (s.Timeline is { } timeline)
        {
            _timeline = timeline;
            if (_view == View.History) ShowHistory();
        }
        if (s.Machine is { } machine)
        {
            if (_options.Slots is { } slots) (machine.Slots, machine.MemorySlots, machine.MemoryModules) = (slots, slots.Count, slots.Count(m => m.SizeBytes > 0));
            _machine = machine;
            CoreView.Fit(machine);
            int attention = machine.Facts.Count(f => f.State == FactState.Attention);
            SetupTab.Content = attention > 0 ? $"Setup  {attention}" : "Setup";
            if (_view == View.Setup) ShowSetup();
        }
    }

    private void ShowScene(Snapshot s)
    {
        CoreView.Update(s, _onRecord, _holds?.Held, WatchedNames());
        DrawTheCardRead();
        ShowProgramList();
        RefreshInspector();

        SceneFrames.Text = s.Frames is { } f
            ? $"{Short(f.Program)}  ·  {f.Fps:0} fps  ·  1% low {f.LowFps:0}  ·  99th percentile {f.FrameMsP99:0.0} ms  ·  {f.Stutters} {(f.Stutters == 1 ? "hitch" : "hitches")} in the last {f.WindowSeconds:0} s"
            : "";
        var extra = new List<string>();
        if (s.Cpu.DpcPercent is { } dpc && s.Cpu.InterruptPercent is { } isr) extra.Add($"Drivers' share of the CPU {dpc + isr:0.0}%");
        if (s.Cpu.PerformanceLimitPercent is { } limit && limit < 99.5) extra.Add($"processor held to {limit:0}% of its speed");
        if (s.Network.Adapter.Length > 0) extra.Add($"network ↓ {Rate(s.Network.ReceiveBytesPerSec)}  ↑ {Rate(s.Network.SendBytesPerSec)}");
        SceneExtra.Text = string.Join("  ·  ", extra);
        SceneExtra.Visibility = extra.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SceneFrames.Visibility = s.Frames is null ? Visibility.Collapsed : Visibility.Visible;
        FramesPlate.Visibility = s.Frames is null && extra.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowHistory()
    {
        ShowSpikeList();
        if (_timeline is not { } t) return;
        var now = _latest?.Time ?? DateTimeOffset.Now;
        DayChart.Show(t);

        int watched = t.Cpu.Count(v => !float.IsNaN(v));
        HistoryNote.Text = watched == 0
            ? "Nothing recorded yet"
            : $"{ViewText.Length(watched * t.StepSeconds / 60.0)} watched  ·  {(t.DaysKept == 1 ? "1 day" : $"{t.DaysKept} days")} kept";
        SessionsTitle.Text = t.Sessions.Count == 0 ? "SESSIONS" : $"SESSIONS  ·  the newest {t.Sessions.Count}";

        var keys = t.Sessions.ConvertAll(s => $"{s.Program}|{s.Start.UtcTicks}");
        foreach (var gone in _sessionRows.Keys.Where(k => !keys.Contains(k)).ToList()) _sessionRows.Remove(gone);
        for (int i = 0; i < keys.Count; i++)
        {
            if (!_sessionRows.TryGetValue(keys[i], out var row)) _sessionRows[keys[i]] = row = new SessionRow();
            row.Update(t.Sessions[i], now);
        }
        Sessions.Sync(keys, key => Present(_sessionRows[key], "SessionTemplate"));
        NoSessions.Visibility = keys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowRecord()
    {
        if (_ledger is not { } ledger) return;
        var now = _latest?.Time ?? DateTimeOffset.Now;
        int repeat = ledger.Offenders.Count(o => o.DaysSeen >= 3);

        RecordTitle.Text = ledger.Offenders.Count switch
        {
            0 => "Nothing on record",
            1 => "1 program has a record",
            var n => $"{n} programs have a record",
        };
        var detail = new List<string>();
        if (repeat > 0) detail.Add($"{repeat} of them on three or more days");
        if (ledger.Anomalies.Count > 0)
            detail.Add(string.Join("; ", ledger.Anomalies.Take(2).Select(a =>
                $"{Short(a.Program)} is using {a.Now:#,0.#} {a.Unit} of {a.Metric}, against its usual {a.UsualLow:#,0.#} to {a.UsualHigh:#,0.#}")));
        detail.Add($"Watched on {ledger.DaysWatched} of the last 30 days; usual ranges known for {ledger.ProgramsKnown} programs");
        RecordDetail.Text = string.Join(".  ", detail) + ".  The record is what was measured, kept on this PC; it says nothing about why.";

        var top = ledger.Offenders.Take(SkylineRows).ToList();
        Skyline.Show([.. top.Select((o, i) => new SkylineRow(o.Program, SkylineColors[i], [.. o.Daily.Select(d => (double)d)]))]);
        SkylineLegend.Children.Clear();
        for (int i = 0; i < top.Count; i++)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            line.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(SkylineColors[i]), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12.5, Margin = new Thickness(7, 0, 0, 0), Text = Short(top[i].Program) });
            SkylineLegend.Children.Add(line);
        }

        foreach (var gone in _offenderRows.Keys.Where(k => !ledger.Offenders.Exists(o => o.Program.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
            _offenderRows.Remove(gone);
        foreach (var offender in ledger.Offenders)
        {
            if (!_offenderRows.TryGetValue(offender.Program, out var row)) _offenderRows[offender.Program] = row = new OffenderRow();
            row.Update(offender, now);
        }
        Offenders.Sync(ledger.Offenders.ConvertAll(o => o.Program), key => Present(_offenderRows[key], "OffenderTemplate"));
        NoRecord.Visibility = ledger.Offenders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSetup()
    {
        ShowFixes();
        if (_machine is not { } machine) return;

        var attention = machine.Facts.Where(f => f.State == FactState.Attention).ToList();
        SetupTitle.Text = attention.Count switch
        {
            0 => "Nothing in the setup is holding this PC back",
            1 => "1 thing in the setup is worth a look",
            var n => $"{n} things in the setup are worth a look",
        };
        var parts = new List<string>();
        if (machine.Windows.Length > 0) parts.Add(machine.Windows);
        if (machine.UptimeHours > 0) parts.Add($"up {ViewText.Length(machine.UptimeHours * 60)}");
        if (machine.Drives.Count > 0) parts.Add(machine.Drives.Count == 1 ? "1 drive" : $"{machine.Drives.Count} drives");
        if (machine.Startup.Count > 0) parts.Add($"{machine.Startup.Count(i => i.Enabled)} programs start with Windows");
        SetupDetail.Text = string.Join("  ·  ", parts);

        // What needs attention first, then by group, so the list reads top-down as "what to do, then the rest".
        var ordered = machine.Facts
            .OrderBy(f => f.State switch { FactState.Attention => 0, FactState.Note => 1, FactState.Good => 2, _ => 3 })
            .ThenBy(f => f.Group, StringComparer.Ordinal).ToList();
        foreach (var gone in _factRows.Keys.Where(id => !ordered.Exists(f => f.Id == id)).ToList()) _factRows.Remove(gone);
        foreach (var fact in ordered)
        {
            if (!_factRows.TryGetValue(fact.Id, out var row)) _factRows[fact.Id] = row = new FactRow();
            row.Update(fact);
        }
        Facts.Sync(ordered.ConvertAll(f => f.Id), id => Present(_factRows[id], "FactTemplate"));
    }
}
