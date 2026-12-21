using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Channels;

namespace PcTuner.Core.Control;

public enum ConnectOutcome
{
    Connected,
    /// <summary>Nothing answered on the pipe in time. The caller may start the collector and try again.</summary>
    NoPipe,
    /// <summary>
    /// Something answered, but it is not the collector that was expected: the pipe belongs to another
    /// account, or the program behind it is not the expected file, or it runs in another session. The
    /// connection was closed without reading anything from it.
    /// </summary>
    NotOurCollector,
}

/// <summary>The result of <see cref="CollectorClient.ConnectAsync"/>. <see cref="Client"/> is set only when connected.</summary>
public sealed record CollectorConnection(ConnectOutcome Outcome, CollectorClient? Client, string Detail);

/// <summary>
/// The dashboard's end of the pipe: snapshots in, commands out, replies matched to the command that asked.
///
/// One task reads the pipe for as long as the connection lasts. It hands snapshots to <see cref="ReadAsync"/>
/// and replies to whoever is waiting in <see cref="SendAsync"/>, so a reply arrives whether or not anyone is
/// reading snapshots at that moment. Everything read from the pipe is treated as untrusted until proven
/// otherwise: lines have a size cap, JSON has a depth cap, and a line over the cap ends the connection.
/// </summary>
public sealed class CollectorClient : IAsyncDisposable
{
    /// <summary>
    /// The longest line accepted from the collector; see <see cref="SnapshotJson.MaxLineBytes"/> for where
    /// the number comes from. A longer line is a protocol violation and the connection is closed.
    /// </summary>
    public const int MaxLineBytes = SnapshotJson.MaxLineBytes;

    /// <summary>Snapshots waiting for a reader. Beyond this the oldest is dropped; its slow parts are kept.</summary>
    public const int MaxWaitingSnapshots = 32;

    public const string ServiceFileName = "PcTuner.Service.exe";

    /// <summary>Where this app's collector must be: beside the running program, and nowhere else.</summary>
    public static string ServicePath => Path.Combine(AppContext.BaseDirectory, ServiceFileName);

    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Reply>> _pending = new(StringComparer.Ordinal);
    private readonly Channel<Snapshot> _snapshots;
    private readonly ArrayBufferWriter<byte> _line = new();
    private readonly object _carryGate = new();
    private Snapshot? _carry; // the slow parts of snapshots that were dropped unread
    private readonly Task _pump;
    private long _nextId;
    private int _closed;
    private volatile string _endReason = "";

    private CollectorClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _snapshots = Channel.CreateBounded<Snapshot>(
            new BoundedChannelOptions(MaxWaitingSnapshots) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true },
            Keep);
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>False once the connection has ended, for whatever reason.</summary>
    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    /// <summary>Why the connection ended, in plain words; empty while it is up.</summary>
    public string EndReason => _endReason;

    /// <summary>
    /// Connects to the collector's pipe and checks who is behind it before reading a byte.
    ///
    /// What is checked:
    ///  - The pipe's owner is this account (<see cref="PipeOptions.CurrentUserOnly"/>), so a pipe another
    ///    account created under this name is refused.
    ///  - Windows is asked which process created this end of the pipe (GetNamedPipeServerProcessId). That
    ///    process's program file must be <paramref name="expectedServicePath"/> (full paths, compared without
    ///    regard to case) and it must run in this sign-in session.
    ///  - The server is allowed to identify this process but not to act as it (identification level).
    ///
    /// The expected path is compared as written and as Windows resolves it (links followed), so an app
    /// started through a junction still recognises its collector.
    ///
    /// What that proves: at the moment of the check, the pipe was created by a process started from that
    /// exact file, here, under this account. It stops another program of this user from simply opening the
    /// pipe name first and feeding the dashboard, which is the cheap attack.
    ///
    /// What it does not prove: that the file is the one PcTuner shipped (the file is not signed or hashed
    /// here, so a replaced file at the same path passes), or that the process is still running the code it
    /// started with (a program of the same user can write into it). It also trusts the id Windows reports;
    /// a process id can be reused in the instant between asking for it and opening it. A program running as
    /// this user can do all of those things, and can read everything the dashboard would show anyway.
    /// </summary>
    /// <param name="expectedServicePath">Normally <see cref="ServicePath"/>.</param>
    /// <param name="pipeName">The pipe to open; <see cref="SnapshotJson.PipeName"/> when omitted.</param>
    public static async Task<CollectorConnection> ConnectAsync(string expectedServicePath, TimeSpan timeout, CancellationToken ct, string? pipeName = null)
    {
        var pipe = new NamedPipeClientStream(".", pipeName ?? SnapshotJson.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return new CollectorConnection(ConnectOutcome.NoPipe, null, "No collector answered.");
        }
        catch (UnauthorizedAccessException)
        {
            // CurrentUserOnly: the pipe exists but another account owns it, or this account may not open it.
            await pipe.DisposeAsync().ConfigureAwait(false);
            return Refused("the pipe belongs to another account or refused this one");
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (ServerProblem(pipe, expectedServicePath) is { } problem)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return Refused(problem);
        }
        return new CollectorConnection(ConnectOutcome.Connected, new CollectorClient(pipe), "");

        static CollectorConnection Refused(string why)
        {
            Log.Warn($"something is answering on the collector's pipe that is not this app's collector ({why}); disconnected");
            return new CollectorConnection(ConnectOutcome.NotOurCollector, null, $"Not our collector: {why}.");
        }
    }

    /// <summary>
    /// The snapshots, in order, until the connection ends or <paramref name="ct"/> is cancelled. When the
    /// connection ends the sequence simply finishes; <see cref="EndReason"/> says why. If the reader falls
    /// more than <see cref="MaxWaitingSnapshots"/> behind, the oldest are dropped, and the parts that are
    /// sent only now and then (health, machine, record, timeline, catalog, watches, holds) are carried over
    /// to the next snapshot that does not have its own. One reader at a time.
    /// </summary>
    public async IAsyncEnumerable<Snapshot> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var snapshot in _snapshots.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            lock (_carryGate)
            {
                if (_carry is { } kept)
                {
                    Merge(from: kept, into: snapshot);
                    _carry = null;
                }
            }
            yield return snapshot;
        }
    }

    /// <summary>
    /// Sends one command and waits for its reply. The command is given a new <see cref="Command.Id"/>
    /// (whatever it held is replaced). Never throws for a refusal, a timeout or a lost connection: each is a
    /// reply with <c>Ok = false</c> and a sentence saying which. Only the caller's own cancellation throws.
    /// Safe to call from any thread, and from several at once.
    /// </summary>
    public async Task<Reply> SendAsync(Command command, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        string id = "c" + Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
        command.Id = id;

        // The collector closes a connection that sends an over-long line, so one is never sent.
        if (ControlJson.Problem(command) is { } problem) return Failed(id, problem);
        byte[] json = ControlJson.Write(command);
        if (json.Length > Command.MaxLineBytes) return Failed(id, "The command is too long to send.");
        byte[] line = [.. json, (byte)'\n'];

        var waiting = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        try
        {
            // Checked after the entry is in the table: a connection that ends from here on fails it there.
            if (!IsConnected) return Failed(id, Lost);
            limit.CancelAfter(timeout);

            await _writeGate.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                await _pipe.WriteAsync(line, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // Part of the line may be in the pipe. Nothing sent after it could be read, so the
                // connection is over.
                Close("a command could not be written to the collector");
                ct.ThrowIfCancellationRequested();
                return Failed(id, Lost);
            }
            finally
            {
                _writeGate.Release();
            }

            return await waiting.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return Failed(id, IsConnected ? "The collector did not answer in time." : Lost);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Starts this app's collector, telling it to stop when the process <paramref name="parentPid"/> is gone.
    /// Returns null when the file is not there or Windows would not start it.
    ///
    /// The file is named by its full path in the app's own folder (<see cref="ServicePath"/>), and started
    /// directly rather than through the shell, so neither the PATH nor the current folder nor a file
    /// association decides what runs. The working folder is the app's folder too.
    ///
    /// What this cannot fix: the app is self-contained and may be installed in a folder the user can write
    /// to. Any program running as that user can then replace PcTuner.Service.exe, or put a DLL beside it
    /// that Windows or .NET loads first, and it would be started here like the real one. Only an install
    /// folder that ordinary programs cannot write to (Program Files, or a signed package) closes that; a
    /// signature check here would not, because the same program could replace the checker as well.
    /// </summary>
    public static Process? StartService(int parentPid)
    {
        string path = ServicePath;
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            Log.Warn($"the collector was not started: {ServiceFileName} is not in the app's folder");
            return null;
        }

        var start = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        start.ArgumentList.Add("--parent");
        start.ArgumentList.Add(parentPid.ToString(CultureInfo.InvariantCulture));
        try
        {
            return Process.Start(start);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            Log.Warn($"the collector could not be started: {e.Message}");
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Close("closed by the dashboard");
        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        // The token source and the gate are left to the collector: a SendAsync that is still unwinding on
        // another thread may yet touch them.
    }

    // ---- reading ---------------------------------------------------------------------------------------

    private const string Lost = "The connection to the collector was lost.";

    private async Task PumpAsync()
    {
        string reason = "the collector closed the connection";
        try
        {
            byte[] buffer = new byte[64 << 10];
            while (true)
            {
                int read = await _pipe.ReadAsync(buffer, _closing.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (!Feed(buffer.AsSpan(0, read)))
                {
                    reason = $"the collector sent a line longer than {MaxLineBytes} bytes";
                    Log.Warn(reason + "; disconnected");
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
        finally
        {
            Close(reason);
        }
    }

    /// <summary>Takes what was just read, handing over every whole line in it. False when a line is over the cap.</summary>
    private bool Feed(ReadOnlySpan<byte> chunk)
    {
        while (chunk.Length > 0)
        {
            int end = chunk.IndexOf((byte)'\n');
            var part = end < 0 ? chunk : chunk[..end];
            if (_line.WrittenCount + part.Length > MaxLineBytes) return false;
            _line.Write(part);
            if (end < 0) return true;

            Receive(_line.WrittenSpan);
            _line.ResetWrittenCount();
            chunk = chunk[(end + 1)..];
        }
        return true;
    }

    private void Receive(ReadOnlySpan<byte> line)
    {
        if (line.Length > 0 && line[^1] == (byte)'\r') line = line[..^1];
        if (line.Length == 0) return;

        if (line.StartsWith(ControlJson.ReplyPrefix))
        {
            // A reply nobody is waiting for (it timed out, or was never asked) is dropped.
            if (ControlJson.ReadReply(line) is { } reply)
            {
                if (reply.Id is { Length: > 0 } id && _pending.TryRemove(id, out var waiting)) waiting.TrySetResult(reply);
            }
            else Log.Warn("collector sent a reply that could not be read; skipped");
            return;
        }

        if (SnapshotJson.Parse(line) is { } snapshot) _snapshots.Writer.TryWrite(snapshot);
    }

    /// <summary>Called for a snapshot dropped unread: what it alone carried must not be lost with it.</summary>
    private void Keep(Snapshot dropped)
    {
        lock (_carryGate)
        {
            // A later dropped snapshot is newer than what is kept, so its parts win.
            if (_carry is { } older) Merge(from: older, into: dropped);
            _carry = dropped;
        }
    }

    private static void Merge(Snapshot from, Snapshot into)
    {
        into.Health ??= from.Health;
        into.Machine ??= from.Machine;
        into.Ledger ??= from.Ledger;
        into.Timeline ??= from.Timeline;
        into.Catalog ??= from.Catalog;
        into.Watches ??= from.Watches;
        into.Holds ??= from.Holds;
    }

    private void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _endReason = reason;
        _closing.Cancel();
        _pipe.Dispose();
        _snapshots.Writer.TryComplete();
        foreach (var (id, waiting) in _pending)
            if (_pending.TryRemove(id, out _)) waiting.TrySetResult(Failed(id, Lost));
    }

    private static Reply Failed(string id, string message) => new() { Id = id, Ok = false, Message = message };

    // ---- who is on the other end -----------------------------------------------------------------------

    /// <summary>Null when the process serving this pipe is the expected program in this session; otherwise what is wrong.</summary>
    private static string? ServerProblem(NamedPipeClientStream pipe, string expectedServicePath)
    {
        string expected;
        try
        {
            expected = Path.GetFullPath(expectedServicePath);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "the expected collector path is not a usable path";
        }

        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid))
            return $"Windows would not say which process serves the pipe (error {Marshal.GetLastWin32Error()})";

        if (!ProcessIdToSessionId(pid, out uint theirs) || !ProcessIdToSessionId((uint)Environment.ProcessId, out uint ours))
            return $"the session of process {pid} could not be read";
        if (theirs != ours) return $"process {pid} runs in session {theirs}, not in this one ({ours})";

        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return $"process {pid} could not be opened (error {Marshal.GetLastWin32Error()})";
        try
        {
            char[] name = new char[32768];
            int length = name.Length;
            if (!QueryFullProcessImageNameW(process, 0, name, ref length))
                return $"the program file of process {pid} could not be read (error {Marshal.GetLastWin32Error()})";
            string actual = Path.GetFullPath(new string(name, 0, length));
            // Windows reports the file where it really is. An app started through a junction or a mapped
            // folder knows its own folder by the name it was started under, so the expected path is also
            // tried as Windows would report it. (Seen live: without this an app run through a junction
            // refused its own collector.)
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(actual, FinalPath(expected), StringComparison.OrdinalIgnoreCase)
                ? null
                : $"process {pid} is {actual}, not {expected}";
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>Where a file really is, once every link in its path has been followed; null when it cannot be opened.</summary>
    private static string? FinalPath(string path)
    {
        const int ShareAll = 0x7, OpenExisting = 3;
        using var file = CreateFileW(path, 0, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (file.IsInvalid) return null;
        char[] name = new char[32768];
        uint length = GetFinalPathNameByHandleW(file, name, (uint)name.Length, 0);
        if (length == 0 || length >= name.Length) return null;
        string final = new(name, 0, (int)length);
        // It comes back as \\?\C:\... ; a file on a share comes back as \\?\UNC\... and is left to not match.
        return final.StartsWith(@"\\?\", StringComparison.Ordinal) && !final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            ? final[4..]
            : final;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, int share, IntPtr security, int disposition, int flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeHandle file, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, [Out] char[] name, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
