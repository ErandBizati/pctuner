using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using PcTuner.Core;

namespace PcTuner.App;

/// <summary>
/// View models that are updated in place. Each row or card keeps its identity from sample to sample, which is
/// what lets the list animate a move instead of redrawing, and means only text that changed is laid out again.
/// </summary>
public abstract class Row : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

public sealed class DiskRow : Row
{
    private string _name = "", _activeText = "", _throughput = "";
    private double _active;

    public string Name { get => _name; set => Set(ref _name, value); }
    public double Active { get => _active; set => Set(ref _active, value); }
    public string ActiveText { get => _activeText; set => Set(ref _activeText, value); }
    public string Throughput { get => _throughput; set => Set(ref _throughput, value); }
}

public sealed class ProcessRow : Row
{
    private string _name = "", _cpu = "", _gpu = "", _memory = "", _vram = "", _hardFaults = "", _written = "";
    private double _bar;

    /// <summary>Rate at which the process is writing, through any handle (files, but also pipes and sockets).</summary>
    public string Written { get => _written; set => Set(ref _written, value); }

    public string Name { get => _name; set => Set(ref _name, value); }
    /// <summary>CPU use relative to the busiest listed process, 0-100, for the bar beside the number.</summary>
    public double Bar { get => _bar; set => Set(ref _bar, value); }
    public string Cpu { get => _cpu; set => Set(ref _cpu, value); }
    public string Gpu { get => _gpu; set => Set(ref _gpu, value); }
    public string Memory { get => _memory; set => Set(ref _memory, value); }
    public string Vram { get => _vram; set => Set(ref _vram, value); }
    public string HardFaults { get => _hardFaults; set => Set(ref _hardFaults, value); }
}

/// <summary>A program in the memory view, or one of its processes when the program is open.</summary>
public sealed class ProgramRow : Row
{
    private string _name = "", _count = "", _arrow = "", _commit = "", _ram = "", _change = "", _handles = "", _doing = "";
    private double _bar;

    public string Arrow { get => _arrow; private set => Set(ref _arrow, value); }
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Count { get => _count; private set => Set(ref _count, value); }
    public double Bar { get => _bar; private set => Set(ref _bar, value); }
    public string Commit { get => _commit; private set => Set(ref _commit, value); }
    public string Ram { get => _ram; private set => Set(ref _ram, value); }
    public string Change { get => _change; private set => Set(ref _change, value); }
    public string Handles { get => _handles; private set => Set(ref _handles, value); }
    public string Doing { get => _doing; private set => Set(ref _doing, value); }

    public void Update(ProgramUse use, double largest, bool open)
    {
        Arrow = use.Largest.Count > 0 ? (open ? "\uE70D" : "\uE76C") : "";
        Name = Core.Analysis.RuleContext.Short(use.Name);
        Count = use.Processes > 1 ? $"×{use.Processes}" : "";
        Bar = 100 * use.PrivateBytes / largest;
        Commit = MemoryText.Size(use.PrivateBytes);
        Ram = MemoryText.Size(use.WorkingSetBytes);
        Change = MemoryText.Change(use);
        Handles = use.Handles.ToString("N0");
        Doing = ProgramActivity.Describe(use);
    }
}

public sealed class PartRow : Row
{
    private string _name = "", _commit = "", _ram = "", _handles = "", _doing = "";

    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Commit { get => _commit; private set => Set(ref _commit, value); }
    public string Ram { get => _ram; private set => Set(ref _ram, value); }
    public string Handles { get => _handles; private set => Set(ref _handles, value); }
    public string Doing { get => _doing; private set => Set(ref _doing, value); }

    public void Update(ProcessPart part, ProgramUse program, string? role)
    {
        Name = role is null ? $"process {part.Pid}" : $"{role}  ({part.Pid})";
        Commit = MemoryText.Size(part.PrivateBytes);
        Ram = MemoryText.Size(part.WorkingSetBytes);
        Handles = part.Handles.ToString("N0");
        bool last = program.Largest[^1] == part;
        int more = program.Processes - program.Largest.Count;
        Doing = (part.CpuPercent >= 0.1 ? $"CPU {part.CpuPercent:0.0}%" : "")
                + (last && more > 0 ? $"{(part.CpuPercent >= 0.1 ? "   " : "")}and {more} smaller processes" : "");
    }
}

/// <summary>One thing that is not working properly, in the health view.</summary>
public sealed class IssueRow : Row
{
    private static Color Note => Scene.Look.Dim;
    private static Color Warning => Scene.Look.Warn;
    private static Color Critical => Scene.Look.Bad;

    private string _label = "", _title = "", _when = "", _detail = "", _near = "", _advice = "";
    private Color _color;

    public string Label { get => _label; private set => Set(ref _label, value); }
    public Color Color { get => _color; private set => Set(ref _color, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string When { get => _when; private set => Set(ref _when, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public string Near { get => _near; private set => Set(ref _near, value); }
    public string Advice { get => _advice; private set => Set(ref _advice, value); }
    public bool HasNear => Near.Length > 0;

    public void Update(Core.Health.HealthIssue issue, DateTimeOffset now)
    {
        (Label, Color) = issue.Severity switch
        {
            Severity.Critical => ("SERIOUS", Critical),
            Severity.Warning => ("NOT WORKING PROPERLY", Warning),
            _ => ("NOTED", Note),
        };
        Title = issue.Title;
        When = HealthText.When(issue, now);
        Detail = issue.Detail;
        Near = issue.Near.Length > 0 ? "Shortly before:  " + issue.Near : "";
        Advice = issue.Advice;
    }
}

/// <summary>Times and counts as the health view writes them.</summary>
public static class HealthText
{
    public static string When(Core.Health.HealthIssue issue, DateTimeOffset now)
    {
        string last = Moment(issue.LastSeen, now);
        if (issue.Count <= 1) return $"{last}  ·  {issue.Source}";
        return $"{issue.Count:N0} times  ·  last {last}  ·  first {Moment(issue.FirstSeen, now)}  ·  {issue.Source}";
    }

    /// <summary>"12:04" today, "yesterday 12:04", otherwise "24 Nov 12:04".</summary>
    public static string Moment(DateTimeOffset at, DateTimeOffset now)
    {
        var (day, today) = (at.ToLocalTime().Date, now.ToLocalTime().Date);
        string time = at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return day == today ? time
            : day == today.AddDays(-1) ? $"yesterday {time}"
            : at.ToLocalTime().ToString("d MMM ", System.Globalization.CultureInfo.InvariantCulture) + time;
    }
}

/// <summary>Sizes and changes as the memory view writes them.</summary>
public static class MemoryText
{
    public const long ChangeMin = 16L << 20; // smaller moves are noise in a program holding gigabytes

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.00} GB" : $"{bytes / 1048576.0:N0} MB";

    public static string Change(ProgramUse use)
    {
        if (use.ChangeMinutes <= 0) return "…";
        if (Math.Abs(use.ChangeBytes) < ChangeMin) return "steady";
        return $"{(use.ChangeBytes > 0 ? "+" : "−")}{Size(Math.Abs(use.ChangeBytes))}";
    }
}

public sealed class FindingRow : Row
{
    private static Color Info => Scene.Look.Info;
    private static Color Warning => Scene.Look.Warn;
    private static Color Critical => Scene.Look.Bad;

    private string _label = "", _title = "", _evidence = "", _advice = "";
    private Color _color;

    public string Label { get => _label; private set => Set(ref _label, value); }
    public Color Color { get => _color; private set => Set(ref _color, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Evidence { get => _evidence; private set => Set(ref _evidence, value); }
    public string Advice { get => _advice; private set => Set(ref _advice, value); }

    private System.Windows.Visibility _guide = System.Windows.Visibility.Collapsed;
    /// <summary>The finding's id, for the button that opens its step-by-step fix.</summary>
    public string Id { get; private set; } = "";
    /// <summary>Shown when there is a fix to follow along with for this finding.</summary>
    public System.Windows.Visibility GuideVisibility { get => _guide; private set => Set(ref _guide, value); }

    public void Update(Finding finding)
    {
        Id = finding.Id;
        GuideVisibility = Core.Guided.GuidedCatalog.Default.For(finding.Id) is null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        (Label, Color) = finding.Severity switch
        {
            Severity.Critical => ("CRITICAL", Critical),
            Severity.Warning => ("WARNING", Warning),
            _ => ("INFO", Info),
        };
        Title = finding.Title;
        Evidence = finding.Evidence;
        Advice = finding.Advice;
    }
}
