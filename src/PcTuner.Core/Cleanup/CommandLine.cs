namespace PcTuner.Core.Cleanup;

/// <summary>
/// Finds the program file a command line starts, when that can be said for certain. Anything it cannot read
/// with confidence gives null and is never judged: a bare name found through the search path, a path
/// relative to somewhere, the kernel's <c>\SystemRoot\</c> form, and the shared hosts (svchost, rundll32,
/// msiexec, cmd...) whose own file always exists and whose real target is an argument.
/// </summary>
public static class CommandLine
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe", "rundll32.exe", "msiexec.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
        "conhost.exe", "explorer.exe", "mshta.exe", "regsvr32.exe", "dllhost.exe", "taskhostw.exe", "wsl.exe", "javaw.exe", "java.exe",
    };

    private static readonly string[] Extensions = [".exe", ".com", ".bat", ".cmd", ".lnk", ".dll", ".sys", ".vbs", ".js", ".ps1", ".msc", ".cpl", ".scr"];

    /// <summary>
    /// The full path of the file the command starts, or null when it cannot be said for certain.
    /// An unquoted command with spaces is read as CreateProcess reads it: each space-delimited prefix in turn
    /// (with ".exe" added when it has no extension), the first that is a file wins. With
    /// <paramref name="probe"/> a prefix that cannot be checked (Unknown) also wins, so it is never judged
    /// missing; only when no prefix is there is the first one with a program extension given, as missing.
    /// Without <paramref name="probe"/> the first prefix with a program extension is given.
    /// </summary>
    public static string? ImageOf(string? command, Func<string, string>? expand = null, Func<string, (PathState State, bool Folder)>? probe = null)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string text = (expand ?? Environment.ExpandEnvironmentVariables)(command.Trim());
        if (text.StartsWith(@"\??\", StringComparison.Ordinal)) text = text[4..];

        string? image;
        if (text.StartsWith('"'))
        {
            int close = text.IndexOf('"', 1);
            if (close < 0) return null;
            image = Plain(text[1..close]);
        }
        else
        {
            image = null;
            string? firstWithExtension = null;
            var heads = new List<string>();
            for (int space = text.IndexOf(' '); space >= 0; space = text.IndexOf(' ', space + 1)) heads.Add(text[..space]);
            heads.Add(text);
            foreach (string head in heads)
            {
                bool extension = HasExtension(head);
                if (extension && firstWithExtension is null && Plain(head) is { } plain) firstWithExtension = plain;
                if (probe is null) continue;
                string? candidate = Plain(extension ? head : head + ".exe");
                if (candidate is null) continue;
                var (state, folder) = probe(candidate);
                if (state == PathState.Unknown || (state == PathState.Exists && !folder))
                {
                    image = candidate;
                    break;
                }
            }
            image ??= firstWithExtension;
        }

        if (image is null) return null;
        if (Hosts.Contains(Path.GetFileName(image))) return null;
        return image;
    }

    /// <summary>A <paramref name="probe"/> for <see cref="ImageOf"/> from file facts.</summary>
    public static Func<string, (PathState, bool)> ProbeWith(IFileFacts files) => path =>
    {
        var state = files.Probe(path, out var attributes);
        return (state, attributes.HasFlag(FileAttributes.Directory));
    };

    private static bool HasExtension(string head) => Extensions.Any(e => head.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>The text as a plain full path on a drive letter, or null.</summary>
    private static string? Plain(string candidate)
    {
        string image = candidate.Trim();
        if (image.Length < 4 || !char.IsAsciiLetter(image[0]) || image[1] != ':' || image[2] != '\\') return null;
        if (image.IndexOf(':', 2) >= 0 || image.Contains('/') || image.IndexOfAny(['*', '?', '<', '>', '|', '"']) >= 0) return null;
        if (image.Split('\\').Any(p => p is "." or "..")) return null;
        return image;
    }
}
