using System.Text.Json;

namespace PcTuner.Core.Guided;

/// <summary>
/// A fix someone can follow along with: an ordered list of things they do themselves, least disruptive first,
/// and a check that reads the live signal again after each one. PcTuner performs none of the steps. A step
/// may name a Windows page to open (from <see cref="OpenTargets"/>, a fixed list) and nothing else.
/// </summary>
public sealed record GuidedFix
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>The findings this is offered for, by their ids.</summary>
    public IReadOnlyList<string> Findings { get; init; } = [];
    /// <summary>
    /// When set, the fix can also be started by hand, under this question ("Sound not working?"): for a
    /// problem the person notices and PcTuner did not flag.
    /// </summary>
    public string Offer { get; init; } = "";
    public string Intro { get; init; } = "";
    /// <summary>Which check tells whether the problem is gone; one of <see cref="GuidedChecks.Ids"/>.</summary>
    public string Check { get; init; } = "";
    public IReadOnlyList<GuidedStep> Steps { get; init; } = [];
    /// <summary>What to do when every step was tried and the check still says it is happening.</summary>
    public string IfNothingHelped { get; init; } = "";
}

public sealed record GuidedStep
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>The instruction, for the person to carry out.</summary>
    public string Do { get; init; } = "";
    /// <summary>A Windows page the step can open, by its id in <see cref="OpenTargets"/>; "" for none.</summary>
    public string Open { get; init; } = "";
    /// <summary>The step needs administrator rights. PcTuner has no elevated path, so it only describes such a step.</summary>
    public bool NeedsAdministrator { get; init; }
    /// <summary>What it says about the cause when this step is the one that keeps fixing it.</summary>
    public string PointsTo { get; init; } = "";
}

/// <summary>The guided fixes that ship with PcTuner, read from <c>guided-fixes.json</c> inside the program.</summary>
public sealed class GuidedCatalog
{
    private sealed class Stored
    {
        public List<GuidedFix> Fixes { get; set; } = [];
    }

    // Advice this project does not give, whoever writes the entry: no registry edits, no ending of
    // processes, no "debloating", no switching protection off, and no verdicts on programs.
    private static readonly string[] Banned =
    [
        "regedit", "registry", "debloat", "taskkill", "end task", "end process", "kill ", "malicious", "virus",
        "disable defender", "turn off defender", "antivirus off", "disable uac", "safe mode", "format ",
    ];

    public IReadOnlyList<GuidedFix> Fixes { get; }

    public GuidedCatalog(IReadOnlyList<GuidedFix> fixes) => Fixes = fixes;

    /// <summary>The fix offered for a finding, or null when there is none.</summary>
    public GuidedFix? For(string findingId) => Fixes.FirstOrDefault(f => f.Findings.Contains(findingId));

    public GuidedFix? Find(string id) => Fixes.FirstOrDefault(f => f.Id == id);

    /// <summary>The fixes that can be started by hand.</summary>
    public IEnumerable<GuidedFix> Offered => Fixes.Where(f => f.Offer.Length > 0);

    public static GuidedCatalog Default { get; } = Load();

    private static GuidedCatalog Load()
    {
        using var stream = typeof(GuidedCatalog).Assembly.GetManifestResourceStream("PcTuner.Core.Guided.guided-fixes.json");
        if (stream is null) return new GuidedCatalog([]);
        using var reader = new StreamReader(stream);
        return LoadOrEmpty(reader.ReadToEnd());
    }

    /// <summary>
    /// The catalog as the program uses it: text that cannot be read gives an empty catalog (no fix is offered,
    /// and the dashboard runs as before), and a fix that could not be walked (no steps, a check that does not
    /// exist, a page that is not on the list) is left out. The shipped file is held to more than this by a
    /// test; this is so that a mistake in it can never take the dashboard down with it.
    /// </summary>
    public static GuidedCatalog LoadOrEmpty(string json)
    {
        try
        {
            var all = Parse(json);
            var usable = all.Fixes.Where(Walkable).GroupBy(f => f.Id).Select(g => g.First()).ToList();
            if (usable.Count != all.Fixes.Count) Log.Warn($"guided fixes: {all.Fixes.Count - usable.Count} of {all.Fixes.Count} could not be used and are left out");
            return new GuidedCatalog(usable);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            Log.Warn($"guided fixes: the list could not be read ({e.GetType().Name}); no step-by-step fix is offered");
            return new GuidedCatalog([]);
        }
    }

    private static bool Walkable(GuidedFix fix) =>
        fix is { Id: not null, Title: not null, Intro: not null, Offer: not null, Check: not null, IfNothingHelped: not null, Findings: not null, Steps: { Count: > 0 } }
        && IsId(fix.Id) && GuidedChecks.Ids.Contains(fix.Check) && fix.Findings.All(f => f is not null)
        && fix.Steps.All(s => s is { Id: not null, Title: { Length: > 0 }, Do: { Length: > 0 }, Open: not null, PointsTo: not null } && (s.Open.Length == 0 || OpenTargets.Find(s.Open) is not null));

    /// <summary>Reads a catalog from text in the file's format. Throws <see cref="JsonException"/> on text that is not one.</summary>
    public static GuidedCatalog Parse(string json)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var stored = JsonSerializer.Deserialize<Stored>(json, options) ?? new Stored();
        return new GuidedCatalog([.. (stored.Fixes ?? []).Where(f => f is not null)]);
    }

    /// <summary>
    /// Everything wrong with the catalog, in words; empty when it is sound. Run by a test over the shipped
    /// file, so a contribution that breaks a rule fails the build and says which rule.
    /// </summary>
    /// <param name="knownFindings">The ids of the findings the rules can raise.</param>
    public List<string> Problems(IReadOnlyCollection<string> knownFindings)
    {
        var problems = new List<string>();
        var claimed = new Dictionary<string, string>();
        foreach (var group in Fixes.GroupBy(f => f.Id).Where(g => g.Count() > 1)) problems.Add($"two fixes share the id \"{group.Key}\"");

        foreach (var fix in Fixes)
        {
            string at = $"fix \"{fix.Id}\"";
            if (!IsId(fix.Id)) problems.Add($"{at}: the id must be lower-case words joined by hyphens");
            if (fix.Title.Length == 0) problems.Add($"{at}: no title");
            if (fix.Intro.Length == 0) problems.Add($"{at}: no intro");
            if (fix.IfNothingHelped.Length == 0) problems.Add($"{at}: no ifNothingHelped");
            if (!GuidedChecks.Ids.Contains(fix.Check)) problems.Add($"{at}: unknown check \"{fix.Check}\" (known: {string.Join(", ", GuidedChecks.Ids)})");
            if (fix.Findings.Count == 0 && fix.Offer.Length == 0) problems.Add($"{at}: neither a finding nor an offer, so it could never be started");
            if (fix.Steps.Count == 0) problems.Add($"{at}: no steps");
            foreach (string finding in fix.Findings)
            {
                if (!knownFindings.Contains(finding)) problems.Add($"{at}: no rule raises a finding called \"{finding}\"");
                if (!claimed.TryAdd(finding, fix.Id)) problems.Add($"{at}: the finding \"{finding}\" already belongs to \"{claimed[finding]}\"");
            }
            foreach (var group in fix.Steps.GroupBy(s => s.Id).Where(g => g.Count() > 1)) problems.Add($"{at}: two steps share the id \"{group.Key}\"");

            bool elevated = false;
            foreach (var step in fix.Steps)
            {
                string where = $"{at}, step \"{step.Id}\"";
                if (!IsId(step.Id)) problems.Add($"{where}: the id must be lower-case words joined by hyphens");
                if (step.Title.Length == 0) problems.Add($"{where}: no title");
                if (step.Do.Length == 0) problems.Add($"{where}: no instruction");
                if (step.Open.Length > 0 && OpenTargets.Find(step.Open) is null) problems.Add($"{where}: unknown page \"{step.Open}\" (known: {string.Join(", ", OpenTargets.All.Select(t => t.Id))})");
                // The order is least disruptive first, and anything needing administrator rights is the most.
                if (elevated && !step.NeedsAdministrator) problems.Add($"{where}: comes after a step that needs administrator rights; those go last");
                elevated |= step.NeedsAdministrator;
                if (step.NeedsAdministrator && !step.Do.Contains("only describes", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{where}: a step that needs administrator rights must say that PcTuner only describes it");
            }

            foreach (string text in new[] { fix.Title, fix.Intro, fix.IfNothingHelped, fix.Offer }.Concat(fix.Steps.SelectMany(s => new[] { s.Title, s.Do, s.PointsTo })))
                foreach (string word in Banned)
                    if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) problems.Add($"{at}: \"{word.Trim()}\" is advice PcTuner does not give");
        }
        return problems;
    }

    private static bool IsId(string id) => id.Length > 0 && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') && id[0] != '-' && id[^1] != '-';
}

/// <summary>
/// The Windows pages a step may open. A fixed list in the program, never text from a file: a catalog entry
/// names one by id, so nothing in the catalog can make PcTuner start anything else. Opening a page changes
/// nothing; what happens on the page is the person's doing.
/// </summary>
public sealed record OpenTarget(string Id, string Label, string Uri, string Program = "", string Arguments = "")
{
    /// <summary>True when it is a Settings page; false when it is a program in the Windows system folder.</summary>
    public bool IsSettingsPage => Uri.Length > 0;
}

public static class OpenTargets
{
    public static IReadOnlyList<OpenTarget> All { get; } =
    [
        new("sound-settings", "Open Sound settings", "ms-settings:sound"),
        new("volume-mixer", "Open the volume mixer", "ms-settings:apps-volume"),
        new("sound-control-panel", "Open the Sound control panel", "", "control.exe", "mmsys.cpl"),
        new("bluetooth", "Open Bluetooth settings", "ms-settings:bluetooth"),
        new("device-manager", "Open Device Manager", "", "mmc.exe", "devmgmt.msc"),
        new("services", "Open Services", "", "mmc.exe", "services.msc"),
        new("power-options", "Open Power Options", "", "control.exe", "powercfg.cpl"),
        new("power-settings", "Open Power settings", "ms-settings:powersleep"),
        new("display-advanced", "Open Advanced display", "ms-settings:display-advanced"),
        new("startup-apps", "Open Startup apps", "ms-settings:startupapps"),
    ];

    public static OpenTarget? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// What starting the page means: the file to start and its arguments. A Settings page is its
    /// <c>ms-settings:</c> address; anything else is a program by its full path in the Windows system folder,
    /// so a file of the same name elsewhere can never be started instead.
    /// </summary>
    /// <remarks>
    /// The console or control-panel file the program is given is named by its full path in the system folder
    /// as well: left as a bare name, the program would look for it in the folder it was started from first.
    /// </remarks>
    public static (string File, string Arguments) Command(OpenTarget target, string systemFolder) =>
        target.IsSettingsPage ? (target.Uri, "")
        : (Path.Combine(systemFolder, target.Program), target.Arguments.Length == 0 ? "" : $"\"{Path.Combine(systemFolder, target.Arguments)}\"");

    /// <summary>Opens the page. Returns false, with nothing started, when the id is unknown or Windows refuses.</summary>
    public static bool Open(string id)
    {
        if (Find(id) is not { } target) return false;
        var (file, arguments) = Command(target, Environment.SystemDirectory);
        try
        {
            using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true, WorkingDirectory = target.IsSettingsPage ? "" : Environment.SystemDirectory,
            });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Warn($"guided fix: the page \"{id}\" could not be opened ({e.GetType().Name})");
            return false;
        }
    }
}
