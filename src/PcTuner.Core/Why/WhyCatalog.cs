using System.Text.Json;
using PcTuner.Core.Guided;

namespace PcTuner.Core.Why;

/// <summary>A program PcTuner knows by its file name, with one plain line for each part it may show up on.</summary>
public sealed record KnownProgram
{
    public string Id { get; init; } = "";
    /// <summary>File names, as Windows lists them ("dwm.exe"); a * stands for any run of characters.</summary>
    public IReadOnlyList<string> Match { get; init; } = [];
    /// <summary>What to call it; "" to use the file name without ".exe".</summary>
    public string Label { get; init; } = "";
    /// <summary>What kind of program it is, for evidence lines and suggestions that hold for a whole kind ("browser").</summary>
    public string Family { get; init; } = "";
    public string Gpu { get; init; } = "";
    public string Cpu { get; init; } = "";
    public string Memory { get; init; } = "";

    public string For(string part) => part switch { "gpu" or "vram" => Gpu, "cpu" => Cpu, "memory" => Memory, _ => "" };
}

/// <summary>A line that follows from what was measured, for a program known or not.</summary>
public sealed record EvidenceLine
{
    public string Id { get; init; } = "";
    /// <summary>"gpu", "vram", "cpu" or "memory".</summary>
    public string Part { get; init; } = "";
    /// <summary>The graphics engine it needs, one of <see cref="GpuEngines.Keys"/>; "" for any.</summary>
    public string Engine { get; init; } = "";
    public string Family { get; init; } = "";
    /// <summary>"front" (the window in front), "background", "primary" (the app the analysis is centred on); "" for any.</summary>
    public string Focus { get; init; } = "";
    /// <summary>Said in addition to a known program's own line. Without it the line is only for programs that have none.</summary>
    public bool Adds { get; init; }
    /// <summary>What the line rests on, in a few words: "Windows reports the engine".</summary>
    public string Basis { get; init; } = "";
    public string Why { get; init; } = "";
}

/// <summary>Something a person can do, offered when the measurement it is tied to is there.</summary>
public sealed record SuggestionEntry
{
    public string Id { get; init; } = "";
    public string Part { get; init; } = "";
    public string Family { get; init; } = "";
    /// <summary>The id of one known program; "" for any in the family.</summary>
    public string Program { get; init; } = "";
    public string Engine { get; init; } = "";
    public string Focus { get; init; } = "";
    /// <summary>Offered only when the program's share is at least this: percent of the part, or of memory in use.</summary>
    public double MinShare { get; init; }
    /// <summary>True for a line that explains rather than asks for anything: it ranks below things that can be done.</summary>
    public bool Note { get; init; }
    public string Text { get; init; } = "";
    /// <summary>What to expect from it, stated modestly.</summary>
    public string Effect { get; init; } = "";
    /// <summary>A step-by-step fix to offer with it, by its id in the guided-fix catalog; "" for none.</summary>
    public string Fix { get; init; } = "";
    /// <summary>A Windows page to offer, by its id in <see cref="OpenTargets"/>; "" for none.</summary>
    public string Open { get; init; } = "";
}

/// <summary>
/// What PcTuner says about who is using a part and why, read from <c>why-catalog.json</c> inside the program.
/// It is a list of plain statements keyed by program name and by what was measured, not a diagnosis: a line
/// about a program says what that program is, and a line from evidence says what the evidence is.
/// </summary>
public sealed class WhyCatalog
{
    private sealed class Stored
    {
        public List<KnownProgram> Programs { get; set; } = [];
        public List<EvidenceLine> Evidence { get; set; } = [];
        public List<SuggestionEntry> Suggestions { get; set; } = [];
    }

    /// <summary>
    /// Words this catalog never uses, whoever writes the entry: no verdicts on programs, and none of the
    /// advice this project does not give (ending processes, registry edits, switching protection off).
    /// </summary>
    public static readonly string[] Banned =
    [
        "malicious", "virus", "malware", "junk", "bloat", "wasting", "waste", "useless", "unnecessary", "hog",
        "regedit", "registry", "taskkill", "end task", "end process", "kill ", "debloat",
        "disable defender", "turn off defender", "antivirus off", "disable uac",
    ];

    public static readonly string[] Parts = ["gpu", "vram", "cpu", "memory"];
    public static readonly string[] Focuses = ["front", "background", "primary"];
    public static readonly string[] Placeholders = ["label", "share", "processes", "count", "memory", "displays", "engine"];

    public IReadOnlyList<KnownProgram> Programs { get; }
    public IReadOnlyList<EvidenceLine> Evidence { get; }
    public IReadOnlyList<SuggestionEntry> Suggestions { get; }

    public WhyCatalog(IReadOnlyList<KnownProgram> programs, IReadOnlyList<EvidenceLine> evidence, IReadOnlyList<SuggestionEntry> suggestions) =>
        (Programs, Evidence, Suggestions) = (programs, evidence, suggestions);

    public static WhyCatalog Empty { get; } = new([], [], []);

    public static WhyCatalog Default { get; } = Load();

    private static WhyCatalog Load()
    {
        using var stream = typeof(WhyCatalog).Assembly.GetManifestResourceStream("PcTuner.Core.Why.why-catalog.json");
        if (stream is null) return Empty;
        using var reader = new StreamReader(stream);
        return LoadOrEmpty(reader.ReadToEnd());
    }

    /// <summary>
    /// The catalog as the program uses it. Text that cannot be read gives an empty catalog, and an entry that
    /// could not be used (no id, no text, a page that is not on the list) is left out: every program then
    /// gets the plain "PcTuner does not know this program" line and the panel still works. The shipped file is
    /// held to more than this by a test.
    /// </summary>
    public static WhyCatalog LoadOrEmpty(string json)
    {
        try
        {
            var all = Parse(json);
            var programs = all.Programs.Where(p => p is { Id.Length: > 0, Match: { Count: > 0 }, Label: not null, Family: not null, Gpu: not null, Cpu: not null, Memory: not null } && p.Match.All(m => m is { Length: > 0 })).ToList();
            var evidence = all.Evidence.Where(e => e is { Id.Length: > 0, Why.Length: > 0, Engine: not null, Family: not null, Focus: not null, Basis: not null } && Parts.Contains(e.Part)).ToList();
            var suggestions = all.Suggestions.Where(s => s is { Id.Length: > 0, Text.Length: > 0, Effect: not null, Family: not null, Program: not null, Engine: not null, Focus: not null, Fix: not null, Open: not null }
                && Parts.Contains(s.Part) && (s.Open.Length == 0 || OpenTargets.Find(s.Open) is not null)).ToList();
            int dropped = all.Programs.Count + all.Evidence.Count + all.Suggestions.Count - programs.Count - evidence.Count - suggestions.Count;
            if (dropped > 0) Log.Warn($"why catalog: {dropped} entries could not be used and are left out");
            return new WhyCatalog(programs, evidence, suggestions);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            Log.Warn($"why catalog: the list could not be read ({e.GetType().Name}); programs are described in general words only");
            return Empty;
        }
    }

    /// <summary>Reads a catalog from text in the file's format. Throws <see cref="JsonException"/> on text that is not one.</summary>
    public static WhyCatalog Parse(string json)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var stored = JsonSerializer.Deserialize<Stored>(json, options) ?? new Stored();
        return new WhyCatalog(
            [.. (stored.Programs ?? []).Where(p => p is not null)], [.. (stored.Evidence ?? []).Where(e => e is not null)], [.. (stored.Suggestions ?? []).Where(s => s is not null)]);
    }

    /// <summary>The known program a file name belongs to, or null.</summary>
    public KnownProgram? Find(string fileName)
    {
        foreach (var program in Programs)
            foreach (string pattern in program.Match)
                if (Matches(pattern, fileName)) return program;
        return null;
    }

    /// <summary>What to call a program: the catalog's name for it, or its file name without ".exe".</summary>
    public string Label(string fileName) => Find(fileName) is { Label.Length: > 0 } known ? known.Label : Analysis.RuleContext.Short(fileName);

    /// <summary>A short name for sentences that list several programs: the label without anything in brackets.</summary>
    public string ShortLabel(string fileName)
    {
        string label = Label(fileName);
        int bracket = label.IndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? label[..bracket] : label;
    }

    /// <summary>Whether a file name fits a pattern; case does not matter, and * stands for any run of characters.</summary>
    public static bool Matches(string pattern, string name)
    {
        int star = pattern.IndexOf('*');
        if (star < 0) return pattern.Equals(name, StringComparison.OrdinalIgnoreCase);
        string head = pattern[..star], tail = pattern[(star + 1)..];
        if (tail.Contains('*')) return false; // one star is all a file name needs
        return name.Length >= head.Length + tail.Length
               && name.StartsWith(head, StringComparison.OrdinalIgnoreCase) && name.EndsWith(tail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Everything wrong with the catalog, in words; empty when it is sound. Run by a test over the shipped
    /// file, so a contribution that breaks a rule fails the build and says which rule.
    /// </summary>
    public List<string> Problems(GuidedCatalog fixes)
    {
        var problems = new List<string>();
        foreach (var group in Programs.Select(p => p.Id).Concat(Evidence.Select(e => e.Id)).Concat(Suggestions.Select(s => s.Id)).GroupBy(id => id).Where(g => g.Count() > 1))
            problems.Add($"two entries share the id \"{group.Key}\"");

        var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var families = Programs.Select(p => p.Family).Where(f => f.Length > 0).ToHashSet();
        foreach (var program in Programs)
        {
            string at = $"program \"{program.Id}\"";
            if (!IsId(program.Id)) problems.Add($"{at}: the id must be lower-case words joined by hyphens");
            if (program.Match.Count == 0) problems.Add($"{at}: no file name to match");
            foreach (string pattern in program.Match)
            {
                if (pattern.Length == 0 || pattern.Contains('\\') || pattern.Contains('/') || pattern.Contains(':')) problems.Add($"{at}: \"{pattern}\" must be a file name, not a path");
                if (pattern.Count(c => c == '*') > 1 || pattern.Trim('*').Length < 3) problems.Add($"{at}: the pattern \"{pattern}\" is too loose (one * at most, and three other characters at least)");
                if (!claimed.TryAdd(pattern, program.Id)) problems.Add($"{at}: \"{pattern}\" already belongs to \"{claimed[pattern]}\"");
            }
            if (program.Gpu.Length + program.Cpu.Length + program.Memory.Length == 0) problems.Add($"{at}: no line for any part");
            foreach (string text in new[] { program.Label, program.Gpu, program.Cpu, program.Memory }) CheckText(at, text, problems);
        }

        foreach (var line in Evidence)
        {
            string at = $"evidence \"{line.Id}\"";
            if (!IsId(line.Id)) problems.Add($"{at}: the id must be lower-case words joined by hyphens");
            if (!Parts.Contains(line.Part)) problems.Add($"{at}: unknown part \"{line.Part}\" (known: {string.Join(", ", Parts)})");
            if (line.Engine.Length > 0 && !GpuEngines.Keys.Contains(line.Engine)) problems.Add($"{at}: unknown engine \"{line.Engine}\" (known: {string.Join(", ", GpuEngines.Keys)})");
            if (line.Engine.Length > 0 && line.Part != "gpu") problems.Add($"{at}: only a line for the graphics card can name an engine");
            if (line.Focus.Length > 0 && !Focuses.Contains(line.Focus)) problems.Add($"{at}: unknown focus \"{line.Focus}\" (known: {string.Join(", ", Focuses)})");
            if (line.Family.Length > 0 && !families.Contains(line.Family)) problems.Add($"{at}: no known program is of the family \"{line.Family}\"");
            if (line.Why.Length == 0) problems.Add($"{at}: no text");
            if (line.Basis.Length == 0) problems.Add($"{at}: no basis; say what the line rests on");
            CheckText(at, line.Why, problems);
            CheckText(at, line.Basis, problems);
        }
        // Whatever is measured, there must be something honest to say about a program nobody has described.
        foreach (string part in Parts)
            if (!Evidence.Any(e => e.Part == part && e.Engine.Length == 0 && e.Family.Length == 0 && e.Focus.Length == 0 && !e.Adds))
                problems.Add($"no general line for the part \"{part}\": a program PcTuner does not know would get none");

        foreach (var s in Suggestions)
        {
            string at = $"suggestion \"{s.Id}\"";
            if (!IsId(s.Id)) problems.Add($"{at}: the id must be lower-case words joined by hyphens");
            if (!Parts.Contains(s.Part)) problems.Add($"{at}: unknown part \"{s.Part}\"");
            if (s.Engine.Length > 0 && !GpuEngines.Keys.Contains(s.Engine)) problems.Add($"{at}: unknown engine \"{s.Engine}\"");
            if (s.Focus.Length > 0 && !Focuses.Contains(s.Focus)) problems.Add($"{at}: unknown focus \"{s.Focus}\"");
            if (s.Family.Length > 0 && !families.Contains(s.Family)) problems.Add($"{at}: no known program is of the family \"{s.Family}\"");
            if (s.Program.Length > 0 && !Programs.Any(p => p.Id == s.Program)) problems.Add($"{at}: no known program has the id \"{s.Program}\"");
            if (s.Family.Length + s.Program.Length + s.Engine.Length == 0) problems.Add($"{at}: tied to nothing measured (a family, a program or an engine)");
            if (s.MinShare <= 0) problems.Add($"{at}: minShare must be above zero, so that it is offered only when there is something to gain");
            if (s.Text.Length == 0) problems.Add($"{at}: no text");
            if (s.Effect.Length == 0) problems.Add($"{at}: no effect; say modestly what to expect");
            if (s.Open.Length > 0 && OpenTargets.Find(s.Open) is null) problems.Add($"{at}: unknown page \"{s.Open}\" (known: {string.Join(", ", OpenTargets.All.Select(t => t.Id))})");
            if (s.Fix.Length > 0 && fixes.Find(s.Fix) is null) problems.Add($"{at}: no step-by-step fix has the id \"{s.Fix}\"");
            CheckText(at, s.Text, problems);
            CheckText(at, s.Effect, problems);
        }
        return problems;
    }

    private static void CheckText(string at, string text, List<string> problems)
    {
        foreach (string word in Banned)
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) problems.Add($"{at}: \"{word.Trim()}\" is a word or advice PcTuner does not use");
        for (int open = text.IndexOf('{'); open >= 0; open = text.IndexOf('{', open + 1))
        {
            int close = text.IndexOf('}', open);
            string name = close < 0 ? text[(open + 1)..] : text[(open + 1)..close];
            if (close < 0 || !Placeholders.Contains(name)) problems.Add($"{at}: unknown placeholder \"{{{name}}}\" (known: {string.Join(", ", Placeholders)})");
        }
    }

    private static bool IsId(string id) => id.Length > 0 && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') && id[0] != '-' && id[^1] != '-';
}
