namespace PcTuner.Core.Metrics;

/// <summary>
/// Finds metrics from what someone types: "gpu temp", "chrome mem", "ram", "page file", "cpu.core.3".
///
/// The text is cut into words. A metric is a result only if EVERY word finds something in it (its id, name,
/// keywords or group), so "chrome mem" does not return the PC's memory and "gpu temp" does not return the
/// processor's temperature. A word may be the start of what it matches ("mem" finds "memory"), but not a
/// piece from its middle: "ram" must not find "frames" and "programs". Results are ordered by how well the
/// words fit, and metrics that fit equally keep the order they came in.
///
/// Pure: no clock, no culture, no state.
/// </summary>
public static class MetricSearch
{
    public const int MaxResults = 50;
    /// <summary>Typed text longer than this is cut; nobody searches with a paragraph, and the text is not ours.</summary>
    public const int MaxTextLength = 64;
    public const int MaxWords = 6;

    // How much each kind of match is worth. An id part outranks a name word, which outranks a keyword, so
    // "cpu" puts cpu.total above a metric that only mentions the processor in its keywords.
    private const int WholeId = 200, IdStart = 100, NameStart = 50, Phrase = 15;
    private const int IdPart = 40, IdPartStart = 30, NameWord = 35, NameWordStart = 25, Keyword = 30, KeywordStart = 20;
    private const int GroupWord = 12, GroupWordStart = 10;

    public static List<MetricInfo> Search(string? text, IEnumerable<MetricInfo>? all, int limit)
    {
        var found = new List<MetricInfo>();
        if (all is null) return found;
        limit = Math.Clamp(limit, 1, MaxResults);

        string typed = (text ?? "").Trim();
        if (typed.Length > MaxTextLength) typed = typed[..MaxTextLength];
        typed = typed.ToLowerInvariant();
        var words = Words(typed);
        if (words.Count > MaxWords) words.RemoveRange(MaxWords, words.Count - MaxWords);

        // Nothing typed yet: show the start of the list, so an empty search box is not an empty screen.
        if (words.Count == 0)
        {
            foreach (var metric in all)
            {
                if (metric is null) continue;
                found.Add(metric);
                if (found.Count == limit) break;
            }
            return found;
        }

        var scored = new List<(MetricInfo Metric, int Score, int Order)>();
        int order = 0;
        foreach (var metric in all)
        {
            if (metric is null) continue;
            int score = Score(metric, typed, words);
            if (score > 0) scored.Add((metric, score, order));
            order++;
        }
        scored.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        for (int i = 0; i < scored.Count && i < limit; i++) found.Add(scored[i].Metric);
        return found;
    }

    /// <summary>0 when some word finds nothing; otherwise the better the fit, the higher.</summary>
    private static int Score(MetricInfo metric, string typed, List<string> words)
    {
        string id = (metric.Id ?? "").ToLowerInvariant();
        string name = (metric.Name ?? "").ToLowerInvariant();
        string keywords = (metric.Keywords ?? "").ToLowerInvariant();
        string group = (metric.Group ?? "").ToLowerInvariant();
        var idParts = Words(id);
        var nameWords = Words(name);
        var keywordWords = Words(keywords);
        var groupWords = Words(group);

        int total = 0;
        foreach (string word in words)
        {
            int best = Math.Max(
                Math.Max(Best(idParts, word, IdPart, IdPartStart), Best(nameWords, word, NameWord, NameWordStart)),
                Math.Max(Best(keywordWords, word, Keyword, KeywordStart), Best(groupWords, word, GroupWord, GroupWordStart)));
            if (best == 0) return 0;
            total += best;
        }

        // The text as a whole: someone typing an id, or the start of a name, wants that one first.
        if (id == typed) total += WholeId;
        else if (id.StartsWith(typed, StringComparison.Ordinal)) total += IdStart;
        if (name.StartsWith(typed, StringComparison.Ordinal)) total += NameStart;
        if (words.Count > 1 && (keywords.Contains(typed, StringComparison.Ordinal) || name.Contains(typed, StringComparison.Ordinal))) total += Phrase;
        return total;
    }

    private static int Best(List<string> have, string word, int whole, int start)
    {
        int best = 0;
        foreach (string candidate in have)
        {
            if (candidate == word) return whole;
            if (candidate.StartsWith(word, StringComparison.Ordinal)) best = start;
        }
        return best;
    }

    /// <summary>Runs of letters and digits. Everything else (spaces, dots, colons, percent signs) only separates.</summary>
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool inside = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (inside && start < 0) start = i;
            else if (!inside && start >= 0)
            {
                words.Add(text[start..i]);
                start = -1;
            }
        }
        return words;
    }
}
