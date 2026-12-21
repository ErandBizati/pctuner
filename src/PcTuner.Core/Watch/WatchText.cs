using System.Globalization;
using System.Text;

namespace PcTuner.Core.Watch;

/// <summary>
/// Checks on text that arrives from outside (a dashboard command, a file on disk) before a watch or an alert
/// uses it, and the few number formats their sentences share. Everything is written with the invariant
/// culture, so a report reads "8.0 GB" on every PC and not "8,0 GB" on some.
/// </summary>
public static class WatchText
{
    /// <summary>Longer than any real program's file name; a longer one is refused, not cut.</summary>
    public const int MaxProgramLength = 100;
    public const int MaxLabelLength = 80;
    /// <summary>Characters in an id made here: enough that two never meet, short enough to read in a log.</summary>
    public const int IdLength = 12;
    /// <summary>The longest id believed when read back from a file. Roomy, so a later build may make longer ones.</summary>
    public const int MaxIdLength = 40;

    private static readonly char[] NotInFileNames = Path.GetInvalidFileNameChars();

    /// <summary>
    /// True when the text is a bare file name such as "chrome.exe": no folder, no drive, no wildcard, nothing
    /// that could be read as a path. A program is only ever known by its file name, so anything else is refused
    /// here and never reaches a comparison, a file or a log line.
    /// </summary>
    public static bool IsProgramName(string? text, out string? refusal)
    {
        refusal = null;
        if (string.IsNullOrEmpty(text)) refusal = "No program was named.";
        else if (text.Length > MaxProgramLength) refusal = $"A program name can be at most {MaxProgramLength} characters.";
        // The invalid set holds the slashes, the colon, the wildcards and every control character.
        else if (text.IndexOfAny(NotInFileNames) >= 0) refusal = "Name the program by its file name only, such as chrome.exe, not by a path.";
        else if (text is "." or "..") refusal = "That is a folder, not a program.";
        // Windows drops a trailing dot or space, so such a name could never match a running process.
        else if (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]) || text[^1] == '.') refusal = "A program name cannot start or end with a space, or end with a dot.";
        else if (text.Any(c => char.IsSurrogate(c) || Unprintable(c))) refusal = "That program name holds characters that cannot be shown.";
        return refusal is null;
    }

    /// <summary>
    /// A label made safe to show and to store: control and formatting characters gone (line breaks, and the
    /// marks that reverse the direction of text), trimmed, and cut to <see cref="MaxLabelLength"/>.
    /// </summary>
    public static string CleanLabel(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var kept = new StringBuilder(MaxLabelLength);
        // Leading spaces are skipped here, not trimmed afterwards, so they do not use up the allowance.
        foreach (var rune in text.EnumerateRunes())
        {
            if (Unprintable(rune)) continue;
            if (kept.Length == 0 && Rune.IsWhiteSpace(rune)) continue;
            // Counted in whole characters, so half of a pair (an emoji) is never left at the end.
            if (kept.Length + rune.Utf16SequenceLength > MaxLabelLength) break;
            kept.Append(rune.ToString());
        }
        return kept.ToString().TrimEnd();
    }

    private static bool Unprintable(char c) => Unprintable(char.GetUnicodeCategory(c));
    private static bool Unprintable(Rune rune) => rune.Value == 0xFFFD || Unprintable(Rune.GetUnicodeCategory(rune));
    private static bool Unprintable(UnicodeCategory category) => category
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
        or UnicodeCategory.OtherNotAssigned;

    /// <summary>A short id for a new watch or alert. Letters and digits only, so it is safe inside a finding id.</summary>
    internal static string NewId() => Guid.NewGuid().ToString("N")[..IdLength];

    /// <summary>True for an id this code could have made: a stored file may hold anything.</summary>
    internal static bool IsId(string? id) => id is { Length: > 0 and <= MaxIdLength } && id.All(char.IsAsciiLetterOrDigit);

    internal static string Bytes(double bytes)
    {
        double size = Math.Abs(bytes);
        if (size >= 1L << 30) return (bytes / (1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        if (size >= 1L << 20) return (bytes / (1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB";
        if (size >= 1L << 10) return (bytes / (1L << 10)).ToString("0", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString("0", CultureInfo.InvariantCulture) + " bytes";
    }

    internal static string Number(double value, string format = "0.#") => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>"45 seconds", "30 minutes", "2 hours 5 minutes". Whole units: these go in sentences, not tables.</summary>
    internal static string Duration(double seconds)
    {
        long whole = (long)Math.Round(Math.Max(0, seconds));
        // Under two minutes the seconds matter ("90 seconds" is not "2 minutes"), unless it is a round minute.
        if (whole < 120 && whole % 60 != 0) return Count(whole, "second");
        long minutes = (long)Math.Round(whole / 60.0);
        if (minutes < 60) return Count(minutes, "minute");
        long hours = minutes / 60, rest = minutes % 60;
        return rest == 0 ? Count(hours, "hour") : $"{Count(hours, "hour")} {Count(rest, "minute")}";
    }

    internal static string Count(long number, string unit) =>
        number.ToString(CultureInfo.InvariantCulture) + " " + unit + (number == 1 ? "" : "s");
}
