using System.Text.Json;
using System.Text.RegularExpressions;
using PcTuner.Core.Store;

namespace PcTuner.Core.Health;

/// <summary>
/// The notebook: every fault seen, how often and when, kept across restarts in
/// <c>%LOCALAPPDATA%\PcTuner\health.json</c>. Nothing in it leaves the PC. Safe to use from several threads.
/// </summary>
public sealed class HealthJournal
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(45);
    public static readonly TimeSpan NearWindow = TimeSpan.FromMinutes(5);
    /// <summary>Sightings closer together than this are one occasion: a burst must not read as a pattern.</summary>
    public static readonly TimeSpan OccasionGap = TimeSpan.FromHours(1);
    /// <summary>How many days of per-day counts each entry keeps.</summary>
    public const int DaysKept = 30;
    /// <summary>Two issues are said to have been "seen together" only from this many separate occasions.</summary>
    public const int TogetherNeeded = 3;
    /// <summary>The most pairs of issues whose meetings are remembered; the stalest is dropped first.</summary>
    public const int MaxPairs = 400;
    /// <summary>The layout of health.json this build writes.</summary>
    public const int Schema = 1;

    private const int MaxIssues = 300;
    private const int RecentTimes = 12;
    private const int PairTimes = 6;
    private const int LatestKept = 2000;

    private sealed class Stored
    {
        public Dictionary<string, DateTimeOffset> ReadUntil { get; set; } = [];
        public List<HealthIssue> Issues { get; set; } = [];
        public List<Pair> Together { get; set; } = [];
    }

    /// <summary>Two issues that were seen within <see cref="NearWindow"/> of each other, and on how many occasions.</summary>
    private sealed class Pair
    {
        public string A { get; set; } = "";
        public string B { get; set; } = "";
        public int Count { get; set; }
        /// <summary>The latest few occasions, newest first, so a burst is not counted again and stale pairs can be dropped.</summary>
        public List<DateTimeOffset> Times { get; set; } = [];
    }

    // The layout from before the file had an envelope: plain JSON, numbers for enums.
    private static readonly JsonSerializerOptions OldJson = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly Dictionary<string, HealthIssue> _issues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pair> _pairs = new(StringComparer.OrdinalIgnoreCase);
    // What really happened lately, whichever log it came from. The logs are read one after the other, so two
    // things that happened a minute apart can arrive hours of reading apart; this is where they meet.
    private readonly Queue<(string Id, DateTimeOffset At)> _latest = new();
    private readonly SafeFile<Stored>? _file;
    private bool _changed;
    private bool _subscriberFailed;

    // How far each event log has been read, so a restart neither repeats nor misses an event. One mark per
    // log: they are read one after the other, and a shared mark would skip what arrived in between.
    private readonly Dictionary<string, DateTimeOffset> _readUntil = [];

    /// <summary>Grows whenever anything changes, so a reader can tell whether it is up to date.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Raised for every sighting of something that happened (a count above zero) and is not a note, after it
    /// is in the notebook. The sighting handed over has its detail already free of account names and its
    /// program as a file name. It is raised on the caller's thread, outside the notebook's lock; a subscriber
    /// that throws is logged and does not stop the notebook or the other subscribers.
    /// </summary>
    public event Action<Sighting>? Added;

    public HealthJournal(string? path = null)
    {
        if (path is null) return;
        _file = new SafeFile<Stored>(path, Schema);

        // A file from before the envelope is not damaged, it is old. It has to be recognised here: SafeFile
        // would find no checksum in it and set it aside.
        var stored = ReadOldFormat(path);
        if (stored is not null)
        {
            // The next save writes the new layout, and the swap leaves this file behind as health.json.bak,
            // but only until the save after that. An older build cannot read the new layout, so one copy of
            // the old file is kept under a name nothing rotates, for going back.
            try
            {
                string keep = path + ".old-layout";
                if (!File.Exists(keep)) File.Copy(path, keep);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"the old health journal could not be copied aside: {e.Message}");
            }
            _changed = true;
            Log.Info("the health journal is in the layout from before; it will be saved in the new one and the old file kept as a .bak");
        }
        else
        {
            // Just after that first save the backup is still the old file. If the main file is then lost,
            // SafeFile cannot use such a backup, so it is read here first.
            var oldBackup = ReadOldFormat(path + ".bak");
            stored = _file.Load();
            if (stored is null && oldBackup is not null)
            {
                stored = oldBackup;
                _changed = true;
            }
        }
        if (stored is null) return; // none, or damaged: what the logs still hold will be read again

        foreach (var (log, at) in stored.ReadUntil ?? []) _readUntil[log] = at;
        foreach (var issue in (stored.Issues ?? []).Where(i => i is { Id.Length: > 0 }))
        {
            issue.Recent ??= [];
            issue.Days ??= [];
            issue.Program = FileName(issue.Program ?? "");
            // Entries from before occasions were counted: the times still on record are the best estimate.
            if (issue.Occasions <= 0 && issue.Count > 0) issue.Occasions = Math.Max(1, Occasions(issue.Recent));
            _issues[issue.Id] = issue;
        }
        foreach (var pair in (stored.Together ?? []).Where(p => p is { A.Length: > 0, B.Length: > 0, Count: > 0, Times.Count: > 0 }).Take(MaxPairs))
            _pairs[Key(pair.A, pair.B)] = pair;
    }

    public static string DefaultPath => DataFolder.PathOf("health.json");

    /// <summary>The file's contents if it is in the layout from before the envelope; null for anything else.</summary>
    private static Stored? ReadOldFormat(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] bytes = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            bool envelope = root.TryGetProperty("schema", out _) || root.TryGetProperty("sha256", out _);
            bool old = root.TryGetProperty("issues", out _) || root.TryGetProperty("readUntil", out _);
            return envelope || !old ? null : JsonSerializer.Deserialize<Stored>(bytes, OldJson);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null; // not readable as the old layout: SafeFile decides what it is
        }
    }

    public DateTimeOffset? ReadUntil(string log)
    {
        lock (_gate) return _readUntil.TryGetValue(log, out var at) ? at : null;
    }

    public void MarkRead(string log, DateTimeOffset until)
    {
        lock (_gate)
        {
            if (_readUntil.TryGetValue(log, out var had) && had == until) return;
            _readUntil[log] = until;
            _changed = true;
        }
    }

    public bool Has(string id)
    {
        lock (_gate) return _issues.ContainsKey(id);
    }

    /// <summary>How many times an issue happened on each day on record. Empty when it is not known.</summary>
    public IReadOnlyDictionary<DateOnly, int> Days(string id)
    {
        lock (_gate)
        {
            var days = new Dictionary<DateOnly, int>();
            if (!_issues.TryGetValue(id, out var issue)) return days;
            foreach (var (day, count) in issue.Days)
                if (DateOnly.TryParseExact(day, DayFormat, out var date)) days[date] = count;
            return days;
        }
    }

    /// <summary>How many pairs of issues are being followed for "seen together". Never above <see cref="MaxPairs"/>.</summary>
    public int PairsFollowed
    {
        get { lock (_gate) return _pairs.Count; }
    }

    public void Add(Sighting s)
    {
        Sighting? tell = null;
        lock (_gate)
        {
            string program = FileName(s.Program);
            // A standing condition is re-reported with a count of zero while it lasts. That is not it
            // happening again, so it does not count towards days, occasions or what it was seen together with.
            bool happened = s.Count > 0;

            if (!_issues.TryGetValue(s.Id, out var issue))
                _issues[s.Id] = issue = new HealthIssue { Id = s.Id, FirstSeen = s.At };

            if (happened)
            {
                if (!issue.Recent.Exists(t => (t - s.At).Duration() < OccasionGap)) issue.Occasions++;
                string day = s.At.Date.ToString(DayFormat, System.Globalization.CultureInfo.InvariantCulture);
                issue.Days[day] = issue.Days.GetValueOrDefault(day) + s.Count;
                foreach (string old in issue.Days.Keys.OrderDescending(StringComparer.Ordinal).Skip(DaysKept).ToList()) issue.Days.Remove(old);
            }

            issue.Count += s.Count;
            if (s.At < issue.FirstSeen) issue.FirstSeen = s.At;
            issue.Recent.Add(s.At);
            issue.Recent = [.. issue.Recent.Distinct().OrderDescending().Take(RecentTimes)];

            if (happened) Meet(s);

            // Logs are read oldest first, but not across two logs: only the newest sighting sets what is shown.
            if (s.At >= issue.LastSeen)
            {
                issue.LastSeen = s.At;
                issue.Severity = s.Severity;
                issue.Title = s.Title;
                issue.Detail = Scrub(s.Detail);
                issue.Advice = s.Advice;
                issue.Source = s.Source;
                issue.IsNote = s.IsNote;
                issue.Program = program;
                issue.Offence = s.Offence;
                if (!s.IsNote) issue.Near = Nearby(s);
            }
            _changed = true;
            Version++;

            if (happened && !s.IsNote) tell = s with { Detail = Scrub(s.Detail), Program = program };
        }
        if (tell is not null) Tell(tell);
    }

    /// <summary>Outside the lock, one subscriber at a time, so that one failing neither blocks nor breaks anything.</summary>
    private void Tell(Sighting s)
    {
        var subscribers = Added;
        if (subscribers is null) return;
        foreach (var subscriber in subscribers.GetInvocationList().Cast<Action<Sighting>>())
        {
            try
            {
                subscriber(s);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_subscriberFailed) continue; // said once; a subscriber that fails every time would fill the log
                _subscriberFailed = true;
                Log.Error("something listening to the health journal failed; the journal carries on", e);
            }
        }
    }

    // --- seen together ---

    private static string Key(string a, string b) =>
        string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? $"{a}\n{b}" : $"{b}\n{a}";

    /// <summary>Notes which other issues happened within the window of this one, either side, once per occasion.</summary>
    private void Meet(Sighting s)
    {
        var others = _latest.Where(x => (x.At - s.At).Duration() <= NearWindow && !x.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string other in others)
        {
            string key = Key(s.Id, other);
            if (!_pairs.TryGetValue(key, out var pair))
            {
                // Full: the pair that last met longest ago makes room.
                if (_pairs.Count >= MaxPairs) _pairs.Remove(_pairs.MinBy(p => p.Value.Times.Count > 0 ? p.Value.Times[0] : default).Key);
                _pairs[key] = pair = new Pair { A = s.Id, B = other };
            }
            // Twenty crashes in ten minutes beside one driver reset are one meeting, not twenty.
            if (pair.Times.Exists(t => (t - s.At).Duration() < OccasionGap)) continue;
            pair.Count++;
            pair.Times.Add(s.At);
            pair.Times = [.. pair.Times.OrderDescending().Take(PairTimes)];
        }

        _latest.Enqueue((s.Id, s.At));
        while (_latest.Count > LatestKept) _latest.Dequeue();
    }

    /// <summary>
    /// On how many separate occasions two issues were seen within the window of each other, or 0 when that is
    /// too few to mention. It is never more than the occasions either has had, and has to be at least half of
    /// what the rarer one has had: something that is there most of the time meets everything by chance.
    /// </summary>
    private int Together(HealthIssue a, HealthIssue b)
    {
        if (!_pairs.TryGetValue(Key(a.Id, b.Id), out var pair)) return 0;
        int rarer = Math.Min(Math.Max(1, a.Occasions), Math.Max(1, b.Occasions));
        int n = Math.Min(pair.Count, rarer);
        return n >= TogetherNeeded && n * 2 >= rarer ? n : 0;
    }

    private static int Occasions(List<DateTimeOffset> times)
    {
        int n = 0;
        DateTimeOffset? last = null;
        foreach (var t in times.Order())
        {
            if (last is null || t - last.Value >= OccasionGap) n++;
            last = t;
        }
        return n;
    }

    /// <summary>
    /// What else was noted in the minutes before a fault, and whether the two have been seen close together
    /// before. Order in time is all it claims.
    /// </summary>
    private string Nearby(Sighting s)
    {
        if (!_issues.TryGetValue(s.Id, out var self)) return "";
        var near = _issues.Values
            .Where(i => !i.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase))
            .SelectMany(i => i.Recent.Where(t => t <= s.At && s.At - t <= NearWindow).Take(1).Select(t => (Issue: i, At: t, Together: Together(self, i))))
            .OrderByDescending(x => x.Together).ThenByDescending(x => x.Issue.IsNote).ThenByDescending(x => x.At)
            .Take(2)
            .Select(x => $"{Ago(s.At - x.At)} earlier: {Decapitalise(x.Issue.Title)}" + (x.Together > 0 ? $" (seen together {x.Together} times)" : ""));
        return string.Join("; ", near);
    }

    private static string Ago(TimeSpan t) => t.TotalSeconds < 90 ? $"{Math.Max(1, t.TotalSeconds):0} s" : $"{t.TotalMinutes:0} min";

    // Only the opening word of a sentence loses its capital; a program's name keeps it.
    private static string Decapitalise(string s) =>
        s.StartsWith("The ", StringComparison.Ordinal) || s.StartsWith("A ", StringComparison.Ordinal) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    // --- what is not kept ---

    private const string DayFormat = "yyyy-MM-dd";
    private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    /// <summary>
    /// Takes account names out of what is kept and shown: people put screenshots of things like this online.
    /// </summary>
    public static string Scrub(string text) => Scrub(text, Environment.UserName, Environment.MachineName);

    /// <summary>
    /// The same, for a given account and PC name. Mail addresses, the user's folder, account numbers (SIDs),
    /// and the two names wherever they stand as a word of their own. The shape "NAME\name" alone is not
    /// treated as an account: device names such as \Device\Harddisk1\DR1 have it too.
    /// </summary>
    public static string Scrub(string text, string user, string machine)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        text = Regex.Replace(text, @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", "(account)");
        // The folder's name may hold spaces, so it runs to the next backslash; with none, to the next space.
        text = Regex.Replace(text, @"[A-Za-z]:\\Users\\(?:[^\\/:*?""<>|\r\n]+(?=\\)|[^\\/:*?""<>|\s]+)", "(user folder)", Plain);
        text = Regex.Replace(text, @"\bS-1-5-21(?:-\d+){3,}", "(account)", Plain);
        // The PC's name first: it often has the account's name inside it.
        if (machine is { Length: >= 3 }) text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(machine)}(?!\w)", "(this PC)", Plain);
        // Not where it is a program's name: an account called "steam" must not blank out steam.exe.
        if (user is { Length: >= 3 }) text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(user)}(?!\w)(?!\.(?:exe|dll|sys)\b)", "(account)", Plain);
        return text.Replace(@"(this PC)\(account)", "(account)", StringComparison.Ordinal);
    }

    /// <summary>A program as its file name only. A path would name the user's folders.</summary>
    private static string FileName(string program)
    {
        if (string.IsNullOrWhiteSpace(program)) return "";
        string trimmed = program.Trim().Trim('"');
        int cut = trimmed.LastIndexOfAny(['\\', '/']);
        return cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
    }

    /// <summary>The problems, the most serious and the most recent first. Notes are left out.</summary>
    public List<HealthIssue> Problems(DateTimeOffset now)
    {
        lock (_gate)
        {
            return [.. _issues.Values.Where(i => !i.IsNote)
                .OrderByDescending(i => i.IsRecentAt(now))
                .ThenByDescending(i => i.IsRecentAt(now) ? i.Severity : Severity.Info)
                .ThenByDescending(i => i.LastSeen)
                .Select(Copy)];
        }
    }

    /// <summary>Writes the notebook if anything changed. A failure is logged and tried again next time.</summary>
    public void Save(DateTimeOffset now)
    {
        Stored stored;
        lock (_gate)
        {
            foreach (var old in _issues.Where(i => now - i.Value.LastSeen > Keep).Select(i => i.Key).ToList())
            {
                _issues.Remove(old);
                _changed = true;
            }
            foreach (var extra in _issues.Values.OrderByDescending(i => i.LastSeen).Skip(MaxIssues).ToList()) _issues.Remove(extra.Id);
            // A meeting is only worth remembering while both issues are, and for as long as they are.
            foreach (var gone in _pairs.Where(p => !_issues.ContainsKey(p.Value.A) || !_issues.ContainsKey(p.Value.B)
                                                   || p.Value.Times.Count == 0 || now - p.Value.Times[0] > Keep).Select(p => p.Key).ToList())
                _pairs.Remove(gone);

            if (_file is null || !_changed) return;
            _changed = false;
            // Written by a newer build: SafeFile will not save over it, and asking every second would not help.
            if (_file.Newer) return;
            // Copies, because the writing happens outside the lock while sightings keep arriving.
            stored = new Stored
            {
                ReadUntil = new(_readUntil),
                Issues = [.. _issues.Values.Select(Copy)],
                Together = [.. _pairs.Values.Select(p => new Pair { A = p.A, B = p.B, Count = p.Count, Times = [.. p.Times] })],
            };
        }

        // SafeFile writes beside the old file and swaps it in, so a crash part-way leaves the old one whole.
        if (!_file.Save(stored, now))
        {
            lock (_gate) _changed = true;
        }
    }

    private static HealthIssue Copy(HealthIssue i) => new()
    {
        Id = i.Id, Severity = i.Severity, Title = i.Title, Detail = i.Detail, Advice = i.Advice, Source = i.Source,
        FirstSeen = i.FirstSeen, LastSeen = i.LastSeen, Count = i.Count, Recent = [.. i.Recent], Near = i.Near, IsNote = i.IsNote,
        Program = i.Program, Offence = i.Offence, Days = new(i.Days), Occasions = i.Occasions,
    };
}
