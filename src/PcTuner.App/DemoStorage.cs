using PcTuner.Core.Storage;

namespace PcTuner.App;

/// <summary>
/// The demo's pretend drives (<c>--demo</c>): a drive list, a made-up map of a few thousand folders with the
/// names a gaming PC has, a pretend scan, and pretend file changes. Nothing here reads a real drive or starts a
/// process, so a demo run shows the Storage page and touches nothing.
/// </summary>
internal sealed class DemoStorage : IStorageSource
{
    private const long Gb = 1L << 30, Mb = 1L << 20, Kb = 1L << 10;

    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Dictionary<char, DateTime> _mapped = new() { ['C'] = DateTime.UtcNow.AddDays(-2).AddHours(-3) };
    private readonly object _gate = new();

    public bool Pretend => true;

    public List<DriveEntry> Drives()
    {
        lock (_gate)
        {
            return
            [
                new DriveEntry('C', "System", "NTFS", 1_000_202_039_296, 80 * Gb + 300 * Mb, _mapped.TryGetValue('C', out var c) ? c : null),
                new DriveEntry('D', "Games", "NTFS", 500_105_249_792, 61 * Gb + 700 * Mb, _mapped.TryGetValue('D', out var d) ? d : null),
            ];
        }
    }

    public DriveMapLoad LoadMap(char drive)
    {
        DateTime made;
        lock (_gate)
        {
            if (!_mapped.TryGetValue(drive, out made)) return new DriveMapLoad(null, "there is no map of this drive yet");
        }
        return new DriveMapLoad(drive == 'C' ? SystemDrive(made) : GamesDrive(made), null);
    }

    public IScanJob StartScan(char drive, Action<ScanLine> line, Action<int> ended) => new PretendScan(this, drive, line, ended);

    public IChangeFeed OpenChanges() => new PretendFeed();

    public IReadOnlyList<FileUser> WhoHasItOpen(string path) =>
        path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ? [new FileUser(12, "Encoder.exe", "")]
        : path.Contains("Chrome", StringComparison.OrdinalIgnoreCase) || path.Contains("browser", StringComparison.OrdinalIgnoreCase) ? [new FileUser(16, "browser.exe", "")]
        : [];

    /// <summary>Programs writing now, as the collector's per-process counters would say: name and bytes a second.</summary>
    public static List<(string Program, double BytesPerSec)> Writers(int second)
    {
        double wave = Math.Sin(second * 0.7);
        return
        [
            ("Encoder.exe", 6.2 * Mb + 0.6 * Mb * wave),
            ("steamwebhelper.exe", 2.4 * Mb + Mb * wave),
            ("browser.exe", 820 * Kb + 300 * Kb * wave),
            ("Starfall.exe", 310 * Kb),
            ("Discord.exe", 96 * Kb + 40 * Kb * wave),
            ("MsMpEng.exe", 41 * Kb),
        ];
    }

    // --- the pretend scan ---

    private sealed class PretendScan : IScanJob
    {
        private readonly Timer _timer;
        private readonly Action<int> _ended;
        private int _ticks, _over;

        public PretendScan(DemoStorage owner, char drive, Action<ScanLine> line, Action<int> ended)
        {
            Drive = char.ToUpperInvariant(drive);
            _ended = ended;
            _timer = new Timer(_ =>
            {
                int tick = Interlocked.Increment(ref _ticks);
                if (Volatile.Read(ref _over) != 0) return;
                if (tick <= 12)
                {
                    line(new ScanLine(ScanLineKind.Progress, tick * 1_150, tick * 13_900, tick * 31L * Gb, ""));
                    return;
                }
                if (Interlocked.Exchange(ref _over, 1) != 0) return;
                lock (owner._gate) owner._mapped[Drive] = DateTime.UtcNow;
                line(new ScanLine(ScanLineKind.Done, 0, 0, 0, $"{Drive}.map"));
                _timer!.Dispose();
                ended(ScanCommand.ExitDone);
            }, null, 250, 250);
        }

        public char Drive { get; }
        public int ProcessId => 0;

        public void Cancel()
        {
            if (Interlocked.Exchange(ref _over, 1) != 0) return;
            _timer.Dispose();
            // Nothing to end: there is no process. Reported as the real scan reports it, off the calling thread.
            ThreadPool.QueueUserWorkItem(_ => _ended(ScanCommand.ExitCancelled));
        }
    }

    // --- the pretend changes ---

    private sealed class PretendFeed : IChangeFeed
    {
        private sealed class Entry
        {
            public string? Path;
            public string? Folder;
            public ChangeKinds Kinds;
            public int Count;
            public DateTimeOffset Last;
            public long? Bytes;
            public bool Gone, Refused;
        }

        private static readonly (string Path, ChangeKinds Kinds, long Bytes, int Weight)[] Templates =
        [
            (@"C:\Users\Alex\Videos\OBS Captures\2026-12-15 21-04-11.mkv", ChangeKinds.Written, 3_870 * Mb, 9),
            (@"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_00a3c1", ChangeKinds.Created | ChangeKinds.Written, 412 * Kb, 6),
            (@"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\index", ChangeKinds.Written, 640 * Kb, 5),
            (@"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\History-journal", ChangeKinds.Created | ChangeKinds.Written | ChangeKinds.Deleted, 0, 4),
            (@"C:\Users\Alex\AppData\Roaming\discord\Local Storage\leveldb\000412.log", ChangeKinds.Written, 2 * Mb + 310 * Kb, 4),
            (@"C:\Program Files (x86)\Steam\steamapps\downloading\1245620\Game\Content\Paks\pakchunk3-Windows.pak", ChangeKinds.Written, 8 * Gb + 512 * Mb, 7),
            (@"C:\Program Files (x86)\Steam\logs\content_log.txt", ChangeKinds.Written, 1 * Mb + 88 * Kb, 3),
            (@"C:\Program Files (x86)\Steam\appcache\httpcache\3c\3c9a0f2e", ChangeKinds.Created | ChangeKinds.Written, 96 * Kb, 2),
            (@"C:\Users\Alex\AppData\Local\NVIDIA\DXCache\b3e2f1_0.nvph", ChangeKinds.Written, 18 * Mb, 2),
            (@"C:\Users\Alex\AppData\Roaming\Spotify\Storage\8f\8f21ab3c.file", ChangeKinds.Created | ChangeKinds.Written, 3 * Mb, 2),
            (@"C:\ProgramData\Microsoft\Windows Defender\Scans\mpcache-4F1A.bin", ChangeKinds.Written, 7 * Mb, 1),
            (@"D:\SteamLibrary\steamapps\common\Starfall\Saved\Logs\Starfall.log", ChangeKinds.Written, 742 * Kb, 5),
            (@"D:\SteamLibrary\steamapps\common\Starfall\Saved\SaveGames\autosave_02.sav", ChangeKinds.Created | ChangeKinds.Renamed | ChangeKinds.Written, 24 * Mb, 1),
            (@"C:\Users\Alex\Documents\My Games\Starfall\Config\GameUserSettings.ini", ChangeKinds.Written | ChangeKinds.Attributes, 6 * Kb, 1),
            (@"C:\Windows\Prefetch\STARFALL.EXE-8D1A2F3B.pf", ChangeKinds.Written, 48 * Kb, 1),
        ];

        // Files gone before they could be looked up, and files Windows would not name: shown by their folder.
        private static readonly (string Folder, bool Refused, int Weight)[] Nameless =
        [
            (@"C:\Users\Alex\AppData\Local\Temp", false, 5),
            (@"C:\Windows\Temp", false, 2),
            (@"C:\Windows\System32\config", true, 2),
            (@"C:\ProgramData\Microsoft\Windows\WER\Temp", false, 1),
        ];

        private readonly Random _random = new(11);
        private readonly List<Entry> _entries = [];
        private readonly List<FileChange> _out = [];
        private bool _seeded;

        public string Drives => "C: D:";
        public IReadOnlyList<string> Problems => [];

        public IReadOnlyList<FileChange> Poll(DateTimeOffset now)
        {
            if (!_seeded)
            {
                // A page opened on the demo shows a few minutes of changes at once.
                _seeded = true;
                for (int i = 0; i < 46; i++) Touch(now.AddSeconds(-_random.Next(4, 290)));
            }
            int touches = 3 + _random.Next(5);
            for (int i = 0; i < touches; i++) Touch(now.AddMilliseconds(-_random.Next(0, 1900)));

            _entries.RemoveAll(e => e.Last < now.AddMinutes(-5));
            _entries.Sort((a, b) => b.Last.CompareTo(a.Last));
            _out.Clear();
            foreach (var e in _entries)
                _out.Add(new FileChange(e.Path, e.Folder, e.Kinds, UsnReasons.Words(e.Kinds), e.Count, e.Last, e.Gone ? null : e.Bytes, e.Gone, e.Refused));
            return _out;
        }

        private void Touch(DateTimeOffset when)
        {
            if (_random.Next(6) == 0)
            {
                var (folder, refused, _) = Pick(Nameless, n => n.Weight);
                _entries.Add(new Entry
                {
                    Folder = folder, Kinds = refused ? ChangeKinds.Written : ChangeKinds.Created | ChangeKinds.Written | ChangeKinds.Deleted,
                    Count = 1 + _random.Next(6), Last = when, Gone = !refused, Refused = refused,
                });
                return;
            }
            var (path, kinds, bytes, _) = Pick(Templates, t => t.Weight);
            var entry = _entries.Find(e => e.Path == path);
            if (entry is null) _entries.Add(entry = new Entry { Path = path, Bytes = bytes });
            entry.Kinds |= kinds;
            entry.Count += 1 + _random.Next(kinds.HasFlag(ChangeKinds.Created) ? 2 : 9);
            if (when > entry.Last) entry.Last = when;
            if (path.EndsWith(".mkv", StringComparison.Ordinal)) entry.Bytes = (entry.Bytes ?? 0) + 6 * Mb + _random.Next(0, 1 << 20);
            entry.Gone = kinds.HasFlag(ChangeKinds.Deleted);
        }

        private T Pick<T>(T[] items, Func<T, int> weight)
        {
            int total = items.Sum(weight), at = _random.Next(total);
            foreach (var item in items)
            {
                at -= weight(item);
                if (at < 0) return item;
            }
            return items[^1];
        }

        public void Dispose()
        {
        }
    }

    // --- the pretend maps ---

    private static DriveMap SystemDrive(DateTime made)
    {
        var g = new Gen("C:", made, seed: 7);
        g.File(0, "pagefile.sys", 24 * Gb, 0.1);
        g.File(0, "hiberfil.sys", 12 * Gb + 700 * Mb, 1);
        g.File(0, "swapfile.sys", 256 * Mb, 0.1);
        g.File(0, "DumpStack.log.tmp", 8 * Kb, 0.1);

        // Windows
        int windows = g.Folder(0, "Windows", 1);
        int system32 = g.Folder(windows, "System32", 1);
        g.Filler(system32, 4200, 180 * Kb, 400, "dll", "exe", "sys", "mui");
        int repo = g.Folder(g.Folder(system32, "DriverStore", 30), "FileRepository", 30);
        string[] drivers = ["nv_dispig", "nvhda", "realtekaudio", "amdgpio2", "amdpsp", "iaStorAC", "netrtwlane", "usbxhci", "hidirkbd", "bth", "ks", "wdmaudio", "c_display", "c_media", "machine", "volume", "disk", "mshdc", "keyboard", "msmouse"];
        for (int i = 0; i < 320; i++)
        {
            int f = g.Folder(repo, $"{drivers[i % drivers.Length]}.inf_amd64_{g.Hex(16)}", g.Age(900));
            g.Filler(f, 2 + g.R.Next(14), i % 7 == 0 ? 12 * Mb : 900 * Kb, 900, "sys", "dll", "inf", "cat");
        }
        foreach (string name in (string[])["drivers", "wbem", "config", "spool", "LogFiles", "Tasks", "WindowsPowerShell", "catroot2", "en-US"])
            g.Filler(g.Folder(system32, name, g.Age(60)), 10 + g.R.Next(120), 400 * Kb, 300, "sys", "dll", "dat", "log");
        int sxs = g.Folder(windows, "WinSxS", 6);
        string[] parts = ["servicingstack", "networking-mpssvc", "shell32", "directx-direct3d", "media-foundation", "edgehtml", "windows-defender", "explorer", "ntfs", "kernel32", "photos", "printing-spooler", "tcpip", "dwm", "font-truetype"];
        for (int i = 0; i < 880; i++)
        {
            int f = g.Folder(sxs, $"amd64_microsoft-windows-{parts[i % parts.Length]}_31bf3856ad364e35_10.0.26100.{1000 + g.R.Next(3000)}_none_{g.Hex(16)}", g.Age(500));
            g.Filler(f, 1 + g.R.Next(8), 1100 * Kb, 500, "dll", "exe", "mui");
        }
        g.Filler(g.Folder(windows, "SysWOW64", 30), 2600, 160 * Kb, 400, "dll", "exe");
        g.Filler(g.Folder(windows, "Installer", 20), 180, 22 * Mb, 700, "msi", "msp");
        int dist = g.Folder(g.Folder(windows, "SoftwareDistribution", 3), "Download", 3);
        for (int i = 0; i < 24; i++) g.Filler(g.Folder(dist, g.Hex(32), g.Age(40)), 3 + g.R.Next(20), 18 * Mb, 40, "cab", "psf", "esd");
        g.Filler(g.Folder(windows, "Fonts", 200), 420, 900 * Kb, 900, "ttf", "otf");
        g.Filler(g.Folder(windows, "Temp", 0.2), 140, 2 * Mb, 30, "tmp", "log", "etl");
        g.Filler(g.Folder(windows, "Logs", 1), 90, 3 * Mb, 60, "log", "etl", "cab");
        g.Filler(g.Folder(windows, "Prefetch", 0.1), 260, 40 * Kb, 60, "pf");
        g.Filler(g.Folder(windows, "assembly", 120), 900, 300 * Kb, 600, "dll", "ni.dll");

        // Program Files
        int pf = g.Folder(0, "Program Files", 3);
        g.App(pf, "NVIDIA Corporation", 2_700 * Mb, 12, "NVIDIA app", "PhysX", "Installer2", "FrameViewSDK", "NvContainer");
        g.App(pf, "Microsoft Office", 4_300 * Mb, 20, "root", "Updates", "PackageManifests");
        g.App(pf, "Adobe", 9_800 * Mb, 45, "Adobe Premiere Pro 2026", "Adobe After Effects 2026", "Adobe Photoshop 2026", "Common");
        g.App(pf, "Blender Foundation", 1_400 * Mb, 70, "Blender 4.3");
        g.App(pf, "WindowsApps", 14_200 * Mb, 4, "Microsoft.WindowsTerminal", "Microsoft.XboxApp", "Microsoft.GamingServices", "Microsoft.Photos", "Microsoft.Whiteboard", "SpotifyAB.SpotifyMusic", "Microsoft.Paint");
        g.App(pf, "Common Files", 1_900 * Mb, 30, "microsoft shared", "Adobe", "System");
        g.App(pf, "Mozilla Firefox", 280 * Mb, 6, "browser", "defaults", "fonts");
        g.App(pf, "obs-studio", 420 * Mb, 25, "bin", "data", "obs-plugins");
        g.App(pf, "Docker", 3_100 * Mb, 15, "Docker", "resources", "cli-plugins");
        g.App(pf, "Git", 380 * Mb, 40, "mingw64", "usr", "cmd");
        g.App(pf, "dotnet", 1_200 * Mb, 9, "sdk", "shared", "host", "packs");

        // Program Files (x86): Steam and its games
        int pf86 = g.Folder(0, "Program Files (x86)", 2);
        int steam = g.Folder(pf86, "Steam", 0.2);
        g.Filler(steam, 60, 4 * Mb, 30, "dll", "exe", "pak");
        int apps = g.Folder(steam, "steamapps", 0.2);
        int common = g.Folder(apps, "common", 1);
        g.Game(common, "Neon Divide 2088", 55 * Gb, 40);
        g.Game(common, "Emberhold Saga III", 80 * Gb, 25);
        g.Game(common, "ASHEN CROWN", 49 * Gb, 90);
        g.Game(common, "Breachline Tactical Ops", 34 * Gb, 2);
        g.Game(common, "Underforge II", 12 * Gb, 18);
        g.Game(common, "Conveyor Colony", 21 * Gb, 300);
        g.Game(common, "Skyward Flight Sim 2026", 30 * Gb, 520);
        g.Game(common, "Steamworks Shared", 900 * Mb, 600);
        int shader = g.Folder(apps, "shadercache", 0.5);
        for (int i = 0; i < 60; i++) g.Filler(g.Folder(shader, (1_000_000 + g.R.Next(2_000_000)).ToString(), g.Age(120)), 1 + g.R.Next(6), 30 * Mb, 120, "bin", "foz");
        int downloading = g.Folder(apps, "downloading", 0.01);
        g.Game(downloading, "1245620", 19 * Gb, 0.01);
        g.Filler(g.Folder(steam, "logs", 0.01), 40, 900 * Kb, 10, "txt", "log");
        g.Filler(g.Folder(steam, "appcache", 0.1), 220, 300 * Kb, 30, "vdf", "bin");
        g.App(pf86, "Epic Games", 1_100 * Mb, 4, "Launcher", "DirectXRedist");
        g.App(pf86, "Microsoft", 1_600 * Mb, 8, "Edge", "EdgeWebView", "EdgeUpdate");
        g.App(pf86, "Ubisoft", 700 * Mb, 220, "Ubisoft Game Launcher");
        g.App(pf86, "Battle.net", 600 * Mb, 70, "Battle.net Beta");

        // Users
        int users = g.Folder(0, "Users", 1);
        int alex = g.Folder(users, "Alex", 0.01);
        int appdata = g.Folder(alex, "AppData", 0.01);
        int local = g.Folder(appdata, "Local", 0.01);
        int chrome = g.Folder(g.Folder(g.Folder(g.Folder(local, "Google", 0.01), "Chrome", 0.01), "User Data", 0.01), "Default", 0.01);
        foreach (var (name, bytes) in ((string, long)[])[("Cache", 890 * Mb), ("Code Cache", 410 * Mb), ("IndexedDB", 1_200 * Mb), ("Service Worker", 2_300 * Mb), ("Local Storage", 90 * Mb), ("Extensions", 310 * Mb)])
        {
            int f = g.Folder(chrome, name, 0.05);
            for (int i = 0; i < 6; i++) g.Filler(g.Folder(f, g.Hex(8), g.Age(20)), 20 + g.R.Next(60), bytes / 300, 20, "", "ldb", "log");
        }
        g.App(local, "Discord", 900 * Mb, 2, "app-1.0.9180", "packages");
        int temp = g.Folder(local, "Temp", 0.01);
        g.Filler(temp, 700, 3 * Mb, 200, "tmp", "log", "dmp", "zip");
        for (int i = 0; i < 90; i++) g.Filler(g.Folder(temp, $"{{{g.Hex(8)}-{g.Hex(4)}-{g.Hex(4)}}}", g.Age(200)), g.R.Next(12), 6 * Mb, 200, "tmp", "msi", "exe", "cab");
        int nvidia = g.Folder(local, "NVIDIA", 1);
        g.Filler(g.Folder(nvidia, "DXCache", 0.1), 340, 12 * Mb, 60, "nvph", "toc");
        g.Filler(g.Folder(nvidia, "GLCache", 3), 120, 4 * Mb, 90, "bin", "toc");
        int packages = g.Folder(local, "Packages", 1);
        string[] pkgs = ["Microsoft.WindowsStore", "Microsoft.XboxGamingOverlay", "Microsoft.Windows.Photos", "Microsoft.YourPhone", "Microsoft.MicrosoftEdge", "SpotifyAB.SpotifyMusic", "Microsoft.Todos", "Microsoft.ZuneMusic", "Microsoft.GamingApp", "Clipchamp.Clipchamp"];
        for (int i = 0; i < 110; i++)
        {
            int f = g.Folder(packages, $"{pkgs[i % pkgs.Length]}{(i < pkgs.Length ? "" : "." + i)}_8wekyb3d8bbwe", g.Age(300));
            foreach (string sub in (string[])["LocalCache", "LocalState", "Settings"]) g.Filler(g.Folder(f, sub, g.Age(300)), g.R.Next(10), 1 * Mb, 300, "dat", "db");
        }
        g.App(local, "Microsoft", 3_400 * Mb, 1, "Windows", "Edge", "OneDrive", "Teams", "Olk");
        g.App(local, "CrashDumps", 1_900 * Mb, 34);
        g.App(local, "Unreal Engine", 3_100 * Mb, 70, "Common", "DerivedDataCache");
        int roaming = g.Folder(appdata, "Roaming", 0.01);
        g.App(roaming, "Spotify", 4_800 * Mb, 0.01, "Storage", "Data", "Browser");
        g.App(roaming, "discord", 1_100 * Mb, 0.01, "Cache", "Code Cache", "Local Storage");
        g.App(roaming, "Code", 1_400 * Mb, 1, "User", "CachedData", "logs");
        g.App(roaming, "obs-studio", 120 * Mb, 2, "basic", "logs", "plugin_config");
        g.App(g.Folder(appdata, "LocalLow", 5), "Unity", 800 * Mb, 30, "Asset Store", "Analytics");

        int videos = g.Folder(alex, "Videos", 0.01);
        int obs = g.Folder(videos, "OBS Captures", 0.01);
        for (int i = 0; i < 20; i++) g.File(obs, $"2026-{1 + i % 12:00}-{1 + i * 7 % 28:00} {20 + i % 4}-{i * 13 % 60:00}-{i * 29 % 60:00}.mkv", (1 + g.R.Next(4)) * Gb + g.R.Next(1 << 30), 2 + i * 7.5);
        g.Filler(g.Folder(videos, "Captures", 20), 40, 180 * Mb, 300, "mp4", "png");
        g.Filler(g.Folder(videos, "Edits", 40), 6, 2 * Gb, 300, "mp4", "prproj");
        int docs = g.Folder(alex, "Documents", 0.2);
        int mygames = g.Folder(docs, "My Games", 0.2);
        foreach (string game in (string[])["Starfall", "Neon Divide 2088", "Emberhold Saga III", "Northgate Games", "HarvestSim2025", "ASHEN CROWN"])
            g.Filler(g.Folder(g.Folder(mygames, game, g.Age(60)), "Saves", g.Age(60)), 4 + g.R.Next(30), 40 * Mb, 200, "sav", "ini", "dat");
        int projects = g.Folder(docs, "Projects", 3);
        foreach (string p in (string[])["website", "mod-tools", "thesis", "budget", "renders"]) g.Filler(g.Folder(projects, p, g.Age(200)), 10 + g.R.Next(80), 3 * Mb, 400, "psd", "docx", "xlsx", "blend", "png");
        g.Filler(g.Folder(docs, "Adobe", 30), 40, 30 * Mb, 300, "prproj", "aep");
        g.Filler(g.Folder(docs, "Zoom", 160), 12, 160 * Mb, 400, "mp4", "m4a");
        int downloads = g.Folder(alex, "Downloads", 0.5);
        g.File(downloads, "Win11_24H2_EnglishInternational_x64.iso", 5_800 * Mb, 220);
        g.File(downloads, "ubuntu-24.04.1-desktop-amd64.iso", 6_100 * Mb, 380);
        g.File(downloads, "Blender-4.3-windows-x64.msi", 340 * Mb, 70);
        g.File(downloads, "photos-backup-2025.zip", 23 * Gb, 300);
        g.Filler(downloads, 180, 40 * Mb, 700, "zip", "exe", "pdf", "msi", "png", "7z");
        int pictures = g.Folder(alex, "Pictures", 1);
        g.Filler(g.Folder(pictures, "Screenshots", 0.2), 900, 3 * Mb, 400, "png");
        g.Filler(g.Folder(pictures, "Camera Roll", 30), 600, 5 * Mb, 600, "jpg", "heic", "mov");
        g.Filler(g.Folder(alex, "Music", 300), 400, 9 * Mb, 900, "flac", "mp3");
        g.App(alex, "OneDrive", 7_400 * Mb, 1, "Documents", "Pictures", "Desktop");
        int nuget = g.Folder(g.Folder(alex, ".nuget", 2), "packages", 2);
        string[] libs = ["newtonsoft.json", "microsoft.extensions.logging", "xunit", "system.text.json", "serilog", "dapper", "polly", "automapper", "moq", "fluentassertions", "microsoft.data.sqlite", "sharpdx"];
        for (int i = 0; i < 240; i++) g.Filler(g.Folder(nuget, $"{libs[i % libs.Length]}{(i < libs.Length ? "" : "." + (i / libs.Length))}", g.Age(300)), 2 + g.R.Next(10), 900 * Kb, 300, "nupkg", "dll", "xml");
        int repos = g.Folder(g.Folder(alex, "source", 1), "repos", 1);
        foreach (string r in (string[])["engine-sandbox", "pc-tools", "discord-bot", "shader-lab"])
        {
            int f = g.Folder(repos, r, g.Age(30));
            foreach (string sub in (string[])[".git", "bin", "obj", "src"]) g.Filler(g.Folder(f, sub, g.Age(30)), 10 + g.R.Next(60), 1 * Mb, 30, "cs", "dll", "pack", "obj");
        }
        g.Filler(g.Folder(users, "Public", 400), 20, 2 * Mb, 600, "lnk", "ini", "jpg");
        g.Filler(g.Folder(users, "Default", 500), 30, 300 * Kb, 900, "dat", "ini");

        // ProgramData, Games and the rest
        int pd = g.Folder(0, "ProgramData", 0.1);
        g.App(pd, "Microsoft", 5_200 * Mb, 0.1, "Windows Defender", "Windows", "Search", "Diagnosis", "Crypto");
        g.App(pd, "Package Cache", 4_600 * Mb, 30);
        g.App(pd, "NVIDIA Corporation", 2_200 * Mb, 12, "Downloader", "NVIDIA app", "Drs");
        g.App(pd, "Battle.net", 300 * Mb, 70, "Agent", "Setup");
        int games = g.Folder(0, "Games", 3);
        g.Game(g.Folder(games, "Epic Games", 3), "Stormbuilders", 30 * Gb, 3);
        g.Game(games, "Wandlight Academy", 58 * Gb, 140);
        g.Folder(0, "$Recycle.Bin", 1, FolderFlags.Refused);
        g.Folder(0, "System Volume Information", 1, FolderFlags.Refused);
        g.Folder(0, "Documents and Settings", 900, FolderFlags.Link);
        g.Filler(g.Folder(0, "Recovery", 400), 6, 300 * Mb, 600, "wim", "xml");
        g.Folder(0, "PerfLogs", 900);
        g.Filler(g.Folder(0, "inetpub", 800), 4, 20 * Kb, 900, "htm", "png");
        g.Filler(g.Folder(0, "Intel", 700), 3, 2 * Mb, 900, "log");
        return g.Build('C', "System", 1_000_202_039_296, TimeSpan.FromSeconds(58.4));
    }

    private static DriveMap GamesDrive(DateTime made)
    {
        var g = new Gen("D:", made, seed: 9);
        int library = g.Folder(0, "SteamLibrary", 0.2);
        int common = g.Folder(g.Folder(library, "steamapps", 0.2), "common", 0.2);
        g.Game(common, "Starfall", 88 * Gb, 0.01);
        g.Game(common, "Frontline Command HQ", 142 * Gb, 20);
        g.Game(common, "Voidreach", 126 * Gb, 300);
        g.Game(common, "Summit Rivals", 64 * Gb, 7);
        g.Game(common, "Scrapland", 31 * Gb, 90);
        int backups = g.Folder(0, "Backups", 60);
        for (int i = 0; i < 6; i++) g.File(backups, $"backup-2026-{1 + i * 2:00}.zip", (18 + g.R.Next(8)) * Gb, 30 + i * 60);
        int archive = g.Folder(0, "Video archive", 90);
        g.Filler(archive, 80, 300 * Mb, 800, "mp4", "mkv");
        g.Folder(0, "$RECYCLE.BIN", 2, FolderFlags.Refused);
        g.Folder(0, "System Volume Information", 2, FolderFlags.Refused);
        return g.Build('D', "Games", 500_105_249_792, TimeSpan.FromSeconds(4.1));
    }

    /// <summary>Makes a pretend map with the real builder, so the page runs the same code on it.</summary>
    private sealed class Gen
    {
        private readonly DriveMapBuilder _builder;
        private readonly Dictionary<int, List<MapFile>> _files = [];
        private readonly long _now;
        private readonly DateTime _made;
        private long _bytes;

        public Gen(string root, DateTime made, int seed)
        {
            R = new Random(seed);
            _made = made;
            _now = made.ToFileTimeUtc();
            _builder = new DriveMapBuilder(root, _now);
        }

        public Random R { get; }

        public double Age(double maxDays) => R.NextDouble() * maxDays;

        public string Hex(int digits)
        {
            Span<char> text = stackalloc char[digits];
            for (int i = 0; i < digits; i++) text[i] = "0123456789abcdef"[R.Next(16)];
            return new string(text);
        }

        private long Time(double daysAgo) => _now - (long)(daysAgo * TimeSpan.TicksPerDay);

        public int Folder(int parent, string name, double daysAgo, FolderFlags flags = FolderFlags.None) =>
            _builder.AddFolder(parent, name, Time(daysAgo), flags);

        public void File(int folder, string name, long bytes, double daysAgo)
        {
            if (!_files.TryGetValue(folder, out var list)) _files[folder] = list = [];
            list.Add(new MapFile(name, bytes, (bytes + 4095) / 4096 * 4096, Time(daysAgo), false));
            _bytes += bytes;
        }

        public void Filler(int folder, int count, long average, double maxDays, params string[] kinds)
        {
            for (int i = 0; i < count; i++)
            {
                // Sizes spread over orders of magnitude, as real folders are: a few large, many small.
                double spread = Math.Exp(R.NextDouble() * 4.5 - 2.6);
                long bytes = Math.Max(1, (long)(average * spread));
                string kind = kinds[R.Next(kinds.Length)];
                File(folder, $"{Hex(6 + R.Next(6))}{(kind.Length > 0 ? "." + kind : "")}", bytes, Age(maxDays));
            }
        }

        /// <summary>A program's folder of about <paramref name="bytes"/>, spread over its subfolders.</summary>
        public void App(int parent, string name, long bytes, double daysAgo, params string[] parts)
        {
            int folder = Folder(parent, name, daysAgo);
            if (parts.Length == 0)
            {
                Filler(folder, 40, bytes / 40, daysAgo + 60, "dll", "dat", "bin", "dmp");
                return;
            }
            Filler(folder, 6, bytes / 60, daysAgo + 30, "exe", "dll", "json");
            foreach (string part in parts)
            {
                int sub = Folder(folder, part, daysAgo + Age(30));
                int files = 8 + R.Next(40);
                Filler(sub, files, bytes / parts.Length / files, daysAgo + 90, "dll", "dat", "bin", "pak", "json");
                if (R.Next(3) == 0) Filler(Folder(sub, R.Next(2) == 0 ? "x64" : "resources", daysAgo + 10), 6 + R.Next(20), bytes / parts.Length / 60, daysAgo + 90, "dll", "pak");
            }
        }

        /// <summary>A game: a few huge packed files, its binaries and some loose data.</summary>
        public void Game(int parent, string name, long bytes, double daysAgo)
        {
            int game = Folder(parent, name, daysAgo);
            int content = Folder(game, "Content", daysAgo);
            int paks = Folder(content, "Paks", daysAgo);
            int chunks = 6 + R.Next(14);
            long packed = bytes * 7 / 10;
            for (int i = 0; i < chunks; i++) File(paks, $"pakchunk{i}-Windows.pak", packed / chunks + R.Next(1 << 28), daysAgo + Age(20));
            int movies = Folder(content, "Movies", daysAgo + 30);
            Filler(movies, 10 + R.Next(30), bytes / 10 / 25, daysAgo + 60, "bk2", "webm");
            int bin = Folder(Folder(game, "Binaries", daysAgo), "Win64", daysAgo);
            Filler(bin, 30 + R.Next(40), bytes / 25 / 50, daysAgo + 5, "dll", "exe", "pdb");
            int data = Folder(game, "Data", daysAgo + 2);
            for (int i = 0; i < 3 + R.Next(6); i++)
                Filler(Folder(data, $"{(i % 2 == 0 ? "Audio" : "Textures")}{i}", daysAgo + Age(40)), 20 + R.Next(80), bytes / 6 / 8 / 60, daysAgo + 60, "wem", "dds", "bnk", "bin");
            Filler(Folder(game, "Redist", daysAgo + 100), 4, 120 * Mb, daysAgo + 300, "exe");
        }

        public DriveMap Build(char drive, string label, long total, TimeSpan took)
        {
            foreach (var (folder, list) in _files) _builder.SetFiles(folder, list);
            var header = new DriveHeader(drive, 0x5EED_0000u + drive, label, "NTFS", total, Math.Max(0, total - _bytes - 9 * Gb), new DateTimeOffset(_made - took), took);
            var map = _builder.Build(header);
            map.ChildrenOf(0); // built once here, off the UI thread
            return map;
        }
    }
}
