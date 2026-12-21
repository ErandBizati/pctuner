using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PcTuner.Core.Store;

/// <summary>
/// Where PcTuner keeps what it remembers. Normally <c>%LOCALAPPDATA%\PcTuner</c>; the environment variable
/// <c>PCTUNER_DATA</c> points it somewhere else, which is how tests and capture runs stay away from the real
/// files. Nothing in this folder leaves the PC.
///
/// One program writes each file, so two writers can never interleave:
///   collector: health.json, ledger.json, spikes.json, history\*.jsonl, sessions.json
///   dashboard: settings.json, fixes.json, cleanup.json
///
/// The variable is input from outside the program, so it is checked before it is believed (see
/// <see cref="Resolve"/>). A value that fails is ignored, the normal folder is used, and the reason is
/// written to the log when the log starts. Nothing here throws: this is read while other classes are
/// being set up, where an exception would stop the program before it could say why.
/// </summary>
public static class DataFolder
{
    public const string Variable = "PCTUNER_DATA";

    private static readonly object Gate = new();
    private static string? _lastChosen;
    private static string _lastRoot = "";
    private static string? _problem;

    /// <summary>The folder used when the variable is not set, or is set to something that was refused.</summary>
    public static string Default => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcTuner");

    /// <summary>Why the variable's value was refused, as a sentence for the log; null when it was not.</summary>
    public static string? OverrideProblem
    {
        get
        {
            _ = Root;
            lock (Gate) return _problem;
        }
    }

    public static string Root
    {
        get
        {
            string? chosen;
            try
            {
                chosen = Environment.GetEnvironmentVariable(Variable);
            }
            catch (SecurityException)
            {
                chosen = null;
            }

            lock (Gate)
            {
                // Checked once per value: the answer must not change under a program that is already using it.
                if (chosen == _lastChosen && _lastRoot.Length > 0) return _lastRoot;
                string? problem = null;
                string root = string.IsNullOrWhiteSpace(chosen) ? Default : Resolve(chosen, out problem);
                _lastChosen = chosen;
                _lastRoot = root;
                _problem = problem is null ? null : $"{Variable} was ignored and {root} is used instead: {problem}";
                return root;
            }
        }
    }

    /// <summary>The full path of a file or sub-folder in the data folder. Does not create anything.</summary>
    public static string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>
    /// The folder to use for a value of the variable: the value itself when it is acceptable, otherwise
    /// <see cref="Default"/> with <paramref name="problem"/> saying why. Accepted is:
    ///
    ///  - a full path on a drive letter (<c>D:\data\pctuner</c>). Not a network share (<c>\\server\...</c>),
    ///    not a device path (<c>\\?\</c>, <c>\\.\</c>), not relative, no <c>.</c> or <c>..</c> parts, no
    ///    device names, no second colon;
    ///  - on a local drive, not a mapped network drive;
    ///  - if the folder exists: a real folder, not a link or junction to somewhere else, and owned by the
    ///    account this program runs as;
    ///  - if it does not exist yet: the nearest folder above it that does exist is not a link either.
    ///
    /// The checks look at the folder once, now. A program running as the same user can swap the folder for
    /// a link afterwards; that program could also write wherever PcTuner can, so nothing is lost to it.
    /// Folders further up the path are not examined. Never throws.
    /// </summary>
    public static string Resolve(string chosen, out string? problem)
    {
        try
        {
            problem = Problem(chosen, out string full);
            return problem is null ? full : Default;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Anything unexpected about the folder is a reason not to use it, never a reason to stop.
            problem = $"the folder could not be checked ({e.GetType().Name}: {e.Message})";
            return Default;
        }
    }

    private static string? Problem(string chosen, out string full)
    {
        full = "";
        string path = chosen.Replace('/', '\\');
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
            return "it holds a character a folder name cannot have";
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "it is a network or device path, not a folder on this PC";
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return @"it is not a full path starting with a drive letter, like D:\folder";
        if (path.IndexOf(':', 2) >= 0) return "it has a second colon";
        if (path.Length > 3) path = path.TrimEnd('\\');

        if (path.Length > 3)
        {
            foreach (string part in path[3..].Split('\\'))
            {
                if (part.Length == 0) return "it has an empty part";
                if (part is "." or "..") return "it has a relative part (. or ..)";
                if (part[^1] is ' ' or '.') return "a part of it ends with a space or a dot";
                if (IsDeviceName(part)) return $"\"{part}\" is a device name, not a folder";
            }
        }

        full = Path.GetFullPath(path);
        if (!string.Equals(full, path, StringComparison.OrdinalIgnoreCase)) return "Windows reads it as a different path than the one written";

        var drive = new DriveInfo(full[..3]);
        if (drive.DriveType is DriveType.Network) return "it is on a network drive";
        if (drive.DriveType is DriveType.NoRootDirectory or DriveType.Unknown) return "there is no such drive";

        if (File.Exists(full)) return "it is a file, not a folder";
        if (Directory.Exists(full))
        {
            if (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)) return "it is a link to another folder";

            using var me = WindowsIdentity.GetCurrent();
            var owner = new DirectoryInfo(full).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            return owner is not null && (owner == me.User || owner == me.Owner) ? null : "the folder belongs to another account";
        }

        // Not there yet: it will be created, by this account. What it is created inside must be a real folder.
        for (string? above = Path.GetDirectoryName(full); above is not null; above = Path.GetDirectoryName(above))
        {
            if (!Directory.Exists(above)) continue;
            return File.GetAttributes(above).HasFlag(FileAttributes.ReparsePoint) ? "the folder it would be created in is a link to another folder" : null;
        }
        return null;
    }

    private static bool IsDeviceName(string part)
    {
        int dot = part.IndexOf('.');
        string name = (dot < 0 ? part : part[..dot]).ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
               || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(name[3]));
    }
}
