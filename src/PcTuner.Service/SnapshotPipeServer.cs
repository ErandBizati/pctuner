using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PcTuner.Core;
using PcTuner.Core.Control;

namespace PcTuner.Service;

/// <summary>
/// The collector's end of the pipe. Snapshots go out to every connected dashboard, one JSON object per
/// line; commands come in, one per line, and each reply goes back only to the dashboard that asked.
///
/// Every dashboard is treated as untrusted: it may send anything, at any rate, and may stop reading. None
/// of that may cost the collector a sample or another dashboard its data. See docs/security.md.
/// </summary>
internal sealed class SnapshotPipeServer
{
    /// <summary>Dashboards connected at once. One more has to wait for one to leave.</summary>
    public const int MaxClients = 8;

    /// <summary>Commands a dashboard may send in one burst.</summary>
    public const int BurstCommands = 20;

    /// <summary>How fast that allowance comes back, in commands a second.</summary>
    public const double RefillPerSecond = 5;

    /// <summary>
    /// Lines refused (too many at once, or not a command) before the connection is closed. The count starts
    /// again only when the dashboard has held back long enough for its whole allowance to return, so a
    /// steady stream over the limit is closed however slowly it runs over.
    /// </summary>
    public const int MaxRefusals = 50;

    /// <summary>
    /// How long one write to one dashboard may take, waiting for its turn included. A dashboard that stops
    /// reading must not stall sampling; half a second is far more than a live one needs.
    /// </summary>
    public const int WriteTimeoutMilliseconds = 500;

    /// <summary>The longest line taken from a dashboard is <see cref="Command.MaxLineBytes"/>; the longest sent to one, <see cref="SnapshotJson.MaxLineBytes"/>.</summary>
    public const int OutBufferBytes = 256 << 10;

    /// <summary>The limits in force. The collector uses the constants above; tests pass smaller ones.</summary>
    public sealed record Limits
    {
        public int MaxClients { get; init; } = SnapshotPipeServer.MaxClients;
        public int BurstCommands { get; init; } = SnapshotPipeServer.BurstCommands;
        public double RefillPerSecond { get; init; } = SnapshotPipeServer.RefillPerSecond;
        public int MaxRefusals { get; init; } = SnapshotPipeServer.MaxRefusals;
        public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromMilliseconds(WriteTimeoutMilliseconds);
        public int OutBufferBytes { get; init; } = SnapshotPipeServer.OutBufferBytes;
        public int InBufferBytes { get; init; } = 2 * Command.MaxLineBytes;
    }

    private sealed class Client(NamedPipeServerStream pipe, double tokens)
    {
        public readonly NamedPipeServerStream Pipe = pipe;
        /// <summary>Held for the whole of one line, so a snapshot and a reply never interleave.</summary>
        public readonly SemaphoreSlim WriteGate = new(1, 1);
        public double Tokens = tokens;
        public long Refilled = Stopwatch.GetTimestamp();
        public int Refusals;
        public int Gone;
    }

    private readonly ICommandHandler _handler;
    private readonly string _pipeName;
    private readonly Limits _limits;
    private readonly SemaphoreSlim _slots;
    private readonly List<Client> _clients = [];
    private readonly HashSet<string> _failedKinds = new(StringComparer.Ordinal);
    private int _accepted;
    private bool _labelRefused;
    private bool _oversizeSaid;

    /// <param name="handler">Given every command that passed the checks. Must be safe to call from any thread.</param>
    /// <param name="pipeName">The pipe to serve; <see cref="SnapshotJson.PipeName"/> when omitted.</param>
    public SnapshotPipeServer(ICommandHandler handler, string? pipeName = null, Limits? limits = null)
    {
        _handler = handler;
        _pipeName = pipeName ?? SnapshotJson.PipeName;
        _limits = limits ?? new Limits();
        _slots = new SemaphoreSlim(_limits.MaxClients, _limits.MaxClients);
    }

    /// <summary>How many dashboards have connected since the start. It only grows, so a change means a new one.</summary>
    public int Accepted => Volatile.Read(ref _accepted);

    public int ClientCount
    {
        get { lock (_clients) return _clients.Count; }
    }

    public bool HasClients => ClientCount > 0;

    /// <summary>Runs until <paramref name="stop"/>; then every connection is closed.</summary>
    public async Task AcceptClientsAsync(CancellationToken stop)
    {
        bool createFailed = false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                // At the limit there is no free end of the pipe: one more dashboard waits in ConnectAsync.
                await _slots.WaitAsync(stop);

                NamedPipeServerStream pipe;
                try
                {
                    pipe = CreatePipe();
                    createFailed = false;
                }
                catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
                {
                    _slots.Release();
                    // Most likely another program already holds the name. Said once, then tried again quietly.
                    if (!createFailed) Log.Error($"the pipe {_pipeName} could not be created; no dashboard can connect until it can", e);
                    createFailed = true;
                    await Task.Delay(TimeSpan.FromSeconds(1), stop);
                    continue;
                }

                try
                {
                    await pipe.WaitForConnectionAsync(stop);
                }
                catch (IOException)
                {
                    // A dashboard that connected and left before it was noticed.
                    pipe.Dispose();
                    _slots.Release();
                    continue;
                }
                catch
                {
                    pipe.Dispose();
                    _slots.Release();
                    throw;
                }

                var client = new Client(pipe, _limits.BurstCommands);
                lock (_clients) _clients.Add(client);
                Interlocked.Increment(ref _accepted);
                _ = Task.Run(() => ReadCommandsAsync(client, stop), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Client[] left;
            lock (_clients) left = [.. _clients];
            foreach (var client in left) Drop(client);
        }
    }

    /// <summary>
    /// Sends one line to every dashboard, all at once, so one that is slow costs the others nothing. Returns
    /// when each has taken it or been dropped: at most <see cref="Limits.WriteTimeout"/>.
    /// </summary>
    public async Task BroadcastAsync(ReadOnlyMemory<byte> line, CancellationToken stop)
    {
        if (line.Length > SnapshotJson.MaxLineBytes + 1) // the line end is not counted
        {
            // A dashboard would hang up on it, so it is not sent. Said once.
            if (!_oversizeSaid) Log.Error($"a sample of {line.Length} bytes is over the limit of {SnapshotJson.MaxLineBytes} and was not sent");
            _oversizeSaid = true;
            return;
        }

        Client[] clients;
        lock (_clients) clients = [.. _clients];
        if (clients.Length == 0) return;
        if (clients.Length == 1)
        {
            await SendAsync(clients[0], line, stop);
            return;
        }
        await Task.WhenAll(clients.Select(c => SendAsync(c, line, stop)));
    }

    // ---- one dashboard ---------------------------------------------------------------------------------

    private async Task ReadCommandsAsync(Client client, CancellationToken stop)
    {
        // One byte more than the longest line allowed: a full buffer with no line end in it is a line that
        // is too long, and nothing more needs to be read to know it.
        byte[] buffer = new byte[Command.MaxLineBytes + 1];
        int filled = 0;
        try
        {
            while (true)
            {
                int read = await client.Pipe.ReadAsync(buffer.AsMemory(filled), stop);
                if (read == 0) return;
                filled += read;

                int start = 0;
                while (Array.IndexOf(buffer, (byte)'\n', start, filled - start) is >= 0 and int end)
                {
                    if (!await HandleLineAsync(client, buffer.AsMemory(start, end - start), stop)) return;
                    start = end + 1;
                }

                if (filled - start > Command.MaxLineBytes)
                {
                    Log.Warn($"a dashboard sent a line longer than {Command.MaxLineBytes} bytes; disconnected");
                    await SendAsync(client, Line(Refusal("", $"A line may be at most {Command.MaxLineBytes} bytes. Disconnected.")), stop);
                    return;
                }
                buffer.AsSpan(start, filled - start).CopyTo(buffer);
                filled -= start;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
        finally
        {
            Drop(client);
        }
    }

    /// <summary>Answers one line. False when the connection should be closed.</summary>
    private async Task<bool> HandleLineAsync(Client client, ReadOnlyMemory<byte> line, CancellationToken stop)
    {
        if (line.Length > 0 && line.Span[^1] == (byte)'\r') line = line[..^1];
        if (line.Length == 0) return true;

        // Parsed first, so that a refusal can carry the command's id; the line is short and the parser strict.
        // Every line costs one of the allowance, readable or not.
        var command = ControlJson.ReadCommand(line.Span, out string problem);
        Reply reply;
        if (!TakeToken(client))
        {
            reply = Refusal(command?.Id ?? "", "Too many commands at once. Wait a moment and try again.");
        }
        else if (command is null)
        {
            reply = Refusal("", problem);
        }
        else
        {
            return await SendAsync(client, Line(Ask(command)), stop);
        }

        if (++client.Refusals > _limits.MaxRefusals)
        {
            Log.Warn($"a dashboard had {client.Refusals} lines refused without a pause; disconnected");
            return false;
        }
        return await SendAsync(client, Line(reply), stop);
    }

    private Reply Ask(Command command)
    {
        Reply reply;
        try
        {
            reply = _handler.Handle(command) ?? Refusal(command.Id, "The collector had no answer.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            bool first;
            lock (_failedKinds) first = _failedKinds.Add(command.Kind);
            if (first) Log.Error($"the command \"{command.Kind}\" failed", e);
            reply = Refusal(command.Id, "The collector could not do that; the reason is in its log.");
        }
        reply.Id = command.Id; // whatever the handler put there, the answer goes to the question
        return reply;
    }

    private byte[] Line(Reply reply)
    {
        byte[] json;
        try
        {
            json = ControlJson.Write(reply);
            if (json.Length > SnapshotJson.MaxLineBytes) json = ControlJson.Write(Refusal(reply.Id, "The answer is too large to send."));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            Log.Error("a reply could not be written", e);
            json = ControlJson.Write(Refusal(reply.Id, "The collector could not write its answer."));
        }
        return [.. json, (byte)'\n'];
    }

    private static Reply Refusal(string id, string message) => new() { Id = id, Ok = false, Message = message };

    private bool TakeToken(Client client)
    {
        long now = Stopwatch.GetTimestamp();
        client.Tokens = Math.Min(_limits.BurstCommands,
            client.Tokens + Stopwatch.GetElapsedTime(client.Refilled, now).TotalSeconds * _limits.RefillPerSecond);
        client.Refilled = now;
        // Back to a full allowance means the dashboard held back; what it was refused before is forgiven.
        if (client.Tokens >= _limits.BurstCommands) client.Refusals = 0;
        if (client.Tokens < 1) return false;
        client.Tokens -= 1;
        return true;
    }

    /// <summary>
    /// Writes one whole line to one dashboard. The wait for its turn and the write share one time limit; a
    /// dashboard that does not take the line in time is dropped, because part of the line may be in the
    /// pipe and nothing after it could be read. False when it was dropped.
    /// </summary>
    private async Task<bool> SendAsync(Client client, ReadOnlyMemory<byte> line, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_limits.WriteTimeout);
        bool held = false;
        try
        {
            await client.WriteGate.WaitAsync(timeout.Token);
            held = true;
            await client.Pipe.WriteAsync(line, timeout.Token);
            return true;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            Drop(client);
            return false;
        }
        finally
        {
            if (held) client.WriteGate.Release();
        }
    }

    private void Drop(Client client)
    {
        if (Interlocked.Exchange(ref client.Gone, 1) != 0) return;
        client.Pipe.Dispose(); // ends its pending read and write
        lock (_clients) _clients.Remove(client);
        _slots.Release();
    }

    // ---- the pipe itself -------------------------------------------------------------------------------

    /// <summary>
    /// One end of the pipe, made with CreateNamedPipe directly because .NET's own constructor cannot ask
    /// for what is wanted here (PipeOptions.CurrentUserOnly cannot be combined with a security descriptor,
    /// and has no way to refuse remote clients). Checked unelevated on Windows 11, 2026-12-15, by opening
    /// pipes made each way; the tests repeat the checks marked (test):
    ///
    ///  - PIPE_REJECT_REMOTE_CLIENTS. Without it, the pipe .NET makes for CurrentUserOnly can be opened by
    ///    the same account through the network path (\\localhost\pipe\...); with it that is refused. (test)
    ///  - Owner and the only access entry are this account, which is what CurrentUserOnly sets and what a
    ///    CurrentUserOnly client checks. Other accounts cannot open the pipe or create an end of it. (The
    ///    client's check is in the tests; a second account was not available to try.)
    ///  - An entry that denies the NETWORK group. In the same check it changed nothing: a connection over
    ///    the loopback network path does not carry that group. Kept as a second line behind the flag above.
    ///  - A mandatory label: medium integrity, no read-up, no write-up. Without it a low-integrity program
    ///    of the same account (a browser's sandboxed process) can open the pipe for reading and take every
    ///    snapshot; with it, reading and writing are both refused. (test)
    ///  - FILE_FLAG_FIRST_PIPE_INSTANCE whenever this server holds no other end, so the collector fails,
    ///    loudly, rather than join a pipe some other program created first under its name.
    ///
    /// Byte mode, both directions, overlapped. Handles are not inherited by child processes.
    /// </summary>
    private NamedPipeServerStream CreatePipe()
    {
        bool first = ClientCount == 0;
        var handle = CreateHandle(first, label: !_labelRefused, out int error);
        if (handle.IsInvalid && !_labelRefused && error is ErrorPrivilegeNotHeld or ErrorInvalidLabel)
        {
            // Only a collector that itself runs below medium integrity gets here; it cannot label upward.
            _labelRefused = true;
            Log.Warn($"the pipe could not be given an integrity label (error {error}); continuing without one");
            handle.Dispose();
            handle = CreateHandle(first, label: false, out error);
        }
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new Win32Exception(error);
        }

        try
        {
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private SafePipeHandle CreateHandle(bool first, bool label, out int error)
    {
        using var me = WindowsIdentity.GetCurrent();
        // Owner as .NET's CurrentUserOnly sets it; for an unelevated process that is the account itself.
        string owner = (me.Owner ?? me.User)!.Value;
        string sddl = $"O:{owner}G:{owner}D:P(D;;GA;;;NU)(A;;GA;;;{me.User!.Value})" + (label ? "S:(ML;;NWNR;;;ME)" : "");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr descriptor, out _))
        {
            error = Marshal.GetLastWin32Error();
            return new SafePipeHandle(IntPtr.Zero, ownsHandle: false);
        }

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = descriptor, InheritHandle = 0,
            };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + _pipeName,
                PipeAccessDuplex | FileFlagOverlapped | (first ? FileFlagFirstPipeInstance : 0),
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                _limits.MaxClients, _limits.OutBufferBytes, _limits.InBufferBytes, 0, ref attributes);
            error = Marshal.GetLastWin32Error();
            return handle;
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    private const int PipeAccessDuplex = 0x3;
    private const int FileFlagOverlapped = 0x40000000;
    private const int FileFlagFirstPipeInstance = 0x00080000;
    private const int PipeTypeByte = 0x0;
    private const int PipeReadModeByte = 0x0;
    private const int PipeWait = 0x0;
    private const int PipeRejectRemoteClients = 0x8;
    private const int ErrorPrivilegeNotHeld = 1314;
    private const int ErrorInvalidLabel = 1299;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, int openMode, int pipeMode, int maxInstances,
        int outBufferSize, int inBufferSize, int defaultTimeout, ref SecurityAttributes attributes);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision,
        out IntPtr descriptor, out int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
