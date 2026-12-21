using System.Text;

namespace PcTuner.Core.Cleanup;

/// <summary>
/// Compares folder names with program names and publishers the way a person would: without case,
/// punctuation, version numbers, bitness or company suffixes ("Contoso Studio 2.1 (x64)" and the folder
/// "ContosoStudio" are the same program). Matching is generous on purpose: a match keeps a folder off the
/// leftover list, and a folder wrongly kept off is far cheaper than one wrongly put on.
/// </summary>
public static class NameMatch
{
    private static readonly HashSet<string> Noise = new(StringComparer.Ordinal)
    {
        "inc", "incorporated", "ltd", "limited", "llc", "corp", "corporation", "co", "company", "gmbh", "ag", "sa", "bv", "srl", "plc",
        "pty", "kg", "oy", "ab", "as", "the", "x64", "x86", "amd64", "arm64", "win64", "win32", "64bit", "32bit", "bit", "version",
    };

    // Words are asked for the same names many times in one scan (every folder against every program).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> WordCache = new(StringComparer.Ordinal);

    /// <summary>The words of a name, lower case, with noise, versions and anything in brackets removed.</summary>
    public static IReadOnlyList<string> Words(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        if (WordCache.TryGetValue(name, out var cached)) return cached;
        if (WordCache.Count > 50_000) WordCache.Clear();
        return WordCache[name] = ReadWords(name);
    }

    private static string[] ReadWords(string name)
    {
        var text = new StringBuilder(name.Length);
        int depth = 0;
        foreach (char c in name.ToLowerInvariant())
        {
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth = Math.Max(0, depth - 1);
            else if (depth == 0) text.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        var words = new List<string>();
        foreach (string word in text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Noise.Contains(word)) continue;
            if (word.All(char.IsAsciiDigit)) continue; // version parts
            if (word.Length > 1 && word[0] == 'v' && word[1..].All(char.IsAsciiDigit)) continue; // v2
            words.Add(word);
        }
        return [.. words];
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> CompactCache = new(StringComparer.Ordinal);

    /// <summary>The name reduced to letters and digits, for comparing "Epic Games" with "EpicGames".</summary>
    public static string Compact(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        if (CompactCache.TryGetValue(name, out var cached)) return cached;
        if (CompactCache.Count > 50_000) CompactCache.Clear();
        return CompactCache[name] = string.Concat(Words(name));
    }

    /// <summary>
    /// True when a folder name and a program (or publisher) name are the same thing: equal when reduced, or
    /// one starts with or contains the other and the shorter part is long enough to mean something.
    /// </summary>
    public static bool Same(string? folderName, string? programName)
    {
        string a = Compact(folderName), b = Compact(programName);
        if (a.Length < 2 || b.Length < 2) return false;
        if (a == b) return true;
        string shorter = a.Length <= b.Length ? a : b, longer = a.Length <= b.Length ? b : a;
        if (shorter.Length >= 4 && longer.StartsWith(shorter, StringComparison.Ordinal)) return true;
        if (shorter.Length >= 5 && longer.Contains(shorter, StringComparison.Ordinal)) return true;
        // "Contoso Studio" folder against "Contoso Studio Pro Suite": every word of the shorter is in the longer.
        var wa = Words(folderName);
        var wb = Words(programName);
        var (few, many) = wa.Count <= wb.Count ? (wa, wb) : (wb, wa);
        return few.Count >= 2 && few.All(w => many.Contains(w));
    }

    /// <summary>True when the names share a word of five letters or more: not a match, but a reason for doubt.</summary>
    public static bool Resembles(string? a, string? b)
    {
        var wb = Words(b);
        return Words(a).Any(w => w.Length >= 5 && wb.Contains(w));
    }

    // Words too common in program and publisher names to tie a folder to one ("Contoso Games" and "Fabrikam
    // Games" share nothing that matters).
    private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
    {
        "game", "games", "gaming", "studio", "studios", "software", "soft", "player", "client", "driver", "drivers", "package", "packages",
        "launcher", "update", "updater", "updates", "service", "services", "tool", "tools", "system", "systems", "digital", "media", "online",
        "entertainment", "interactive", "technologies", "technology", "tech", "network", "networks", "manager", "center", "centre", "helper",
        "edition", "audio", "video", "cloud", "desktop", "mobile", "remote", "control", "server", "plugin", "plugins", "support", "settings",
        "files", "file", "data", "user", "users", "apps", "application", "applications", "program", "programs", "free", "home",
        "professional", "plus", "premium", "standard", "lite", "beta", "demo", "runtime", "library", "framework", "communications",
        "communication", "group", "labs", "works", "solutions", "international", "global", "development", "developer", "developers",
        "team", "project", "save", "saves", "config", "local", "windows", "microsoft", "install", "installer", "setup", "utility",
        "utilities", "suite", "with", "from", "your", "corporation", "devices", "device", "printer", "scanner", "browser", "viewer",
        "editor", "reader", "maker", "creator", "assistant", "companion", "connect", "link", "sync", "share", "drive", "backup",
        "security", "antivirus", "office", "graphics", "sound", "music", "photo", "photos", "image", "images", "camera", "chat",
        "voice", "mail", "web", "internet", "open", "source", "x64", "x86", "64bit", "32bit", "unity", "unreal", "engine", "edge",
        "steam", "epic", "launch", "build", "release", "stable", "preview", "insider", "test", "testing", "shared", "common",
    };

    /// <summary>
    /// True when a folder name and a program's name or publisher share a word that means something: four
    /// letters or more, not a number, not a word common to many programs, not the account's name.
    /// "Endor_AG_Fanatec" and "FANATEC driver package" share "fanatec". A shared word is taken as a match on
    /// purpose: it keeps the folder off the leftover list, and a folder wrongly kept off costs little.
    /// </summary>
    public static bool SharesWord(string? folderName, string? programText)
    {
        var theirs = Words(programText);
        if (theirs.Count == 0) return false;
        foreach (string w in Words(folderName))
        {
            if (w.Length >= 4 && !CommonWords.Contains(w) && w != Account.Value && theirs.Contains(w)) return true;
        }
        return false;
    }

    private static readonly Lazy<string> Account = new(() => Environment.UserName.ToLowerInvariant());

    /// <summary>
    /// True when a folder's name ties it to this program: the same name, or a meaningful shared word with
    /// its name or its publisher. Used by the finder and again by the engine at the second press.
    /// </summary>
    public static bool Ties(string? folderName, InstalledProgram program) =>
        Same(folderName, program.DisplayName) || SharesWord(folderName, program.DisplayName) || SharesWord(folderName, program.Publisher);

    // Folders that are Windows', a driver's, a runtime's or shared, by their name. Never reported, and never
    // offered for removal even when a trace search finds them.
    private static readonly string[] SystemPrefixes =
    [
        "microsoft", "windows", "msbuild", "nvidia", "amd", "ati ", "intel", "realtek", "dotnet", "pctuner", "package cache", "packages",
        "common files", "windowsapps", "temp", "tmp", "internet explorer", "reference assemblies", "modifiablewindowsapps",
        "uninstall information", "msecache", "iis", "usoshared", "usoprivate", "ssh", "comms", "softwaredistribution", "regid.",
        "application data", "desktop", "documents", "start menu", "templates", "crashdumps", "crashpad", "d3dscache", "diagnostics",
        "connecteddevicesplatform", "peerdistrepub", "publishers", "isolatedstorage", "virtualstore", "assembly", "history",
        "inetcache", "inetcookies", "cache", "caches", "logs", "log", "programs", "fontcache", "fonts", "nuget", "npm", "pip",
        "squirreltemp", "elevateddiagnostics", "deliveryoptimization", "sru", "wer", "gameinput", "ms-playwright", "onedrive",
        "accessibility", "administrative tools", "maintenance", "startup", "system tools", "windows powershell", "games",
        "packagemanagement", "downloaded installations", "installer", "installshield installation information", "oem", "dell",
        "hp", "lenovo", "asus", "msi", "gigabyte", "asrock", "dolby", "dts", "waves", "conexant", "synaptics", "elan", "qualcomm",
        "mediatek", "broadcom", "killer", "marvell", "vulkanrt", "vulkan", "openal", "physx", "directx", "xbox", "edge",
        "defender", "security", "default", "public", "all users", "users", "system", "system32", "config", "data", "settings",
        "backup", "backups", "recovery", "boot", "drivers", "driver", "license", "licenses", "licensing", "shared", "sharedcache",
        "common", "runtime", "runtimes", "redist", "vcredist", "sdk", "sdks", "tools", "bin", "lib", "app", "apps", "local",
        "roaming", "locallow", "low", "updates", "update", "updater", "setup", "install", "installs", "downloads", "cef", "electron",
        "hyper-v", "pchealthcheck", "accessories", "voiceaccess", "speech", "servicehub", "performancedata", "persistentstorage",
        "featurestatus", "digitalentitlements", "inethistory", "userprofile", "identitynexusintegration", "toastnotificationmanagercompat",
        "my games", "saved games", "a-volute", "nahimic", "difx", "ene", "logishrd", "whesvc", "unp", "safenet", "sentinel",
        "unknown organization", "default company", "defaultcompany",
    ];

    // Launchers, shared vendor folders, security software and anti-cheat: kept out of the general scan because
    // they hold several programs, game libraries or protection the user may still rely on. A trace search for
    // one by name still lists and offers them.
    private static readonly string[] QuietPrefixes =
    [
        "java", "oracle", "chocolatey", "scoop", "winget", "github", "git", "docker", "wsl", "python", "node", "nodejs", "jetbrains",
        "vs ", "visual studio", "vscode", "code", "unity", "epic", "steam", "battle.net", "blizzard", "origin", "ea ", "electronic arts",
        "ubisoft", "rockstar games", "riot", "gog", "mozilla", "google", "adobe", "apple", "kaspersky", "avast", "avg", "norton",
        "mcafee", "bitdefender", "eset", "malwarebytes", "symantec", "trend micro", "sophos", "webroot", "anticheat", "easyanticheat",
        "battleye", "vanguard", "faceit", "logitech", "lghub", "razer", "corsair", "steelseries", "nzxt", "evga", "creative", "wacom",
        "fanatec", "unity technologies", "unreal", "unrealengine", "epicgames", "ea desktop", "eadesktop", "ea games", "origin games",
        "steamapps", "steamlibrary", "openvr", "steamvr", "oculus", "meta",
    ];

    // Parts of names that mark a cache, a log or a crash reporter: shared helpers, never a program's whole folder.
    private static readonly string[] AllowParts = ["cache", "crash", "telemetry", "sentry", "temp", "logs", "diagnostic", "dump", "shader"];

    // "en-US", "zh-hans", "sr-Latn-BA": a program's language folder, never a program.
    private static bool LooksLikeLanguage(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"^[a-z]{2,3}(-[a-z0-9]{2,4}){1,2}$");

    /// <summary>True when a folder of this name is never reported by the general scan, whatever else is known about it.</summary>
    public static bool Allowed(string folderName) => IsSystem(folderName) || Matches(folderName.Trim().ToLowerInvariant(), QuietPrefixes);

    /// <summary>
    /// True when a folder of this name is Windows', a driver's, a runtime's or a cache, by its name: never
    /// offered for removal, not even by a trace search.
    /// </summary>
    public static bool IsSystem(string folderName)
    {
        string name = folderName.Trim().ToLowerInvariant();
        if (name.Length <= 3 || name[0] is '.' or '{' or '$' or '_' or '~') return true; // too short to tie to anything; hidden; ids
        if (Guid.TryParse(name, out _)) return true;
        if (AllowParts.Any(p => name.Contains(p, StringComparison.Ordinal))) return true;
        if (LooksLikeLanguage(name)) return true;
        return Matches(name, SystemPrefixes);
    }

    private static bool Matches(string name, string[] prefixes)
    {
        foreach (string prefix in prefixes)
        {
            if (prefix.EndsWith(' ') || prefix.EndsWith('.'))
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal) || name == prefix.TrimEnd(' ', '.')) return true;
            }
            else if (name == prefix || name.StartsWith(prefix + " ", StringComparison.Ordinal) || name.StartsWith(prefix + ".", StringComparison.Ordinal)
                     || name.StartsWith(prefix + "-", StringComparison.Ordinal) || name.StartsWith(prefix + "_", StringComparison.Ordinal)
                     || (prefix.Length >= 5 && name.StartsWith(prefix, StringComparison.Ordinal)))
                return true;
        }
        return false;
    }
}
