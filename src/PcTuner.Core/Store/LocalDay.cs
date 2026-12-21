using System.Globalization;

namespace PcTuner.Core.Store;

/// <summary>
/// Calendar days as the person at the PC counts them. The ledger and the history both file things by day,
/// and must agree on which day a moment belongs to and on how a day is written ("2026-12-01"), so both use
/// this. Written that way, days also sort correctly as plain text.
/// </summary>
public static class LocalDay
{
    private const string Format = "yyyy-MM-dd";

    public static DateOnly Of(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static string Key(DateOnly day) => day.ToString(Format, CultureInfo.InvariantCulture);

    public static string Key(DateTimeOffset at, TimeZoneInfo zone) => Key(Of(at, zone));

    public static bool TryParse(string? text, out DateOnly day) =>
        DateOnly.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}
