using System.Runtime.InteropServices;
using System.Xml;

namespace PcTuner.Core.Health;

/// <summary>
/// Reads Windows' event logs through the system's own API (wevtapi), from a given moment on. The System and
/// Application logs are readable by any user who is logged on at the PC. The other logs have their own
/// permissions; one that cannot be read is skipped, and said so once. Nothing is written, subscribed to or
/// cleared.
/// </summary>
public static class EventLogReader
{
    private const int QueryChannel = 1, QueryForward = 0x100, RenderXml = 1;
    private const int ErrorInsufficientBuffer = 122, ErrorNoMoreItems = 259;

    public const string Defender = "Microsoft-Windows-Windows Defender/Operational";
    public const string DeviceSetup = "Microsoft-Windows-Kernel-PnP/Configuration";

    // Which events are asked for in each log.
    //
    // System and Application: errors and warnings, plus the two that matter and are logged as information:
    // an error box, and the shell stopping (the Application log's 1002, which is also a program hanging).
    //
    // The two operational logs were read unelevated on the development PC (research note
    // machine_checks_dev_pc.md). They are asked for by event number only, never by level: they also hold
    // routine entries with account names, network names and query texts in them, and none of those may
    // reach the notebook as an "error nobody wrote a rule for".
    //   Defender: what it flagged (1006, 1015, 1116, 1160), an action that failed (1118, 1119) and protection
    //   being switched off (5001, 5010, 5012). From gapfill_remaining_faults.md, section 7.
    //   Device setup: a device that failed to be set up or to start (401, 411), and devices starting and
    //   going (410, 420) for the reconnect check. From gapfill_remaining_faults.md, sections 4 and 8.
    private static readonly Dictionary<string, string> Wanted = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System"] = "Level=1 or Level=2 or Level=3 or EventID=26",
        ["Application"] = "Level=1 or Level=2 or Level=3 or EventID=1002",
        [Defender] = "EventID=1006 or EventID=1015 or EventID=1116 or EventID=1118 or EventID=1119 or EventID=1160 or EventID=5001 or EventID=5010 or EventID=5012",
        [DeviceSetup] = "EventID=401 or EventID=410 or EventID=411 or EventID=420",
    };

    private static readonly HashSet<string> SaidUnreadable = new(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<string> Logs => Wanted.Keys;

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtQuery(IntPtr session, string path, string query, int flags);
    [DllImport("wevtapi.dll", SetLastError = true)]
    private static extern bool EvtNext(IntPtr results, int count, [Out] IntPtr[] events, int timeout, int flags, out int returned);
    [DllImport("wevtapi.dll", SetLastError = true)]
    private static extern bool EvtRender(IntPtr context, IntPtr evt, int flags, int size, IntPtr buffer, out int used, out int properties);
    [DllImport("wevtapi.dll")]
    private static extern bool EvtClose(IntPtr handle);

    /// <summary>Everything in one log after <paramref name="after"/> that could be a fault, oldest first.</summary>
    public static List<LoggedEvent> Read(string log, DateTimeOffset after)
    {
        var read = new List<LoggedEvent>();
        // Asked for from the whole second, then compared exactly: the query is not trusted with the fraction,
        // and an event counted twice every half a minute would be worse than one read twice.
        string since = after.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.000Z", System.Globalization.CultureInfo.InvariantCulture);
        string wanted = Wanted.GetValueOrDefault(log, "Level=1 or Level=2 or Level=3");
        string query = $"*[System[({wanted}) and TimeCreated[@SystemTime>='{since}']]]";
        IntPtr results = EvtQuery(IntPtr.Zero, log, query, QueryChannel | QueryForward);
        if (results == IntPtr.Zero)
        {
            // No permission, or a log this PC does not have: the same answer every 30 seconds, so said once.
            int error = Marshal.GetLastWin32Error();
            bool first;
            lock (SaidUnreadable) first = SaidUnreadable.Add(log);
            if (first) Log.Warn($"the {log} event log cannot be read here (error {error}); it is left out");
            return read;
        }

        try
        {
            var batch = new IntPtr[32];
            while (EvtNext(results, batch.Length, batch, 5000, 0, out int n))
            {
                for (int i = 0; i < n; i++)
                {
                    string? xml = Render(batch[i]);
                    EvtClose(batch[i]);
                    if (Parse(log, xml) is { } e && e.At > after) read.Add(e);
                }
            }
            int error = Marshal.GetLastWin32Error();
            if (error is not (0 or ErrorNoMoreItems)) Log.Warn($"reading the {log} event log stopped early (error {error})");
        }
        finally
        {
            EvtClose(results);
        }
        return read;
    }

    private static string? Render(IntPtr evt)
    {
        EvtRender(IntPtr.Zero, evt, RenderXml, 0, IntPtr.Zero, out int needed, out _);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || needed <= 0) return null;

        IntPtr buffer = Marshal.AllocHGlobal(needed);
        try
        {
            return EvtRender(IntPtr.Zero, evt, RenderXml, needed, buffer, out int used, out _)
                ? Marshal.PtrToStringUni(buffer, used / 2).TrimEnd('\0')
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Public for tests: one event's XML, as Windows renders it, to what the rules need.</summary>
    public static LoggedEvent? Parse(string log, string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        try
        {
            string provider = "";
            int id = 0, level = 4;
            DateTimeOffset at = default;
            var data = new List<string>();
            var names = new List<string>();

            using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            bool user = false;
            r.Read();
            while (!r.EOF)
            {
                if (r.NodeType == XmlNodeType.Element)
                {
                    switch (r.LocalName)
                    {
                        case "Provider":
                            // Classic events give their source's name in a second attribute.
                            provider = r.GetAttribute("EventSourceName") is { Length: > 0 } s && r.GetAttribute("Name") is not { Length: > 0 } ? s : r.GetAttribute("Name") ?? "";
                            break;
                        case "EventID":
                            id = r.ReadElementContentAsInt();
                            continue; // already past the element
                        case "Level":
                            level = r.ReadElementContentAsInt();
                            continue;
                        case "TimeCreated":
                            at = DateTimeOffset.Parse(r.GetAttribute("SystemTime")!, System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal).ToLocalTime();
                            break;
                        case "EventData" or "UserData":
                            user = r.LocalName == "UserData";
                            break;
                        case "Data":
                            // Newer events name each value, and the same event has more values in a newer
                            // Windows: the name is what finds the right one. Older events have places only.
                            names.Add(r.GetAttribute("Name") ?? "");
                            // Reading the content moves past the element, empty or not; not moving would
                            // read the same empty value for ever.
                            data.Add(r.ReadElementContentAsString());
                            continue;
                    }
                }
                else if (user && r.NodeType == XmlNodeType.Text)
                {
                    names.Add("");
                    data.Add(r.Value); // a provider's own structure: its values, in order
                }
                r.Read();
            }
            return provider.Length > 0 && at != default ? new LoggedEvent(log, provider, id, level, at, [.. data], [.. names]) : null;
        }
        catch (Exception e) when (e is XmlException or FormatException or InvalidOperationException or ArgumentNullException)
        {
            return null; // one unreadable event is not worth losing the rest for
        }
    }
}
