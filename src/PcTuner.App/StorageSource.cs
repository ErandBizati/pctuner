using System.Diagnostics;
using System.IO;
using System.Text;
using PcTuner.Core;
using PcTuner.Core.Control;
using PcTuner.Core.Storage;

namespace PcTuner.App;

/// <summary>
/// Everything the Storage page reads or starts, behind one switch: the real PC, or the demo's pretend one
/// (<see cref="DemoStorage"/>), so a demo run can never fall through to a real drive, process or file.
/// </summary>
internal interface IStorageSource
{
    bool Pretend { get; }

    /// <summary>The fixed drives, with the date of each one's stored map. Slow drives answer slowly: call it off the UI thread.</summary>
    List<DriveEntry> Drives();

    /// <summary>Reads a drive's stored map. Slow for a large drive: off the UI thread.</summary>
    DriveMapLoad LoadMap(char drive);

    /// <summary>Starts a scan of one drive. Its lines and its end come on a background thread.</summary>
    IScanJob StartScan(char drive, Action<ScanLine> line, Action<int> ended);

    /// <summary>The change journals of the fixed drives, opened now: changes are seen from this moment on.</summary>
    IChangeFeed OpenChanges();

    IReadOnlyList<FileUser> WhoHasItOpen(string path);
}

internal interface IScanJob
{
    char Drive { get; }
    /// <summary>The process id of the scan, 0 for a pretend one.</summary>
    int ProcessId { get; }
    /// <summary>Ends the scan: the process started for it and nothing else.</summary>
    void Cancel();
}

internal interface IChangeFeed : IDisposable
{
    /// <summary>What changed in the last five minutes, newest first, on every drive together.</summary>
    IReadOnlyList<FileChange> Poll(DateTimeOffset now);

    /// <summary>Drives whose changes cannot be read, and why: "D: this drive uses exFAT; …".</summary>
    IReadOnlyList<string> Problems { get; }

    /// <summary>The drives being read, "C: D: W:".</summary>
    string Drives { get; }
}

/// <summary>The real PC.</summary>
internal sealed class RealStorage : IStorageSource
{
    /// <summary>
    /// Whether the scan is started as <c>--scan C: --parent &lt;this process id&gt;</c>, so the scan stops when the
    /// dashboard goes away. On: the scanner accepts <c>--parent</c>. An older scanner refuses it with exit code 2,
    /// which the page reports as a scanner older than the dashboard.
    /// </summary>
    public static readonly bool ScanPassesParent = true;

    public bool Pretend => false;

    public List<DriveEntry> Drives()
    {
        var list = new List<DriveEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || drive.Name.Length < 2 || !char.IsAsciiLetter(drive.Name[0])) continue;
                char letter = char.ToUpperInvariant(drive.Name[0]);
                string label = "", format = "";
                long total = 0, free = 0;
                if (drive.IsReady)
                {
                    label = drive.VolumeLabel;
                    format = drive.DriveFormat;
                    total = drive.TotalSize;
                    free = drive.TotalFreeSpace;
                }
                string map = DriveMapFile.PathFor(letter);
                DateTime? saved = File.Exists(map) ? File.GetLastWriteTimeUtc(map) : null;
                list.Add(new DriveEntry(letter, label, format, total, free, saved));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        list.Sort((a, b) => a.Letter.CompareTo(b.Letter));
        return list;
    }

    public DriveMapLoad LoadMap(char drive) => DriveMapFile.Load(DriveMapFile.PathFor(drive), drive);

    public IScanJob StartScan(char drive, Action<ScanLine> line, Action<int> ended) => ScanChild.Start(drive, line, ended);

    public IChangeFeed OpenChanges() => new JournalFeed();

    public IReadOnlyList<FileUser> WhoHasItOpen(string path) => FileUsers.WhoHasItOpen(path);

    /// <summary>
    /// <c>PcTuner.Service.exe --scan X:</c>, started by its full path from the app's own folder with no window.
    /// Its output is read to the end on a thread of its own, so the child never blocks on a full pipe.
    /// </summary>
    private sealed class ScanChild : IScanJob
    {
        private readonly Process _process;

        private ScanChild(char drive, Process process)
        {
            Drive = drive;
            _process = process;
            ProcessId = process.Id;
        }

        public char Drive { get; }
        public int ProcessId { get; }

        public static ScanChild Start(char drive, Action<ScanLine> line, Action<int> ended)
        {
            var start = new ProcessStartInfo(CollectorClient.ServicePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                WorkingDirectory = AppContext.BaseDirectory,
            };
            start.ArgumentList.Add("--scan");
            start.ArgumentList.Add($"{char.ToUpperInvariant(drive)}:");
            if (ScanPassesParent)
            {
                start.ArgumentList.Add("--parent");
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var process = Process.Start(start) ?? throw new InvalidOperationException("the scan could not be started");
            var child = new ScanChild(char.ToUpperInvariant(drive), process);
            var reader = new Thread(() =>
            {
                int code = ScanCommand.ExitFailed;
                try
                {
                    while (process.StandardOutput.ReadLine() is { } text) line(ScanLine.Parse(text));
                    process.WaitForExit();
                    code = process.ExitCode;
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
                {
                }
                finally
                {
                    process.Dispose();
                    ended(code);
                }
            }) { IsBackground = true, Name = "drive scan output", Priority = ThreadPriority.BelowNormal };
            reader.Start();
            return child;
        }

        public void Cancel()
        {
            try
            {
                // Only the process this page started, through the handle it was started with.
                if (!_process.HasExited) _process.Kill(entireProcessTree: false);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>One change journal per fixed NTFS drive, polled together.</summary>
    private sealed class JournalFeed : IChangeFeed
    {
        private readonly List<ChangeJournal> _journals = [];
        private readonly List<FileChange> _all = [];

        public JournalFeed()
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !char.IsAsciiLetter(drive.Name[0])) continue;
                    _journals.Add(ChangeJournal.Open(drive.Name[0]));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
            Drives = string.Join(" ", _journals.Where(j => j.Problem is null).Select(j => $"{j.Drive}:"));
        }

        public string Drives { get; }

        public IReadOnlyList<string> Problems => [.. _journals.Where(j => j.Problem is not null).Select(j => $"{j.Drive}: {j.Problem}")];

        public IReadOnlyList<FileChange> Poll(DateTimeOffset now)
        {
            _all.Clear();
            foreach (var journal in _journals) _all.AddRange(journal.Poll(now));
            if (_journals.Count > 1) _all.Sort((a, b) => b.Last.CompareTo(a.Last));
            return _all;
        }

        public void Dispose()
        {
            foreach (var journal in _journals) journal.Dispose();
            _journals.Clear();
        }
    }
}
