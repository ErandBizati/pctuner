namespace PcTuner.Core.Cleanup;

/// <summary>A file a running process was started from or has loaded.</summary>
public sealed record InUseFile(int Pid, string ProcessName, string Path, bool IsModule);

/// <summary>Everything <see cref="PathGuard"/> checks a path against. Built fresh for every check that leads to an action.</summary>
public sealed class GuardContext
{
    public required IKnownFolders Folders { get; init; }
    public required IFileFacts Files { get; init; }

    /// <summary>PcTuner's own install folder and data folder: nothing in them is ever removed.</summary>
    public IReadOnlyList<string> OwnFolders { get; init; } = [];

    /// <summary>Files running processes were started from or have loaded. Only those at or under the path matter.</summary>
    public IReadOnlyList<InUseFile> InUse { get; init; } = [];

    /// <summary>How many processes could not be looked into (elevated or protected), to say so beside a verdict.</summary>
    public int UninspectedProcesses { get; init; }
}

/// <summary>The guard's answer. <see cref="Path"/> is the normalised path when the input could be read as one.</summary>
public sealed record PathVerdict(bool Allowed, string Reason, string Path)
{
    public static PathVerdict Refuse(string reason, string path) => new(false, reason, path);
}

/// <summary>
/// Says whether one path may be moved to the Recycle Bin, and why not. Every removal in PcTuner, from the
/// leftover list and from the drive map, passes through <see cref="Check"/> at the first press, at the
/// second press and once more immediately before Windows is asked to move it.
///
/// The rules, in the order they are checked (the first that applies is the reason given):
///  1. the text must be a plain full path on a drive letter: no network (<c>\\server</c>) or device
///     (<c>\\?\</c>, <c>\\.\</c>) forms, no forward slashes, no drive-relative <c>C:x</c>, no second colon
///     (an alternate data stream), no <c>.</c> or <c>..</c> parts, no part ending in a dot or a space, no
///     device names (CON, NUL, COM1...), no 8.3 short names (the path must widen back to itself), and
///     shorter than 260 characters;
///  2. it must be on a fixed local drive that is not a <c>subst</c> alias, and not a drive root;
///  3. never the Windows folder or anything in it; never PcTuner's own folders or anything in them;
///     never the drive-level system folders (Recycle Bin, System Volume Information, Recovery, page files);
///     on every drive, never these at its top or anything in them: WindowsApps, WpSystem, XboxGames,
///     .GamingRoot, Program Files, Program Files (x86), ProgramData, Windows and Hyper-V (where they are
///     Windows' own known folders, rule 4 and the engine judge them instead); never a folder Xbox installs
///     games in (named by the drive's .GamingRoot), nor a folder below the top that holds a .GamingRoot, an
///     AppxManifest.xml or a MicrosoftGame.config (an installed Store or Xbox game or app), nor anything in one;
///  4. never a protected folder itself, nor any folder that contains one: Program Files, Program Files
///     (x86), ProgramData, Users, every profile there (Public and Default too), and in each profile AppData,
///     Local, Roaming, LocalLow, Desktop, Documents, Downloads, Pictures, Music, Videos, OneDrive, Saved
///     Games; also every known folder where Windows says it really is (a Documents redirected to D: is
///     protected on D:), and the Start menu and Startup folders;
///  5. nothing that is a link or junction, or is reached through one (every folder from the drive root
///     down is looked at); and something must be there now (links inside a folder are found by the
///     engine's walk, <see cref="FolderMeasure.Links"/>, and refused there);
///  6. nothing a running process was started from or has loaded from (the supplied list).
///
/// Paths are compared without case, part by part: <c>C:\Program Files2</c> is not inside <c>C:\Program Files</c>.
/// </summary>
public static class PathGuard
{
    public const int MaxLength = 259;

    private static readonly string[] Devices = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$"];

    // At the top of every drive: Windows' own, removed from nowhere.
    private static readonly string[] DriveSystemNames =
        ["$Recycle.Bin", "System Volume Information", "Recovery", "$WinREAgent", "$SysReset", "$Windows.~BT", "$Windows.~WS",
         "pagefile.sys", "hiberfil.sys", "swapfile.sys", "Config.Msi", "Boot", "bootmgr", "Documents and Settings"];

    private const string StoreReason = "an installed Store or Xbox game or app";
    private const string StoreStep = "Remove it from Windows' Installed apps or the Xbox app.";

    // At the top of every drive, by name, with what they are: installed Store and Xbox games and apps, programs,
    // virtual machines and another Windows. On the drive where Windows itself keeps Program Files or ProgramData
    // these are its known folders and are judged as such (items inside them are an administrator's).
    private static readonly (string Name, string What, string Step)[] DriveRootFolders =
    [
        ("WindowsApps", StoreReason, StoreStep),
        ("WpSystem", StoreReason + " (its data)", StoreStep),
        ("XboxGames", StoreReason, StoreStep),
        (".GamingRoot", "the marker Xbox uses for its games folder on this drive", StoreStep),
        ("Program Files", "where programs are installed", "Uninstall them from Windows' Installed apps."),
        ("Program Files (x86)", "where programs are installed", "Uninstall them from Windows' Installed apps."),
        ("ProgramData", "where programs keep data shared by every account", "That is an administrator's to remove."),
        ("Windows", "a Windows installation", "PcTuner never removes anything there."),
        ("Hyper-V", "where Hyper-V keeps virtual machines and their disks", "Remove a virtual machine in Hyper-V Manager, not by deleting its files."),
    ];

    /// <summary>The marker file Xbox puts at the top of a drive (and can put in a folder) that holds its games.</summary>
    public const string GamingRootName = ".GamingRoot";

    // The parts of a profile, wherever the profile is, that are protected by their usual names as well.
    private static readonly string[] ProfileParts =
        ["AppData", @"AppData\Local", @"AppData\Roaming", @"AppData\LocalLow", @"AppData\Local\Programs", @"AppData\Local\Temp",
         "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "OneDrive", "Saved Games", "Favorites", "Contacts",
         "Links", "Searches", @"AppData\Roaming\Microsoft\Windows\Start Menu", @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs",
         @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"];

    /// <summary>Whether <paramref name="path"/> may be removed, and the reason in a sentence when not.</summary>
    public static PathVerdict Check(string? path, GuardContext context)
    {
        if (ShapeProblem(path, context.Files, out string full) is { } shape) return PathVerdict.Refuse(shape, path ?? "");

        if (full.Length <= 3) return PathVerdict.Refuse($"{full} is the root of a drive.", full);

        var drive = context.Files.DriveType(full[..3]);
        if (drive != DriveType.Fixed)
            return PathVerdict.Refuse($"{full[..2]} is not a fixed local drive ({Describe(drive)}). PcTuner only removes items on the PC's own drives.", full);
        if (context.Files.IsSubstituted(full[..3]))
            return PathVerdict.Refuse($"{full[..2]} is a substituted drive (subst), another name for a folder elsewhere. Use the folder's real path.", full);

        if (ProtectedProblem(full, context) is { } guarded) return PathVerdict.Refuse(guarded, full);

        // Every folder from the drive root down, and the item itself: none may be a link.
        string[] parts = full[3..].Split('\\');
        string walk = full[..2];
        for (int i = 0; i < parts.Length; i++)
        {
            walk += "\\" + parts[i];
            var state = context.Files.Probe(walk, out var attributes);
            bool last = i == parts.Length - 1;
            if (state == PathState.Missing)
                return PathVerdict.Refuse(last ? $"There is nothing at {full} now." : $"{walk} does not exist, so there is nothing at {full}.", full);
            if (state == PathState.Unknown)
                return PathVerdict.Refuse($"{walk} could not be examined, so PcTuner cannot be sure what removing {full} would touch.", full);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                return PathVerdict.Refuse(last
                    ? $"{full} is a link or junction to somewhere else. Removing it could affect what it points to, so PcTuner leaves it."
                    : $"{full} is reached through {walk}, which is a link or junction. PcTuner does not remove anything reached through a link.", full);
        }

        foreach (var use in context.InUse)
        {
            if (!Same(use.Path, full) && !Under(use.Path, full)) continue;
            return PathVerdict.Refuse(use.IsModule
                ? $"{use.ProcessName} (process {use.Pid}) has {use.Path} loaded. Close it first."
                : $"{use.ProcessName} (process {use.Pid}) is running from {use.Path}. Close it first.", full);
        }

        return new PathVerdict(true, "", full);
    }

    /// <summary>True when <paramref name="child"/> is strictly inside <paramref name="folder"/>, compared part by part without case.</summary>
    public static bool Under(string child, string folder)
    {
        string parent = folder.Length > 3 ? folder.TrimEnd('\\') : folder;
        if (!parent.EndsWith('\\')) parent += "\\";
        return child.Length > parent.Length && child.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when both name the same path, ignoring case and a trailing backslash.</summary>
    public static bool Same(string a, string b) =>
        string.Equals(a.Length > 3 ? a.TrimEnd('\\') : a, b.Length > 3 ? b.TrimEnd('\\') : b, StringComparison.OrdinalIgnoreCase);

    public static bool SameOrUnder(string child, string folder) => Same(child, folder) || Under(child, folder);

    /// <summary>
    /// The text as a full path, or the reason it cannot be read as one PcTuner would act on. Exposed so the
    /// finder and the engine read paths exactly as the guard does.
    /// </summary>
    public static string? ShapeProblem(string? path, IFileFacts files, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(path)) return "No path was given.";
        if (path.Any(char.IsControl)) return "The path holds a control character.";
        // Before the character check: \\?\ and \??\ hold a '?', and the device form is the better reason.
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            return "That is a device path (\\\\?\\ or \\\\.\\). PcTuner only removes items named by an ordinary path like C:\\folder.";
        if (path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0) return "The path holds a character a file name cannot have.";
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "That is a network path. PcTuner only removes items on this PC's own drives.";
        if (path.Contains('/')) return "The path uses forward slashes. PcTuner only takes ordinary Windows paths.";
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return @"That is not a full path starting with a drive letter, like C:\folder.";
        if (path.IndexOf(':', 2) >= 0) return "The path has a second colon, which names an alternate data stream inside a file. PcTuner does not remove those.";
        if (path.Length > MaxLength) return $"The path is longer than {MaxLength} characters; Windows' Recycle Bin call cannot take it.";

        string trimmed = path.Length > 3 ? path.TrimEnd('\\') : path;
        if (trimmed.Length > 3)
        {
            bool shortName = false;
            foreach (string part in trimmed[3..].Split('\\'))
            {
                if (part.Length == 0) return "The path has an empty part (two backslashes together).";
                if (part is "." or "..") return "The path has a relative part (. or ..).";
                if (part[^1] is ' ' or '.') return "A part of the path ends with a space or a dot, which Windows would read as a different name.";
                if (IsDeviceName(part)) return $"\"{part}\" is a device name, not a file or folder.";
                int tilde = part.IndexOf('~');
                if (tilde >= 0 && tilde + 1 < part.Length && char.IsAsciiDigit(part[tilde + 1])) shortName = true;
            }
            // C:\PROGRA~1 is Program Files: the path must widen to exactly itself. Where Windows cannot widen it
            // (it does not exist), a part that looks like a short name is refused.
            string? wide = files.LongPath(trimmed);
            if (wide is not null ? !string.Equals(wide.TrimEnd('\\'), trimmed, StringComparison.OrdinalIgnoreCase) : shortName)
                return "The path uses a short (8.3) name. Give the full name of each folder.";
        }

        string resolved;
        try
        {
            resolved = Path.GetFullPath(trimmed);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Windows cannot read that as a path.";
        }
        if (resolved.Length > 3) resolved = resolved.TrimEnd('\\');
        if (!string.Equals(resolved, trimmed, StringComparison.OrdinalIgnoreCase)) return "Windows reads that as a different path than the one written.";
        full = char.ToUpperInvariant(resolved[0]) + resolved[1..];
        return null;
    }

    private static string? ProtectedProblem(string full, GuardContext context)
    {
        var known = context.Folders;

        // Inside these, nothing at all.
        if (Clean(known.Get(KnownFolder.Windows)) is { } windows && SameOrUnder(full, windows))
            return $"{full} is part of Windows ({windows}). PcTuner never removes anything there.";
        foreach (string own in context.OwnFolders)
        {
            if (Clean(own) is { } mine && (SameOrUnder(full, mine) || Under(mine, full)))
                return $"{full} is or holds PcTuner's own folder ({mine}).";
        }
        string root = full[..3];
        foreach (string name in DriveSystemNames)
        {
            if (SameOrUnder(full, root + name)) return $"{full} is one of Windows' own items at the top of the drive.";
        }
        if (Clean(known.Get(KnownFolder.ProgramFiles)) is { } pf && SameOrUnder(full, pf + @"\WindowsApps"))
            return $"{full} is where Windows keeps Store apps. Remove those from Windows' Installed apps.";
        foreach (var (name, what, step) in DriveRootFolders)
        {
            string top = root + name;
            if (!SameOrUnder(full, top) || IsKnown(known, top)) continue;
            return Same(full, top) ? $"{full} is {what}. {step}" : $"{full} is inside {top}, {what}. {step}";
        }
        if (StoreProblem(full, context.Files) is { } store) return store;

        // These, and any folder that holds one of them.
        foreach (var (folder, label) in Roots(known))
        {
            if (Same(full, folder)) return $"{full} is {label}. PcTuner removes items inside it, never the folder itself.";
            if (Under(folder, full)) return $"{full} holds {label} ({folder}). PcTuner never removes a folder that contains it.";
        }
        return null;
    }

    /// <summary>Whether a folder is where one of Windows' known folders really is (C:\Program Files, C:\ProgramData...).</summary>
    private static bool IsKnown(IKnownFolders known, string folder)
    {
        foreach (KnownFolder kind in Enum.GetValues<KnownFolder>())
            if (Clean(known.Get(kind)) is { } k && Same(k, folder)) return true;
        return false;
    }

    /// <summary>
    /// Installed Store and Xbox games and apps: the folders named in a <c>.GamingRoot</c> at the top of the drive
    /// (usually just XboxGames, refused by name as well), and the path itself or any folder above it below the
    /// top that holds a <c>.GamingRoot</c>, an <c>AppxManifest.xml</c> or a <c>MicrosoftGame.config</c>. A
    /// <c>.GamingRoot</c> at the top of the drive does not make the whole drive a games folder. (Such files deeper
    /// inside a folder are found by the engine's walk, <see cref="FolderMeasure.StoreApps"/>.)
    /// </summary>
    private static string? StoreProblem(string full, IFileFacts files)
    {
        string root = full[..3];
        foreach (string named in GamingFolders(files.ReadSmall(root + GamingRootName, 4096)))
        {
            string games = root + named;
            if (SameOrUnder(full, games)) return Same(full, games)
                ? $"{full} is the folder Xbox installs games in ({root}{GamingRootName} names it). {StoreStep}"
                : $"{full} is inside {games}, the folder Xbox installs games in. {StoreStep}";
        }
        string[] parts = full[3..].Split('\\');
        string walk = full[..2];
        for (int i = 0; i < parts.Length; i++)
        {
            walk += "\\" + parts[i];
            foreach (string marker in (string[])[GamingRootName, "AppxManifest.xml", "MicrosoftGame.config"])
            {
                if (files.Probe(walk + "\\" + marker, out var attributes) != PathState.Exists || attributes.HasFlag(FileAttributes.Directory)) continue;
                return Same(full, walk)
                    ? $"{full} holds {marker}, so it is {StoreReason}. {StoreStep}"
                    : $"{full} is inside {walk}, which holds {marker}, so it is part of {StoreReason}. {StoreStep}";
            }
        }
        return null;
    }

    /// <summary>
    /// The folders a <c>.GamingRoot</c> names: after an 8-byte header ("RGBX" and a count), names in UTF-16, each
    /// ending in a zero. Only plain names relative to the drive's top are taken; anything else is ignored.
    /// </summary>
    public static IEnumerable<string> GamingFolders(byte[]? marker)
    {
        if (marker is null || marker.Length < 10 || marker[0] != (byte)'R' || marker[1] != (byte)'G' || marker[2] != (byte)'B' || marker[3] != (byte)'X') yield break;
        string text = System.Text.Encoding.Unicode.GetString(marker, 8, (marker.Length - 8) & ~1);
        foreach (string raw in text.Split('\0'))
        {
            string name = raw.Trim().Trim('\\');
            if (name.Length == 0 || name.Length > 200 || name.Any(char.IsControl) || name.Contains(':') || name.Contains('/')
                || name.Split('\\').Any(part => part.Length == 0 || part is "." or "..")) continue;
            yield return name;
        }
    }

    private static IEnumerable<(string Folder, string Label)> Roots(IKnownFolders known)
    {
        foreach (KnownFolder kind in Enum.GetValues<KnownFolder>())
        {
            if (kind == KnownFolder.Windows) continue;
            if (Clean(known.Get(kind)) is { } path) yield return (path, Label(kind));
        }

        // Every profile, by the usual names, whether or not it is this account's.
        foreach (string profile in known.ProfileFolders())
        {
            if (Clean(profile) is not { } p) continue;
            yield return (p, "a user profile");
            foreach (string part in ProfileParts) yield return (p + "\\" + part, $"a profile's {part} folder");
        }
    }

    private static string Label(KnownFolder kind) => kind switch
    {
        KnownFolder.ProgramFiles => "the Program Files folder",
        KnownFolder.ProgramFilesX86 => "the Program Files (x86) folder",
        KnownFolder.ProgramFilesCommon => "the Common Files folder",
        KnownFolder.ProgramData => "the ProgramData folder",
        KnownFolder.UserProfiles => "the folder that holds every account (Users)",
        KnownFolder.Public => "the Public profile",
        KnownFolder.Profile => "your profile folder",
        KnownFolder.RoamingAppData => "AppData\\Roaming",
        KnownFolder.LocalAppData => "AppData\\Local",
        KnownFolder.LocalAppDataLow => "AppData\\LocalLow",
        KnownFolder.UserProgramFiles => "AppData\\Local\\Programs",
        KnownFolder.SavedGames => "the Saved Games folder",
        KnownFolder.StartMenu or KnownFolder.CommonStartMenu => "a Start menu folder",
        KnownFolder.Programs or KnownFolder.CommonPrograms => "a Start menu Programs folder",
        KnownFolder.Startup or KnownFolder.CommonStartup => "a Startup folder",
        KnownFolder.PublicDesktop => "the Public desktop",
        _ => $"your {kind} folder",
    };

    /// <summary>A known folder's path made comparable, or null when it is not a plain drive-letter path.</summary>
    private static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\') return null;
        try
        {
            string full = Path.GetFullPath(path);
            return full.Length > 3 ? full.TrimEnd('\\') : full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsDeviceName(string part)
    {
        int dot = part.IndexOf('.');
        string name = (dot < 0 ? part : part[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (Devices.Contains(name)) return true;
        return name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
               && (char.IsAsciiDigit(name[3]) || name[3] is '¹' or '²' or '³');
    }

    private static string Describe(DriveType type) => type switch
    {
        DriveType.Removable => "a removable drive",
        DriveType.Network => "a network drive",
        DriveType.CDRom => "an optical drive",
        DriveType.Ram => "a RAM disk",
        DriveType.NoRootDirectory => "no such drive",
        _ => "of a kind Windows does not report",
    };
}
