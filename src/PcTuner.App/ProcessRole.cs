using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcTuner.App;

/// <summary>
/// What one process of a program is for, such as "renderer" or "service Themes". It is read from the command
/// line, and only the role is kept: command lines can hold passwords and tokens, so none is shown or stored.
///
/// It means opening the process, with the least access that works, which the collector never does. It happens
/// only for programs the user opens in the memory view, and never for the app the analysis is centred on:
/// anti-cheat software watches who opens a game.
/// </summary>
public static class ProcessRole
{
    private const int QueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int infoClass, IntPtr info, int length, out int returned);

    /// <summary>The role of a running process, or null when it cannot be told.</summary>
    public static string? Read(int pid)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle.IsInvalid) return null;

        const int size = 64 << 10; // a command line is at most 32,767 characters
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _) != 0) return null;
            int bytes = (ushort)Marshal.ReadInt16(buffer);
            IntPtr text = Marshal.ReadIntPtr(buffer, 8);
            return text == IntPtr.Zero ? null : Describe(Marshal.PtrToStringUni(text, bytes / 2));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// "main process" for the one listed process without a role, when the others have one: a browser's own
    /// process says nothing in its command line, but its children do. Null when that would be a guess.
    /// </summary>
    public static string? MainProcess(int pid, IReadOnlyList<int> listed, IReadOnlyDictionary<int, string?> roles)
    {
        var without = listed.Where(p => roles.GetValueOrDefault(p) is null).ToList();
        bool othersHave = listed.Any(p => p != pid && roles.GetValueOrDefault(p) is not null);
        return without.Count == 1 && without[0] == pid && othersHave ? "main process" : null;
    }

    /// <summary>Works out the role from a command line. Null when nothing in it says.</summary>
    public static string? Describe(string commandLine)
    {
        string[] args = Split(commandLine);
        string? Value(string name) => Array.Find(args, a => a.StartsWith(name, StringComparison.OrdinalIgnoreCase))?[name.Length..];
        string exe = args.Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(args[0].Trim('"')).ToLowerInvariant() : "";

        // Browsers and Electron apps: Chrome, Edge, Discord, Steam, VS Code, Claude and others.
        if (Value("--type=") is { } type)
        {
            if (Value("--utility-sub-type=") is { } sub)
                return Spaced(sub.Split('.')[^1].Replace("Service", "", StringComparison.Ordinal)).ToLowerInvariant() + " service";
            return type switch
            {
                "renderer" when Array.Exists(args, a => a == "--extension-process") => "extension",
                "renderer" => "page or tab",
                "gpu-process" => "graphics",
                "crashpad-handler" => "crash reporter",
                "utility" => "helper",
                _ => Spaced(type.Replace('-', ' ')),
            };
        }

        // Claude Code runs each session as its own process beside the Claude app, with no "--type".
        if (args.Length > 0 && args[0].Contains(@"\claude-code\", StringComparison.OrdinalIgnoreCase)) return "Claude Code session";

        if (exe == "svchost" && Array.IndexOf(args, "-s") is >= 0 and var s && s + 1 < args.Length) return $"service {args[s + 1]}";
        if (exe is "node" or "python" or "pythonw" or "deno" or "bun" && Script(args) is { } script) return $"runs {script}";
        return null;
    }

    /// <summary>The script or module a script runtime was started with: the first argument that is not an option.</summary>
    private static string? Script(string[] args)
    {
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i].Trim('"');
            if (arg.Length == 0) continue;
            if (!arg.StartsWith('-')) return System.IO.Path.GetFileName(arg) is { Length: > 0 } name ? name : null;
            // "-m module" names what runs; other short options with a separate value are not worth chasing.
            if (arg == "-m" && i + 1 < args.Length) return args[i + 1].Split('.')[0];
            if (arg is "-c" or "-e" or "--eval" or "-p" or "--print") return "an inline script";
        }
        return null;
    }

    private static string Spaced(string word) =>
        System.Text.RegularExpressions.Regex.Replace(word, "(?<=[a-z])(?=[A-Z])", " ");

    private static string[] Split(string commandLine)
    {
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in commandLine)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (c == ' ' && !quoted)
            {
                if (any || current.Length > 0) args.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
            }
        }
        if (any || current.Length > 0) args.Add(current.ToString());
        return [.. args];
    }
}
