using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace PcTuner.App;

/// <summary>
/// Squarified treemap layout (Bruls, Huizing and van Wijk, 2000): blocks whose areas are in proportion to their
/// sizes, laid in rows along the shorter side so they stay as near to square as the sizes allow. Pure, so it
/// is tested on its own.
/// </summary>
public static class TreemapLayout
{
    /// <summary>
    /// One rectangle for each size, in the order given, that together fill <paramref name="area"/> exactly.
    /// A size of zero or less gets <see cref="Rect.Empty"/>.
    /// </summary>
    public static Rect[] Squarify(IReadOnlyList<double> sizes, Rect area)
    {
        var result = new Rect[sizes.Count];
        for (int i = 0; i < result.Length; i++) result[i] = Rect.Empty;
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0) return result;

        // Largest first: the method needs it, and the caller's order is kept by laying out indexes.
        var order = new List<int>(sizes.Count);
        double total = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            if (!(sizes[i] > 0) || double.IsInfinity(sizes[i])) continue;
            order.Add(i);
            total += sizes[i];
        }
        if (order.Count == 0) return result;
        order.Sort((a, b) => sizes[b] != sizes[a] ? sizes[b].CompareTo(sizes[a]) : a.CompareTo(b));

        double scale = area.Width * area.Height / total;
        double x = area.X, y = area.Y, w = area.Width, h = area.Height;
        int at = 0;
        while (at < order.Count)
        {
            double side = Math.Min(w, h);
            double rowSum = sizes[order[at]] * scale;
            double worst = Worst(rowSum, sizes[order[at]] * scale, sizes[order[at]] * scale, side);
            int end = at + 1;
            while (end < order.Count)
            {
                double next = sizes[order[end]] * scale;
                double sum = rowSum + next;
                double ratio = Worst(sum, sizes[order[at]] * scale, next, side);
                if (ratio > worst) break;
                rowSum = sum;
                worst = ratio;
                end++;
            }

            bool last = end == order.Count;
            if (w >= h)
            {
                // A column on the left, as wide as the row's area needs; the last one takes all that is left.
                double width = last ? w : Math.Min(w, rowSum / h);
                double top = y;
                for (int k = at; k < end; k++)
                {
                    double share = sizes[order[k]] * scale;
                    double height = k == end - 1 ? y + h - top : share / width;
                    result[order[k]] = new Rect(x, top, width, Math.Max(0, height));
                    top += height;
                }
                x += width;
                w -= width;
            }
            else
            {
                double height = last ? h : Math.Min(h, rowSum / w);
                double left = x;
                for (int k = at; k < end; k++)
                {
                    double share = sizes[order[k]] * scale;
                    double width = k == end - 1 ? x + w - left : share / height;
                    result[order[k]] = new Rect(left, y, Math.Max(0, width), height);
                    left += width;
                }
                y += height;
                h -= height;
            }
            at = end;
        }
        return result;
    }

    // The worst aspect ratio in a row of total area `sum`, largest `max` and smallest `min`, laid along `side`.
    private static double Worst(double sum, double max, double min, double side)
    {
        double s2 = side * side, sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }
}

/// <summary>One line the scan process printed (see <c>ScanCommand</c>).</summary>
public enum ScanLineKind { Unknown, Progress, Done, Failed }

/// <summary>A line of <c>PcTuner.Service.exe --scan</c>'s output, read.</summary>
public readonly record struct ScanLine(ScanLineKind Kind, long Folders, long Files, long Bytes, string Text)
{
    /// <summary>
    /// <c>progress &lt;folders&gt; &lt;files&gt; &lt;bytes&gt;</c>, <c>done &lt;path&gt;</c> or
    /// <c>failed &lt;reason&gt;</c>. Anything else, or numbers that do not read, is <see cref="ScanLineKind.Unknown"/>.
    /// </summary>
    public static ScanLine Parse(string? line)
    {
        if (string.IsNullOrEmpty(line)) return default;
        line = line.TrimEnd('\r', '\n');
        if (line.StartsWith("progress ", StringComparison.Ordinal))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4
                && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long folders)
                && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long files)
                && long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long bytes))
                return new ScanLine(ScanLineKind.Progress, folders, files, bytes, "");
            return default;
        }
        if (line.StartsWith("done ", StringComparison.Ordinal)) return new ScanLine(ScanLineKind.Done, 0, 0, 0, line[5..]);
        if (line.StartsWith("failed", StringComparison.Ordinal) && (line.Length == 6 || line[6] == ' '))
            return new ScanLine(ScanLineKind.Failed, 0, 0, 0, line.Length > 7 ? line[7..] : "");
        return default;
    }
}

/// <summary>A fixed drive as the Storage page lists it.</summary>
/// <param name="MapSavedUtc">When its stored map was written; null when it has none.</param>
public sealed record DriveEntry(char Letter, string Label, string FileSystem, long TotalBytes, long FreeBytes, DateTime? MapSavedUtc)
{
    public string Name => Label.Length > 0 ? $"{Letter}:  {Label}" : $"{Letter}:";

    /// <summary>"953 GB  ·  212 GB free".</summary>
    public string Sizes => TotalBytes > 0 ? $"{StorageText.Size(TotalBytes)}  ·  {StorageText.Size(FreeBytes)} free" : "size unknown";

    public double UsedShare => TotalBytes > 0 ? Math.Clamp(1 - (double)FreeBytes / TotalBytes, 0, 1) : 0;

    /// <summary>"map from 2 days ago" or "not scanned".</summary>
    public string MapState(DateTime nowUtc) => MapSavedUtc is { } saved ? $"map from {StorageText.Age(saved, nowUtc)}" : "not scanned";
}

/// <summary>The words and numbers of the Storage page.</summary>
public static partial class StorageText
{
    /// <summary>A size as people read it: 512 B, 12.3 KB, 4.5 MB, 98.7 GB, 1.24 TB (powers of 1024, as Windows shows them).</summary>
    public static string Size(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        int unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        string format = value < 10 ? "0.00" : value < 100 ? "0.0" : "0";
        if (unit < 2 && value < 100) format = "0.0"; // KB and MB do not need hundredths
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }

    /// <summary>How long ago, in a word or two: "just now", "5 min ago", "3 h ago", "yesterday", "4 days ago", "3 weeks ago", "5 months ago", "2 years ago".</summary>
    public static string Age(DateTime whenUtc, DateTime nowUtc)
    {
        var age = nowUtc - whenUtc;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromHours(24)) return $"{(int)age.TotalHours} h ago";
        int days = (int)age.TotalDays;
        if (days < 2) return "yesterday";
        if (days < 14) return $"{days} days ago";
        if (days < 61) return $"{days / 7} weeks ago";
        if (days < 730) return $"{days / 30} months ago";
        return $"{days / 365} years ago";
    }

    /// <summary>The same, for a narrow column: "today", "2 d", "5 wk", "15 mo", "3 yr".</summary>
    public static string AgeShort(DateTime whenUtc, DateTime nowUtc)
    {
        double days = (nowUtc - whenUtc).TotalDays;
        if (days < 1) return "today";
        if (days < 14) return $"{(int)days} d";
        if (days < 61) return $"{(int)days / 7} wk";
        if (days < 730) return $"{(int)days / 30} mo";
        return $"{(int)days / 365} yr";
    }

    /// <summary>
    /// A path cut to about <paramref name="maxChars"/> by leaving out folders in the middle, so the drive, the
    /// first folder and the file's own name stay: <c>C:\Users\…\Cache\data_1</c>.
    /// </summary>
    public static string Shorten(string path, int maxChars)
    {
        if (path.Length <= maxChars || maxChars < 8) return path;
        string[] parts = path.Split('\\');
        if (parts.Length < 3) return "…" + path[^(maxChars - 1)..];
        string tail = parts[^1];
        // The drive and the first folder when there is room for them; the drive alone when there is not.
        string head = parts[0] + "\\" + parts[1];
        if (head.Length + 3 + tail.Length > maxChars) head = parts[0];
        if (head.Length + 3 + tail.Length > maxChars)
            return tail.Length + 2 <= maxChars ? "…\\" + tail : "…" + tail[^(maxChars - 1)..];
        for (int i = parts.Length - 2; i >= 2; i--)
        {
            string longer = parts[i] + "\\" + tail;
            if (head.Length + 3 + longer.Length > maxChars) break;
            tail = longer;
        }
        string shortened = head + "\\…\\" + tail;
        return shortened.Length < path.Length ? shortened : path;
    }

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\""'\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex ProfilePath();

    /// <summary>
    /// A line made fit for <c>dashboard.log</c>: the user's profile folder, and any other account's under
    /// <c>\Users\</c>, becomes <c>%USERPROFILE%</c>, so no account name is written to a log. An account name may hold spaces,
    /// so another account's folder is cut at the next <c>\</c>: a little too much may be hidden, never too little.
    /// </summary>
    public static string ForLog(string text, string? profile = null)
    {
        profile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && profile.Length > 3)
            text = text.Replace(profile.TrimEnd('\\'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return ProfilePath().Replace(text, "%USERPROFILE%");
    }

    /// <summary>
    /// What <c>explorer.exe</c> is given to open the folder a file or folder is in with it selected:
    /// <c>/select,"C:\path"</c>. Null for a path that is not a full local one or holds a quote.
    /// </summary>
    public static string? ExplorerArguments(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('"') || path.Contains('\0') || path.IndexOfAny(['\r', '\n']) >= 0) return null;
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return null;
        return $"/select,\"{path}\"";
    }

    /// <summary>A file's full path from its folder's path and its name (a drive root's path already ends in <c>\</c>).</summary>
    public static string Join(string folder, string name) => folder.EndsWith('\\') ? folder + name : folder + "\\" + name;
}
