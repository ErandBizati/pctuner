using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using PcTuner.Core.Store;

namespace PcTuner.Core.Storage;

/// <summary>What <c>--scan</c> was asked to do, once its arguments have passed every check.</summary>
/// <param name="Parent">The process whose end cancels the scan (the dashboard that started it), or null.</param>
public sealed record ScanRequest(char Drive, string OutPath, int? Parent = null);

/// <summary>
/// <c>PcTuner.Service.exe --scan C: [--out path] [--parent pid]</c>: scans one fixed local drive in a
/// short-lived process of its own, at idle priority with background I/O, writes the map and exits. It prints
///
///   <c>progress &lt;folders&gt; &lt;files&gt; &lt;bytes&gt;</c>   at most twice a second
///   <c>done &lt;path&gt;</c>                            the map was written there; exit code 0
///   <c>failed &lt;reason&gt;</c>                        nothing was written; exit code 1 (2 for bad arguments, 3 when cancelled)
///
/// Lines are UTF-8 (read the child's output as UTF-8). The dashboard cancels a scan by ending the process it
/// started. It also stops by itself, with nothing written, when the process given with <c>--parent</c> exits,
/// when its output is a pipe whose reader has gone (the next progress line fails), or on Ctrl+C.
/// Only one scan writes a given map at a time: a second gets <c>failed a scan of this drive is already running</c>.
/// The arguments come from outside, so they are checked strictly before anything is opened: exactly one
/// drive letter and a colon, a fixed local drive, an output path that passes the same checks as the
/// data folder (a full local path, no <c>..</c>, no device or network paths, not a link) and ends in
/// <c>.map</c>, and a parent that is a whole positive number. <c>--out</c> and <c>--parent</c> come after the
/// drive, in either order, each at most once. A refused <c>--out</c> is a failure, never a quiet fall back to another place.
/// </summary>
public static class ScanCommand
{
    public const int ExitDone = 0, ExitFailed = 1, ExitBadArguments = 2, ExitCancelled = 3;
    public const string Usage = "expected: --scan C: [--out path] [--parent pid]";
    public const string AlreadyRunning = "a scan of this drive is already running";

    /// <summary>Exactly a letter and a colon (<c>C:</c>). Not <c>C:\</c>, not <c>C</c>, nothing after it.</summary>
    public static bool IsDriveLetter(string? text) => text is { Length: 2 } && char.IsAsciiLetter(text[0]) && text[1] == ':';

    /// <summary>
    /// Reads the arguments that follow <c>--scan</c>. Returns null with the reason when they are refused.
    /// </summary>
    /// <param name="isFixedDrive">Whether a letter is a fixed local drive (Windows is asked, outside tests).</param>
    public static ScanRequest? Parse(IReadOnlyList<string> args, Func<char, bool> isFixedDrive, out string problem)
    {
        problem = "";
        if (args.Count is not (1 or 3 or 5))
        {
            problem = Usage;
            return null;
        }
        if (!IsDriveLetter(args[0]))
        {
            problem = "the drive must be a letter and a colon, like C:";
            return null;
        }
        char drive = char.ToUpperInvariant(args[0][0]);
        if (!isFixedDrive(drive))
        {
            problem = $"{drive}: is not a fixed local drive";
            return null;
        }

        string? output = null;
        int? parent = null;
        for (int i = 1; i < args.Count; i += 2)
        {
            string option = args[i], value = args[i + 1];
            if (option == "--out" && output is null)
            {
                if (OutProblem(value) is { } refused)
                {
                    problem = $"--out was refused: {refused}";
                    return null;
                }
                output = value;
            }
            else if (option == "--parent" && parent is null)
            {
                if (ParsePid(value) is not { } pid)
                {
                    problem = "--parent must be a process id: a whole number above 0";
                    return null;
                }
                parent = pid;
            }
            else
            {
                problem = Usage;
                return null;
            }
        }
        return new ScanRequest(drive, output ?? DriveMapFile.PathFor(drive), parent);
    }

    /// <summary>Digits only (no sign, spaces or leading +), above 0 and within a process id's range; null otherwise.</summary>
    public static int? ParsePid(string? text)
    {
        if (text is not { Length: > 0 and <= 10 }) return null;
        foreach (char c in text)
            if (!char.IsAsciiDigit(c)) return null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 0 ? pid : null;
    }

    /// <summary>
    /// Why a path may not be used for a map, or null when it may. Accepted is a full path on a drive letter
    /// ending in a file name with <c>.map</c>, whose folder <see cref="DataFolder.Resolve"/> accepts as it
    /// is, and that is not itself a folder or a link.
    /// </summary>
    public static string? OutProblem(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return "it is empty";
            if (path.Length > 1000) return "it is too long";
            if (path.Contains('/')) return "use \\ between folders";
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
                return "it holds a character a path cannot have";
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "it is a network or device path";
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return @"it is not a full path starting with a drive letter, like D:\maps\C.map";
            if (path.IndexOf(':', 2) >= 0) return "it has a second colon";

            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (folder is null || name.Length == 0) return "it does not end in a file name";
            if (!name.EndsWith(".map", StringComparison.OrdinalIgnoreCase) || name.Length == 4) return "the file name must end in .map";
            if (name[^1] is ' ' or '.') return "the file name ends with a space or a dot";
            foreach (string part in path[3..].Split('\\'))
                if (part is "." or "..") return "it has a relative part (. or ..)";
            if (IsDeviceName(name)) return "the file name is a device name";
            if (!string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return "Windows reads it as a different path than the one written";

            string resolved = DataFolder.Resolve(folder, out string? folderProblem);
            if (folderProblem is not null) return $"its folder: {folderProblem}";
            if (!string.Equals(resolved.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "its folder is read as a different path";
            return SafeFile<object>.LinkProblem(path);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return $"it could not be checked ({e.GetType().Name})";
        }
    }

    /// <summary>
    /// The whole <c>--scan</c> mode: checks <paramref name="args"/> (what follows <c>--scan</c>), lowers this
    /// process's priority, scans, saves and says how it went on <paramref name="output"/>. Returns the exit code.
    /// </summary>
    public static int Run(IReadOnlyList<string> args, TextWriter output, CancellationToken token)
    {
        if (Parse(args, StorageNative.IsFixedDrive, out string problem) is not { } request)
        {
            Say(output, $"failed {problem}");
            return ExitBadArguments;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var watching = new CancellationTokenSource();
        try
        {
            // Before anything is scanned: a dashboard that is already gone, or another scan writing this map.
            if (request.Parent is { } parent) _ = CancelWhenGoneAsync(parent, stop, watching.Token);
            using var held = Hold(request.OutPath, out string? busy);
            if (held is null)
            {
                Say(output, $"failed {busy}");
                return ExitFailed;
            }

            // A parent already gone has cancelled by now: nothing is started, not even background mode.
            stop.Token.ThrowIfCancellationRequested();
            EnterBackgroundMode();
            var map = DriveScanner.ScanDrive(request.Drive, p =>
            {
                // A dashboard that has gone away cannot read the progress: stop rather than scan for nobody.
                if (!Say(output, $"progress {p.Folders} {p.Files} {p.Bytes}")) stop.Cancel();
            }, stop.Token);
            stop.Token.ThrowIfCancellationRequested();

            var saved = DriveMapFile.Save(map, request.OutPath);
            if (!saved.Saved)
            {
                Say(output, $"failed {saved.Problem}");
                return ExitFailed;
            }
            Say(output, $"done {request.OutPath}");
            return ExitDone;
        }
        catch (OperationCanceledException)
        {
            Say(output, "failed cancelled");
            return ExitCancelled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say(output, $"failed {e.GetType().Name}: {OneLine(e.Message)}");
            return ExitFailed;
        }
        catch (OutOfMemoryException)
        {
            Say(output, "failed there was not enough memory for the map");
            return ExitFailed;
        }
        finally
        {
            watching.Cancel();
        }
    }

    /// <summary>
    /// Ends the scan when <paramref name="pid"/> exits (at once when it is already gone, or when the number now
    /// belongs to a process younger than this one). When it cannot be watched the scan carries on.
    /// </summary>
    private static async Task CancelWhenGoneAsync(int pid, CancellationTokenSource stop, CancellationToken watching)
    {
        try
        {
            DateTime started;
            using (var self = Process.GetCurrentProcess()) started = self.StartTime;
            await ParentWatch.ExitedAsync(pid, started, watching);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return;
        }
        if (watching.IsCancellationRequested) return;
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Makes sure only one scan writes <paramref name="mapPath"/> at a time: a file beside it (<c>.lock</c>), held
    /// open and unshared for the whole scan and removed by Windows when the handle closes, even when the process
    /// is ended. Null, with the reason, when another scan holds it or it cannot be made.
    /// </summary>
    public static IDisposable? Hold(string mapPath, out string? problem)
    {
        problem = null;
        string path = mapPath + ".lock";
        try
        {
            if (SafeFile<object>.LinkProblem(path) is { } link)
            {
                problem = $"the map was not saved: {link}";
                return null;
            }
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                }
                catch (IOException e) when ((e.HResult & 0xFFFF) == 32) // ERROR_SHARING_VIOLATION: held by another scan
                {
                    problem = AlreadyRunning;
                    return null;
                }
                catch (UnauthorizedAccessException) when (attempt < 5)
                {
                    // The lock of a scan that has just finished is being removed: wait for it to go.
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = $"the map could not be saved: {OneLine(e.Message)}";
            return null;
        }
    }

    /// <summary>
    /// The scan's own output: this process's standard output written with <c>WriteFile</c>, so that a pipe
    /// whose reader has gone fails the write (the console stream .NET gives counts that as success, so a scan
    /// would never notice). Lines are UTF-8. Falls back to <see cref="Console.Out"/> when there is no handle.
    /// </summary>
    public static TextWriter OpenStandardOutput()
    {
        IntPtr handle = StorageNative.GetStdHandle(StorageNative.StdOutputHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return Console.Out;
        return new StreamWriter(new HandleOutput(handle), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 256) { AutoFlush = false };
    }

    /// <summary>Writes straight to a handle this process does not own, and throws when a write fails.</summary>
    private sealed unsafe class HandleOutput(IntPtr handle) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                uint written;
                fixed (byte* data = buffer)
                {
                    if (!StorageNative.WriteFile(handle, data, (uint)buffer.Length, out written, IntPtr.Zero))
                    {
                        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                        throw new IOException($"the output was closed (error {error})", error);
                    }
                }
                if (written == 0) throw new IOException("the output took nothing");
                buffer = buffer[(int)written..];
            }
        }
    }

    /// <summary>
    /// Background mode, which lowers this process's I/O and memory priority so the scan gives way to
    /// everything else on the disk, then idle CPU priority. In that order: entering background mode was
    /// seen to set the priority class back to normal. Only this process is changed.
    /// </summary>
    public static void EnterBackgroundMode()
    {
        IntPtr self = StorageNative.GetCurrentProcess();
        StorageNative.SetPriorityClass(self, StorageNative.ProcessModeBackgroundBegin);
        StorageNative.SetPriorityClass(self, StorageNative.IdlePriorityClass);
    }

    private static bool Say(TextWriter output, string line)
    {
        try
        {
            output.WriteLine(line);
            output.Flush();
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    private static bool IsDeviceName(string part)
    {
        int dot = part.IndexOf('.');
        string name = (dot < 0 ? part : part[..dot]).ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
               || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(name[3]));
    }
}
