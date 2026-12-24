using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PcTuner.Core;
using PcTuner.Core.Machine;
using PcTuner.Core.Store;

namespace PcTuner.App;

// Rows of the history, record and setup views. Like the rows in Rows.cs they are updated in place, so a list
// animates a change instead of redrawing.

public sealed class SessionRow : Row
{
    private string _program = "", _when = "", _figures = "", _findings = "";

    public string Program { get => _program; private set => Set(ref _program, value); }
    public string When { get => _when; private set => Set(ref _when, value); }
    public string Figures { get => _figures; private set => Set(ref _figures, value); }
    public string Findings { get => _findings; private set => Set(ref _findings, value); }

    public void Update(SessionRecord s, DateTimeOffset now)
    {
        Program = Core.Analysis.RuleContext.Short(s.Program);
        When = (s.Running ? "running now  ·  since " : "") + HealthText.Moment(s.Start, now) + $"  ·  {ViewText.Length(s.Minutes)}";

        var figures = new List<string> { $"CPU {s.AvgCpu:0}% average, {s.MaxCpu:0}% at most", $"GPU {s.AvgGpu:0}% average" };
        if (s.MaxGpuTemperature is { } hot) figures.Add($"GPU up to {hot:0} °C");
        if (s.PeakVramBytes > 0) figures.Add($"VRAM up to {s.PeakVramBytes / 1073741824.0:0.0} GB");
        if (s.PeakPrivateBytes > 0) figures.Add($"memory up to {s.PeakPrivateBytes / 1073741824.0:0.0} GB");
        if (s.AvgFps is { } fps) figures.Add(s.LowFps is { } low ? $"{fps:0} fps, 1% low {low:0}" : $"{fps:0} fps");
        Figures = string.Join("  ·  ", figures);

        Findings = s.Findings.Count == 0
            ? "Nothing was flagged while it ran."
            : "Flagged while it ran: " + string.Join("; ", s.Findings.OrderByDescending(f => f.Severity).ThenByDescending(f => f.Minutes)
                .Take(4).Select(f => $"{ViewText.Decapitalise(f.Title)} ({ViewText.Length(f.Minutes)})"))
              + (s.Findings.Count > 4 ? $"; and {s.Findings.Count - 4} more." : ".");
    }
}

public sealed class OffenderRow : Row
{
    private static Color Quiet => Scene.Look.Dim;
    private static Color Repeat => Scene.Look.Warn;
    private static Color Now => Scene.Look.Now;

    private string _program = "", _label = "", _when = "", _summary = "", _detail = "";
    private double _score;
    private Color _color;

    public string Program { get => _program; private set => Set(ref _program, value); }
    public string Label { get => _label; private set => Set(ref _label, value); }
    public Color Color { get => _color; private set => Set(ref _color, value); }
    public string When { get => _when; private set => Set(ref _when, value); }
    public double Score { get => _score; private set => Set(ref _score, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    public void Update(OffenderRecord r, DateTimeOffset now)
    {
        Program = Core.Analysis.RuleContext.Short(r.Program);
        (Label, Color) = r.ActiveNow ? ("HAPPENING NOW", Now) : r.DaysSeen >= 3 ? ("KEEPS HAPPENING", Repeat) : ("ON RECORD", Quiet);
        When = $"{(r.DaysSeen == 1 ? "1 day" : $"{r.DaysSeen} days")}  ·  last {HealthText.Moment(r.LastSeen, now)}  ·  first {HealthText.Moment(r.FirstSeen, now)}";
        Score = r.Score;
        Summary = r.Summary;
        Detail = string.Join("   ", r.Offences.OrderByDescending(o => o.LastSeen).Select(Describe));
    }

    private static string Describe(OffenceTally t)
    {
        string what = ViewText.Kind(t.Kind);
        string times = t.Episodes == 1 ? "once" : $"{t.Episodes} times";
        // A crash is a moment, not a stretch of time, and "up to 1 times" says nothing "once" has not. Bursts
        // in the background are counted in times too: "3 times, up to 4 spikes in an hour".
        bool moment = t.Kind is OffenceKind.Crash or OffenceKind.Hang or OffenceKind.RestartLoop or OffenceKind.Other or OffenceKind.BackgroundBursts;
        string length = !moment && t.Minutes >= 1 ? $", {ViewText.Length(t.Minutes)} in all" : "";
        string worst = t.WorstMeasure > 0 && t.Unit.Length > 0 && t.Unit != "times" ? $", up to {t.WorstMeasure:#,0.#} {t.Unit}" : "";
        return $"{what}: {times}{length}{worst}.";
    }
}

public sealed class FactRow : Row
{
    private static Color Good => Scene.Look.Good;
    private static Color Note => Scene.Look.Dim;
    private static Color Attention => Scene.Look.Warn;
    private static Color Unknown => Scene.Look.Faint;

    private string _name = "", _group = "", _value = "", _detail = "";
    private Color _color;

    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Group { get => _group; private set => Set(ref _group, value); }
    public string Value { get => _value; private set => Set(ref _value, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public Color Color { get => _color; private set => Set(ref _color, value); }

    public void Update(MachineFact f)
    {
        Name = f.Name;
        Group = f.Group;
        Value = f.Value;
        Detail = string.Join("  ", new[] { f.Detail, f.Advice }.Where(x => x.Length > 0));
        Color = f.State switch { FactState.Good => Good, FactState.Attention => Attention, FactState.Unknown => Unknown, _ => Note };
    }
}

/// <summary>A change that can be made, advice that can only be given, or a change already made that can be undone.</summary>
public sealed class FixRow : Row
{
    public static Color Can => Scene.Look.Info;
    public static Color Advice => Scene.Look.Dim;
    public static Color Done => Scene.Look.Good;
    public static Color Refused => Scene.Look.Warn;

    private string _label = "", _title = "", _why = "", _steps = "", _note = "", _state = "", _action = "";
    private Color _color;
    private Visibility _button = Visibility.Collapsed;

    /// <summary>What the button does: "apply:&lt;fix id&gt;", "undo:&lt;journal id&gt;" or "" for none.</summary>
    public string Command { get; set; } = "";

    public string Label { get => _label; set => Set(ref _label, value); }
    public Color Color { get => _color; set => Set(ref _color, value); }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Why { get => _why; set => Set(ref _why, value); }
    public string Steps { get => _steps; set => Set(ref _steps, value); }
    public string Note { get => _note; set => Set(ref _note, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    public string Action { get => _action; set => Set(ref _action, value); }
    public Visibility ButtonVisibility { get => _button; set => Set(ref _button, value); }
}

public static class ViewText
{
    /// <summary>
    /// The footer: what PcTuner itself is costing right now, the collector and this window both. The window's
    /// share is left out when the collector does not report it (the demo, or a collector older than the window).
    /// </summary>
    public static string OwnCost(SelfInfo self, int windowPid)
    {
        string collector = string.Create(CultureInfo.InvariantCulture, $"PcTuner:  collector {self.CpuPercent:0.00}% CPU  ·  {self.WorkingSetBytes / 1048576.0:0} MB  ·  {self.SampleMilliseconds:0} ms per sample");
        if (self.Windows?.Find(w => w.Pid == windowPid) is not { } window) return collector;
        return collector + string.Create(CultureInfo.InvariantCulture, $"  ·  this window {window.CpuPercent:0.0}% CPU  ·  {window.GpuPercent:0.0}% GPU");
    }

    public static string Length(double minutes) => minutes switch
    {
        < 1 => "under a minute",
        < 90 => $"{minutes:0} min",
        _ => string.Create(CultureInfo.InvariantCulture, $"{minutes / 60:0.#} h"),
    };

    public static string Kind(OffenceKind kind) => kind switch
    {
        OffenceKind.MemoryLeak => "Memory kept growing",
        OffenceKind.HandleLeak => "Handles kept growing",
        OffenceKind.ConstantWriter => "Wrote constantly",
        OffenceKind.BackgroundCpu => "Busy in the background",
        OffenceKind.BackgroundGpu => "Kept the GPU busy in the background",
        OffenceKind.RestartLoop => "Kept starting and stopping",
        OffenceKind.Crash => "Crashed",
        OffenceKind.Hang => "Stopped responding",
        OffenceKind.UnusualUse => "Used far more than it usually does",
        OffenceKind.BackgroundBursts => "Repeated background bursts",
        _ => "Other faults",
    };

    public static string Decapitalise(string s) =>
        s.Length > 1 && char.IsUpper(s[0]) && char.IsLower(s[1]) && !s.Contains(".exe", StringComparison.OrdinalIgnoreCase)
        && (s.StartsWith("The ", StringComparison.Ordinal) || s.StartsWith("A ", StringComparison.Ordinal) || s.StartsWith("Background", StringComparison.Ordinal)
            || s.StartsWith("Memory", StringComparison.Ordinal) || s.StartsWith("Limited", StringComparison.Ordinal) || s.StartsWith("Video", StringComparison.Ordinal))
            ? char.ToLowerInvariant(s[0]) + s[1..] : s;
}
