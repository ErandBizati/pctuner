using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PcTuner.Core;
using PcTuner.Core.Control;
using PcTuner.Service;

namespace PcTuner.Tests;

/// <summary>
/// The pipe between a dashboard and its collector, over real named pipes inside the test process. Every
/// test has a pipe name of its own, so nothing here can meet a PcTuner that is running on the PC.
/// </summary>
public sealed class ControlTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    /// <summary>The program the test's server runs in, which is what a client must be told to expect.</summary>
    private static string Self => Environment.ProcessPath!;

    private sealed class Recorder(Func<Command, Reply>? answer = null) : ICommandHandler
    {
        private readonly List<Command> _seen = [];

        public int Count
        {
            get { lock (_seen) return _seen.Count; }
        }

        public Command Last
        {
            get { lock (_seen) return _seen[^1]; }
        }

        public Reply Handle(Command command)
        {
            lock (_seen) _seen.Add(command);
            return answer?.Invoke(command) ?? new Reply { Ok = true, Message = "did " + command.Kind };
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;

        public string Pipe { get; } = "pctuner.test." + Guid.NewGuid().ToString("N");
        public Recorder Handler { get; }
        public SnapshotPipeServer Server { get; }

        public Harness(SnapshotPipeServer.Limits? limits = null, Recorder? handler = null, string? pipe = null)
        {
            if (pipe is not null) Pipe = pipe;
            Handler = handler ?? new Recorder();
            Server = new SnapshotPipeServer(Handler, Pipe, limits);
            _accepting = Server.AcceptClientsAsync(_stop.Token);
        }

        public async Task<Raw> RawAsync()
        {
            var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(5000);
            return new Raw(pipe);
        }

        public async Task<CollectorClient> ClientAsync()
        {
            var connection = await CollectorClient.ConnectAsync(Self, TimeSpan.FromSeconds(5), CancellationToken.None, Pipe);
            Assert.Equal(ConnectOutcome.Connected, connection.Outcome);
            return connection.Client!;
        }

        public Task StopAsync()
        {
            _stop.Cancel();
            return _accepting;
        }

        public async ValueTask DisposeAsync() => await StopAsync();
    }

    /// <summary>A dashboard written by hand, so a test can send exactly the bytes it wants.</summary>
    private sealed class Raw(NamedPipeClientStream pipe) : IDisposable
    {
        private readonly StreamReader _reader = new(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);

        public Task SendAsync(string line) => SendAsync(Encoding.UTF8.GetBytes(line + "\n"));

        public async Task SendAsync(byte[] bytes)
        {
            using var limit = new CancellationTokenSource(Soon);
            await pipe.WriteAsync(bytes, limit.Token);
        }

        /// <summary>The next line, or null when the server has closed the connection.</summary>
        public async Task<string?> LineAsync()
        {
            using var limit = new CancellationTokenSource(Soon);
            try
            {
                return await _reader.ReadLineAsync(limit.Token);
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// <summary>The next line that is a reply: (id, ok, message).</summary>
        public async Task<(string Id, bool Ok, string Message)> ReplyAsync()
        {
            while (true)
            {
                string line = await LineAsync() ?? throw new EndOfStreamException("the server closed the connection");
                using var doc = JsonDocument.Parse(line);
                if (!doc.RootElement.TryGetProperty("reply", out var reply)) continue;
                return (reply.GetProperty("id").GetString()!, reply.GetProperty("ok").GetBoolean(), reply.GetProperty("message").GetString()!);
            }
        }

        public void Dispose()
        {
            _reader.Dispose();
            pipe.Dispose();
        }
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < Soon, "timed out waiting until " + what);
            await Task.Delay(10);
        }
    }

    private static byte[] SnapshotLine(double cpu, int padding = 0)
    {
        var snapshot = new Snapshot { Time = DateTimeOffset.UnixEpoch };
        snapshot.Cpu.TotalPercent = cpu;
        if (padding > 0) snapshot.FramesUnavailable = new string('x', padding);
        return [.. JsonSerializer.SerializeToUtf8Bytes(snapshot, SnapshotJson.Options), (byte)'\n'];
    }

    // ---- commands and replies --------------------------------------------------------------------------

    [Fact]
    public async Task A_command_reaches_the_handler_and_its_reply_comes_back()
    {
        await using var h = new Harness();
        await using var client = await h.ClientAsync();

        var command = new Command { Kind = CommandKind.HoldCheck, Program = "game.exe" };
        var reply = await client.SendAsync(command, Soon, CancellationToken.None);

        Assert.True(reply.Ok);
        Assert.Equal("did hold.check", reply.Message);
        Assert.Equal(command.Id, reply.Id);
        Assert.NotEqual("", command.Id);
        Assert.Equal("game.exe", h.Handler.Last.Program);
        Assert.Equal(1, h.Handler.Count);
    }

    [Fact]
    public async Task Many_commands_from_many_threads_each_get_their_own_reply()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 500 },
            new Recorder(c => new Reply { Ok = true, Message = c.Label }));
        await using var client = await h.ClientAsync();

        var replies = await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() =>
            client.SendAsync(new Command { Kind = CommandKind.Linger, Label = "n" + i }, Soon, CancellationToken.None))));

        Assert.Equal(Enumerable.Range(0, 100).Select(i => "n" + i), replies.Select(r => r.Message));
        Assert.Equal(100, replies.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public async Task The_reply_id_is_the_commands_whatever_the_handler_wrote()
    {
        await using var h = new Harness(handler: new Recorder(_ => new Reply { Id = "someone-else", Ok = true }));
        using var raw = await h.RawAsync();

        await raw.SendAsync("""{"id":"mine","kind":"linger"}""");

        Assert.Equal("mine", (await raw.ReplyAsync()).Id);
    }

    [Fact]
    public async Task A_reply_goes_only_to_the_dashboard_that_asked()
    {
        await using var h = new Harness();
        using var asker = await h.RawAsync();
        using var other = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 2, "both are connected");

        await asker.SendAsync("""{"id":"a1","kind":"linger"}""");
        Assert.Equal(("a1", true, "did linger"), await asker.ReplyAsync());

        // The next thing the other one sees is the snapshot sent after the reply: it never got the reply.
        await h.Server.BroadcastAsync(SnapshotLine(42), CancellationToken.None);
        string otherLine = (await other.LineAsync())!;
        Assert.DoesNotContain("\"reply\"", otherLine);
        Assert.Equal(42, SnapshotJson.Parse(otherLine)!.Cpu.TotalPercent);
        Assert.Equal(42, SnapshotJson.Parse((await asker.LineAsync())!)!.Cpu.TotalPercent);
    }

    [Fact]
    public async Task Snapshots_and_replies_arrive_as_whole_lines_when_both_are_being_written()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 1000, WriteTimeout = Soon },
            new Recorder(c => new Reply { Ok = true, Message = new string('r', 4000) }));
        await using var client = await h.ClientAsync();
        await UntilAsync(() => h.Server.HasClients, "the client is connected");

        byte[] line = SnapshotLine(7, padding: 50_000);
        var broadcasting = Task.Run(async () =>
        {
            for (int i = 0; i < 100; i++) await h.Server.BroadcastAsync(line, CancellationToken.None);
        });
        var asking = Task.WhenAll(Enumerable.Range(0, 200).Select(_ => client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None)));

        var reading = Task.Run(async () =>
        {
            int snapshots = 0;
            using var limit = new CancellationTokenSource(Soon);
            await foreach (var snapshot in client.ReadAsync(limit.Token))
            {
                if (snapshot.Cpu.TotalPercent == -1) break; // the marker sent last
                // A line torn by a reply would not parse, or would parse to something else.
                Assert.Equal(7, snapshot.Cpu.TotalPercent);
                Assert.Equal(50_000, snapshot.FramesUnavailable!.Length);
                snapshots++;
            }
            return snapshots;
        });

        await broadcasting;
        Assert.All(await asking, r => Assert.True(r.Ok && r.Message.Length == 4000, r.Message));
        await h.Server.BroadcastAsync(SnapshotLine(-1), CancellationToken.None);
        Assert.InRange(await reading, 1, 100);
        Assert.True(client.IsConnected, client.EndReason);
    }

    // ---- what a hostile dashboard can send ---------------------------------------------------------------

    public static TheoryData<string, string> BadLines => new()
    {
        { "not json", "this is not json" },
        { "cut short", """{"id":"x","kind":""" },
        { "an array", """["linger"]""" },
        { "null", "null" },
        { "unknown kind", """{"id":"x","kind":"shutdown"}""" },
        { "no kind", """{"id":"x"}""" },
        { "kind in the wrong case", """{"id":"x","kind":"Linger"}""" },
        { "deep nesting in a known field", """{"id":"x","kind":"query","metrics":[[[[[[[[["a"]]]]]]]]]}""" },
        { "deep nesting in an unknown field", """{"id":"x","kind":"linger","extra":{"a":{"b":{"c":{"d":{"e":1}}}}}}""" },
        { "program too long", $$"""{"id":"x","kind":"hold.check","program":"{{new string('p', Command.MaxText + 1)}}"}""" },
        { "id too long", $$"""{"id":"{{new string('i', Command.MaxText + 1)}}","kind":"linger"}""" },
        { "label too long", $$"""{"id":"x","kind":"watch.start","label":"{{new string('l', Command.MaxText + 1)}}"}""" },
        { "target too long", $$"""{"id":"x","kind":"watch.stop","target":"{{new string('t', Command.MaxText + 1)}}"}""" },
        { "metric name too long", $$"""{"id":"x","kind":"query","metrics":["{{new string('m', Command.MaxText + 1)}}"]}""" },
        { "alert metric too long", $$$"""{"id":"x","kind":"alert.set","alert":{"metric":"{{{new string('m', Command.MaxText + 1)}}}"}}""" },
        { "too many metrics", """{"id":"x","kind":"query","metrics":["1","2","3","4","5","6","7","8","9"]}""" },
        { "too many points", """{"id":"x","kind":"query","maxPointsWanted":2001}""" },
        { "null text", """{"id":"x","kind":"linger","program":null}""" },
        { "null metric", """{"id":"x","kind":"query","metrics":[null]}""" },
        { "control character", """{"id":"x","kind":"watch.start","label":"a\u0000b"}""" },
        { "number as text", """{"id":"x","kind":"hold.start","minutes":"5"}""" },
        { "infinite number", """{"id":"x","kind":"hold.start","minutes":1e999}""" },
        { "NaN as text", """{"id":"x","kind":"hold.start","minutes":"NaN"}""" },
        { "negative minutes", """{"id":"x","kind":"hold.start","minutes":-1}""" },
        { "infinite alert value", """{"id":"x","kind":"alert.set","alert":{"metric":"cpu","value":1e999}}""" },
        { "unknown alert comparison", """{"id":"x","kind":"alert.set","alert":{"metric":"cpu","op":7}}""" },
        { "the same property twice", """{"id":"x","kind":"linger","kind":"query"}""" },
        { "a comment", """{"id":"x","kind":"linger" /* hello */}""" },
        { "a trailing comma", """{"id":"x","kind":"linger",}""" },
    };

    [Theory]
    [MemberData(nameof(BadLines))]
    public async Task A_bad_line_is_refused_without_reaching_the_handler_and_the_connection_goes_on(string what, string line)
    {
        await using var h = new Harness();
        using var raw = await h.RawAsync();

        await raw.SendAsync(line);
        var refusal = await raw.ReplyAsync();

        Assert.False(refusal.Ok, what);
        Assert.NotEqual("", refusal.Message);
        Assert.Equal(0, h.Handler.Count);

        await raw.SendAsync("""{"id":"after","kind":"linger"}""");
        Assert.Equal(("after", true, "did linger"), await raw.ReplyAsync());
        Assert.Equal(1, h.Handler.Count);
    }

    [Fact]
    public void Every_kind_in_the_contract_is_accepted_and_nothing_else()
    {
        var kinds = typeof(CommandKind).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.Equal(10, kinds.Count);
        Assert.All(kinds, k => Assert.Null(ControlJson.Problem(new Command { Kind = k })));
        Assert.NotNull(ControlJson.Problem(new Command { Kind = "" }));
        Assert.NotNull(ControlJson.Problem(new Command { Kind = "query " }));
    }

    [Fact]
    public void A_command_survives_being_written_and_read_and_unknown_properties_are_skipped()
    {
        var sent = new Command
        {
            Id = "c1", Kind = CommandKind.Query, Metrics = ["cpu.total", "mem.used"], MaxPointsWanted = 500,
            From = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.FromHours(1)), Minutes = 2.5,
            Alert = new() { Metric = "cpu.total", Op = PcTuner.Core.Watch.AlertOp.Below, Value = 3 },
        };

        var read = ControlJson.ReadCommand(ControlJson.Write(sent), out string problem);

        Assert.Equal("", problem);
        Assert.Equal(sent.Metrics, read!.Metrics);
        Assert.Equal(sent.From, read.From);
        Assert.Equal(2.5, read.Minutes);
        Assert.Equal(PcTuner.Core.Watch.AlertOp.Below, read.Alert!.Op);
        Assert.NotNull(ControlJson.ReadCommand("""{"kind":"linger","fromANewerBuild":true}"""u8, out _));
    }

    [Fact]
    public async Task A_line_of_exactly_the_limit_is_read_and_one_byte_more_closes_only_that_dashboard()
    {
        await using var h = new Harness();
        using var rude = await h.RawAsync();
        using var polite = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 2, "both are connected");

        // JSON may be padded with spaces; this line is as long as a line may be.
        string atLimit = """{"id":"big","kind":"linger"}""".PadRight(Command.MaxLineBytes);
        await rude.SendAsync(atLimit);
        Assert.Equal(("big", true, "did linger"), await rude.ReplyAsync());

        await rude.SendAsync(Encoding.UTF8.GetBytes(atLimit + " ")); // one more byte, and no line end yet
        var goodbye = await rude.ReplyAsync();
        Assert.False(goodbye.Ok);
        Assert.Contains(Command.MaxLineBytes.ToString(), goodbye.Message);
        Assert.Null(await rude.LineAsync()); // closed
        await UntilAsync(() => h.Server.ClientCount == 1, "the rude one is gone");

        await polite.SendAsync("""{"id":"p","kind":"linger"}""");
        Assert.Equal(("p", true, "did linger"), await polite.ReplyAsync());
        Assert.Equal(2, h.Handler.Count);
    }

    [Fact]
    public async Task A_megabyte_with_no_line_end_closes_the_dashboard_and_the_server_keeps_serving()
    {
        await using var h = new Harness();
        using var rude = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 1, "it is connected");

        // The server hangs up part-way, so the rest of the write fails; that is the point.
        try
        {
            await rude.SendAsync(new byte[1 << 20]);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
        }
        await UntilAsync(() => h.Server.ClientCount == 0, "the rude one is gone");

        await using var client = await h.ClientAsync();
        Assert.True((await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None)).Ok);
        Assert.Equal(1, h.Handler.Count);
    }

    [Fact]
    public async Task Commands_beyond_the_allowance_are_refused_and_keeping_on_closes_the_connection()
    {
        // No refill, so the numbers are exact: 20 pass, the next 15 are refused, the one after closes it.
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 20, RefillPerSecond = 0, MaxRefusals = 15 });
        using var raw = await h.RawAsync();

        for (int i = 0; i < 35; i++) await raw.SendAsync($$"""{"id":"n{{i}}","kind":"linger"}""");
        for (int i = 0; i < 20; i++) Assert.Equal(($"n{i}", true, "did linger"), await raw.ReplyAsync());
        for (int i = 20; i < 35; i++)
        {
            var refused = await raw.ReplyAsync();
            Assert.Equal($"n{i}", refused.Id);
            Assert.False(refused.Ok);
            Assert.Contains("Too many", refused.Message);
        }
        Assert.Equal(20, h.Handler.Count);
        Assert.Equal(1, h.Server.ClientCount);

        await raw.SendAsync("""{"id":"last straw","kind":"linger"}""");
        Assert.Null(await raw.LineAsync());
        await UntilAsync(() => h.Server.ClientCount == 0, "the flooder is gone");
        Assert.Equal(20, h.Handler.Count);
    }

    [Fact]
    public async Task The_allowance_comes_back_with_time()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 2, RefillPerSecond = 20 });
        using var raw = await h.RawAsync();

        for (int i = 0; i < 3; i++) await raw.SendAsync("""{"id":"x","kind":"linger"}""");
        Assert.True((await raw.ReplyAsync()).Ok);
        Assert.True((await raw.ReplyAsync()).Ok);
        Assert.False((await raw.ReplyAsync()).Ok);

        await Task.Delay(300); // 20 a second: well over one command's worth
        await raw.SendAsync("""{"id":"later","kind":"linger"}""");
        Assert.Equal(("later", true, "did linger"), await raw.ReplyAsync());
    }

    [Fact]
    public async Task A_steady_flood_is_closed_even_though_some_of_its_commands_keep_getting_through()
    {
        // About ten lines every 10 to 15 ms against an allowance of 100 a second: a command is accepted every
        // few lines, all the way through. That must not wipe the slate; only holding back until the allowance
        // is whole again does. Run to the end this would be 4,000 lines over several seconds.
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 5, RefillPerSecond = 100, MaxRefusals = 200, WriteTimeout = Soon });
        using var raw = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 1, "it is connected");
        var draining = Task.Run(async () =>
        {
            while (await raw.LineAsync() is not null) { }
        });

        byte[] ten = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"id\":\"x\",\"kind\":\"linger\"}\n", 10)));
        int batches = 0;
        try
        {
            for (; batches < 400 && h.Server.ClientCount == 1; batches++)
            {
                await raw.SendAsync(ten);
                await Task.Delay(10);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
        }

        Assert.Equal(0, h.Server.ClientCount);
        Assert.InRange(batches, 21, 399);          // closed part-way, after more than the 200 refusals took
        Assert.InRange(h.Handler.Count, 6, 3_000); // and some did get through meanwhile
        await draining;
    }

    [Fact]
    public async Task Refusals_are_forgiven_once_the_dashboard_has_held_back()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { BurstCommands = 2, RefillPerSecond = 50, MaxRefusals = 3 });
        using var raw = await h.RawAsync();

        // Three rounds of two refusals each: six in all, twice the limit, but never more than two without a pause.
        for (int round = 0; round < 3; round++)
        {
            await raw.SendAsync(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"id\":\"x\",\"kind\":\"linger\"}\n", 4))));
            var replies = new[] { await raw.ReplyAsync(), await raw.ReplyAsync(), await raw.ReplyAsync(), await raw.ReplyAsync() };
            Assert.Equal(2, replies.Count(r => !r.Ok));
            await Task.Delay(300); // the allowance of 2 is whole again after 40 ms
        }

        Assert.Equal(1, h.Server.ClientCount);
        Assert.Equal(6, h.Handler.Count);
    }

    [Fact]
    public async Task A_flood_of_unreadable_lines_closes_the_connection_too()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { MaxRefusals = 10 });
        using var raw = await h.RawAsync();

        try
        {
            for (int i = 0; i < 200; i++) await raw.SendAsync("garbage");
        }
        catch (IOException)
        {
        }
        await UntilAsync(() => h.Server.ClientCount == 0, "the flooder is gone");
        Assert.Equal(0, h.Handler.Count);
    }

    [Fact]
    public async Task A_handler_that_throws_becomes_a_refusal_and_nothing_else_is_disturbed()
    {
        await using var h = new Harness(handler: new Recorder(c =>
            c.Kind == CommandKind.Query ? throw new InvalidOperationException("secret detail 123") : new Reply { Ok = true, Message = "fine" }));
        await using var client = await h.ClientAsync();

        var failed = await client.SendAsync(new Command { Kind = CommandKind.Query }, Soon, CancellationToken.None);
        var again = await client.SendAsync(new Command { Kind = CommandKind.Query }, Soon, CancellationToken.None);
        var fine = await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None);

        Assert.False(failed.Ok);
        Assert.DoesNotContain("secret", failed.Message); // what went wrong stays in the collector's log
        Assert.False(again.Ok);
        Assert.Equal("fine", fine.Message);
        Assert.True(client.IsConnected);
        Assert.Equal(1, h.Server.ClientCount);
    }

    [Fact]
    public async Task The_handler_that_ships_refuses_everything()
    {
        await using var h = new Harness();
        var server = new SnapshotPipeServer(new NullCommandHandler(), h.Pipe + ".null");
        using var stop = new CancellationTokenSource();
        var accepting = server.AcceptClientsAsync(stop.Token);
        var connection = await CollectorClient.ConnectAsync(Self, TimeSpan.FromSeconds(5), CancellationToken.None, h.Pipe + ".null");
        await using var client = connection.Client!;

        var reply = await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None);

        Assert.False(reply.Ok);
        Assert.Contains("not available yet", reply.Message);
        stop.Cancel();
        await accepting;
    }

    // ---- dashboards that misbehave by doing nothing --------------------------------------------------------

    [Fact]
    public async Task A_dashboard_that_never_reads_is_dropped_and_does_not_hold_up_the_others()
    {
        var limits = new SnapshotPipeServer.Limits { OutBufferBytes = 4096, WriteTimeout = TimeSpan.FromMilliseconds(250) };
        await using var h = new Harness(limits);
        using var deaf = await h.RawAsync();
        using var reader = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 2, "both are connected");

        const int lines = 12;
        byte[] line = SnapshotLine(9, padding: 200_000);
        var reading = Task.Run(async () =>
        {
            var lengths = new List<int>();
            for (int i = 0; i < lines; i++) lengths.Add((await reader.LineAsync())!.Length);
            return lengths;
        });

        var slowest = TimeSpan.Zero;
        for (int i = 0; i < lines; i++)
        {
            var watch = Stopwatch.StartNew();
            await h.Server.BroadcastAsync(line, CancellationToken.None);
            if (watch.Elapsed > slowest) slowest = watch.Elapsed;
        }

        Assert.All(await reading, length => Assert.Equal(line.Length - 1, length)); // every line whole, none lost
        Assert.Equal(1, h.Server.ClientCount);
        // One broadcast waited out the deaf one's time limit; none waited longer than that (with slack for a busy PC).
        Assert.InRange(slowest, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task No_more_dashboards_than_the_limit_are_connected_and_a_place_frees_when_one_leaves()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { MaxClients = 2 });
        var first = await h.RawAsync();
        using var second = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 2, "two are connected");

        var third = await CollectorClient.ConnectAsync(Self, TimeSpan.FromMilliseconds(400), CancellationToken.None, h.Pipe);
        Assert.Equal(ConnectOutcome.NoPipe, third.Outcome);
        Assert.Equal(2, h.Server.ClientCount);

        first.Dispose();
        await UntilAsync(() => h.Server.ClientCount == 1, "the first has left");
        await using var late = await h.ClientAsync();
        Assert.True((await late.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None)).Ok);
        Assert.Equal(3, h.Server.Accepted);
    }

    [Fact]
    public async Task Stopping_the_server_closes_every_connection()
    {
        var h = new Harness();
        using var raw = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 1, "it is connected");

        await h.StopAsync();

        Assert.Null(await raw.LineAsync());
        Assert.Equal(0, h.Server.ClientCount);
    }

    // ---- the client ----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_client_reads_snapshots_in_order()
    {
        await using var h = new Harness();
        await using var client = await h.ClientAsync();
        await UntilAsync(() => h.Server.HasClients, "the client is connected");

        for (int i = 1; i <= 5; i++) await h.Server.BroadcastAsync(SnapshotLine(i), CancellationToken.None);

        var seen = new List<double>();
        using var limit = new CancellationTokenSource(Soon);
        await foreach (var snapshot in client.ReadAsync(limit.Token))
        {
            seen.Add(snapshot.Cpu.TotalPercent);
            if (seen.Count == 5) break;
        }
        Assert.Equal([1, 2, 3, 4, 5], seen);
    }

    [Fact]
    public async Task A_dashboard_that_only_reads_as_the_current_one_does_still_gets_its_snapshots()
    {
        // MainWindow, until it is rewritten, opens the pipe one-way and reads lines with a StreamReader.
        await using var h = new Harness();
        using var pipe = new NamedPipeClientStream(".", h.Pipe, PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        await UntilAsync(() => h.Server.HasClients, "it is connected");

        await h.Server.BroadcastAsync(SnapshotLine(33), CancellationToken.None);

        using var reader = new StreamReader(pipe);
        using var limit = new CancellationTokenSource(Soon);
        Assert.Equal(33, SnapshotJson.Parse((await reader.ReadLineAsync(limit.Token))!)!.Cpu.TotalPercent);
    }

    [Fact]
    public async Task A_reader_that_falls_behind_loses_old_snapshots_but_not_what_only_they_carried()
    {
        await using var h = new Harness();
        await using var client = await h.ClientAsync();
        await UntilAsync(() => h.Server.HasClients, "the client is connected");

        // The first carries the health list; then far more than the client will hold for a slow reader.
        var first = new Snapshot { Health = new HealthInfo() };
        first.Cpu.TotalPercent = 0;
        await h.Server.BroadcastAsync((byte[])[.. JsonSerializer.SerializeToUtf8Bytes(first, SnapshotJson.Options), (byte)'\n'], CancellationToken.None);
        int sent = CollectorClient.MaxWaitingSnapshots + 20;
        for (int i = 1; i <= sent; i++) await h.Server.BroadcastAsync(SnapshotLine(i), CancellationToken.None);
        await h.Server.BroadcastAsync(SnapshotLine(-1), CancellationToken.None); // marks the end
        // Lines are taken in order, so once this is answered the client has taken every line before it.
        Assert.True((await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None)).Ok);

        var seen = new List<Snapshot>();
        using var limit = new CancellationTokenSource(Soon);
        await foreach (var snapshot in client.ReadAsync(limit.Token))
        {
            seen.Add(snapshot);
            if (snapshot.Cpu.TotalPercent == -1) break;
        }

        Assert.Equal(CollectorClient.MaxWaitingSnapshots, seen.Count);
        Assert.NotNull(seen[0].Health);          // carried over from the dropped first one
        Assert.Equal(sent - CollectorClient.MaxWaitingSnapshots + 2, seen[0].Cpu.TotalPercent); // the oldest still held
        Assert.Null(seen[1].Health);
    }

    [Fact]
    public async Task A_command_that_is_not_answered_in_time_fails_and_the_connection_survives()
    {
        using var release = new ManualResetEventSlim();
        await using var h = new Harness(handler: new Recorder(c =>
        {
            if (c.Kind == CommandKind.Query) release.Wait(Soon);
            return new Reply { Ok = true, Message = "answered " + c.Kind };
        }));
        await using var client = await h.ClientAsync();

        var watch = Stopwatch.StartNew();
        var late = await client.SendAsync(new Command { Kind = CommandKind.Query }, TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Assert.False(late.Ok);
        Assert.Contains("did not answer in time", late.Message);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5));
        Assert.True(client.IsConnected);

        // The late answer, when it comes, is for nobody; the next command gets its own.
        release.Set();
        var next = await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None);
        Assert.Equal("answered linger", next.Message);
    }

    [Fact]
    public async Task Cancelling_a_send_throws_and_only_that()
    {
        using var release = new ManualResetEventSlim();
        await using var h = new Harness(handler: new Recorder(_ =>
        {
            release.Wait(Soon);
            return new Reply { Ok = true };
        }));
        await using var client = await h.ClientAsync();
        using var cancel = new CancellationTokenSource(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, cancel.Token));
        release.Set();
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Commands_still_waiting_fail_when_the_connection_drops()
    {
        using var release = new ManualResetEventSlim();
        var h = new Harness(handler: new Recorder(_ =>
        {
            release.Wait(Soon);
            return new Reply { Ok = true };
        }));
        await using var client = await h.ClientAsync();

        var waiting = client.SendAsync(new Command { Kind = CommandKind.Linger }, TimeSpan.FromMinutes(1), CancellationToken.None);
        await UntilAsync(() => h.Handler.Count == 1, "the command is with the handler");
        await h.StopAsync();
        var reply = await waiting.WaitAsync(Soon);
        release.Set();

        Assert.False(reply.Ok);
        Assert.Contains("lost", reply.Message);
        Assert.False(client.IsConnected);
        var after = await client.SendAsync(new Command { Kind = CommandKind.Linger }, Soon, CancellationToken.None);
        Assert.False(after.Ok);
        Assert.Contains("lost", after.Message);
    }

    [Fact]
    public async Task The_client_never_sends_what_the_collector_would_refuse()
    {
        await using var h = new Harness();
        await using var client = await h.ClientAsync();

        var unknown = await client.SendAsync(new Command { Kind = "format.disk" }, Soon, CancellationToken.None);
        var tooLong = await client.SendAsync(new Command { Kind = CommandKind.HoldCheck, Program = new string('p', Command.MaxText + 1) }, Soon, CancellationToken.None);
        var notANumber = await client.SendAsync(new Command { Kind = CommandKind.HoldStart, Minutes = double.NaN }, Soon, CancellationToken.None);

        Assert.False(unknown.Ok);
        Assert.False(tooLong.Ok);
        Assert.False(notANumber.Ok);
        Assert.Equal(0, h.Handler.Count);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task The_client_refuses_a_server_that_is_not_the_expected_program()
    {
        await using var h = new Harness();
        string somethingElse = Path.Combine(Environment.SystemDirectory, "notepad.exe");

        var connection = await CollectorClient.ConnectAsync(somethingElse, TimeSpan.FromSeconds(5), CancellationToken.None, h.Pipe);

        Assert.Equal(ConnectOutcome.NotOurCollector, connection.Outcome);
        Assert.Null(connection.Client);
        Assert.Contains("Not our collector", connection.Detail);
        Assert.Contains(Path.GetFileName(Self), connection.Detail, StringComparison.OrdinalIgnoreCase); // says who it found
        await UntilAsync(() => h.Server.ClientCount == 0, "the client hung up");

        // The same pipe, expected to be the program that really serves it, in another spelling of its path.
        var real = await CollectorClient.ConnectAsync(Self.ToUpperInvariant(), TimeSpan.FromSeconds(5), CancellationToken.None, h.Pipe);
        Assert.Equal(ConnectOutcome.Connected, real.Outcome);
        await real.Client!.DisposeAsync();
    }

    [Fact]
    public async Task The_client_recognises_its_server_when_the_expected_path_goes_through_a_junction()
    {
        // An app started through a junction knows its folder by the junction's name; Windows reports the
        // server's file where it really is. Seen live before the client resolved the expected path.
        await using var h = new Harness();
        using var temp = new TempFolder();
        string link = Path.Combine(temp.Path, "app");
        using (var made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(Self)}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            made.WaitForExit();
            Assert.Equal(0, made.ExitCode);
        }

        try
        {
            var through = await CollectorClient.ConnectAsync(Path.Combine(link, Path.GetFileName(Self)), TimeSpan.FromSeconds(5), CancellationToken.None, h.Pipe);
            Assert.Equal(ConnectOutcome.Connected, through.Outcome);
            await through.Client!.DisposeAsync();

            // A junction does not make every file under it acceptable: another file in the same folder is still refused.
            string other = Directory.GetFiles(link, "*.dll").First();
            var wrong = await CollectorClient.ConnectAsync(other, TimeSpan.FromSeconds(5), CancellationToken.None, h.Pipe);
            Assert.Equal(ConnectOutcome.NotOurCollector, wrong.Outcome);
        }
        finally
        {
            Directory.Delete(link); // removes the junction only, never what it points at
        }
    }

    [Fact]
    public async Task With_no_pipe_the_client_says_so_and_does_not_throw()
    {
        var connection = await CollectorClient.ConnectAsync(Self, TimeSpan.FromMilliseconds(200), CancellationToken.None, "pctuner.test.nobody." + Guid.NewGuid().ToString("N"));

        Assert.Equal(ConnectOutcome.NoPipe, connection.Outcome);
        Assert.Null(connection.Client);
    }

    [Fact]
    public async Task A_server_that_sends_an_endless_line_is_hung_up_on()
    {
        // A planted server: an ordinary pipe in this process that sends more than a line may hold.
        string name = "pctuner.test.planted." + Guid.NewGuid().ToString("N");
        using var planted = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = planted.WaitForConnectionAsync();
        var connection = await CollectorClient.ConnectAsync(Self, TimeSpan.FromSeconds(5), CancellationToken.None, name);
        await using var client = connection.Client!;
        await accepted;

        await planted.WriteAsync(SnapshotLine(5));
        var flood = Task.Run(async () =>
        {
            byte[] chunk = Encoding.ASCII.GetBytes(new string('[', 1 << 20));
            try
            {
                for (int i = 0; i < 64; i++) await planted.WriteAsync(chunk); // 64 MiB if it were all taken
                return false;
            }
            catch (IOException)
            {
                return true; // the client hung up
            }
        });

        var seen = new List<Snapshot>();
        using var limit = new CancellationTokenSource(Soon);
        await foreach (var snapshot in client.ReadAsync(limit.Token)) seen.Add(snapshot);

        Assert.Single(seen);
        Assert.False(client.IsConnected);
        Assert.Contains("longer than", client.EndReason);
        Assert.True(await flood.WaitAsync(Soon));
    }

    [Fact]
    public async Task Lines_that_are_not_snapshots_are_skipped_and_reading_goes_on()
    {
        string name = "pctuner.test.planted." + Guid.NewGuid().ToString("N");
        using var planted = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = planted.WaitForConnectionAsync();
        var connection = await CollectorClient.ConnectAsync(Self, TimeSpan.FromSeconds(5), CancellationToken.None, name);
        await using var client = connection.Client!;
        await accepted;

        string deep = new string('[', 200) + new string(']', 200);
        await planted.WriteAsync(Encoding.UTF8.GetBytes(
            "garbage\n" + deep + "\n{\"cpu\":" + deep + "}\n{\"reply\":" + deep + "}\n{\"reply\":{\"id\":\"nobody\",\"ok\":true}}\n\r\n"));
        await planted.WriteAsync(SnapshotLine(11));

        using var limit = new CancellationTokenSource(Soon);
        await foreach (var snapshot in client.ReadAsync(limit.Token))
        {
            Assert.Equal(11, snapshot.Cpu.TotalPercent); // the first thing that comes out is the real one
            break;
        }
        Assert.True(client.IsConnected, client.EndReason);
    }

    [Fact]
    public void The_collector_is_only_ever_started_from_the_apps_own_folder()
    {
        Assert.True(Path.IsPathFullyQualified(CollectorClient.ServicePath));
        Assert.Equal(AppContext.BaseDirectory.TrimEnd('\\'), Path.GetDirectoryName(CollectorClient.ServicePath));
        Assert.Equal("PcTuner.Service.exe", Path.GetFileName(CollectorClient.ServicePath));
        // Starting it is not done here: it would be a real collector. It is done in the live check.
    }

    // ---- snapshot lines ------------------------------------------------------------------------------------

    [Fact]
    public void A_snapshot_line_that_is_too_long_or_too_deep_is_not_read()
    {
        string deep = "{\"cpu\":" + new string('[', SnapshotJson.MaxDepth + 1) + new string(']', SnapshotJson.MaxDepth + 1) + "}";
        string longLine = "{\"framesUnavailable\":\"" + new string('x', SnapshotJson.MaxLineBytes) + "\"}";

        Assert.Equal(SnapshotJson.MaxDepth, SnapshotJson.Options.MaxDepth);
        Assert.Null(SnapshotJson.Parse(deep));
        Assert.Null(SnapshotJson.Parse(Encoding.UTF8.GetBytes(deep)));
        Assert.Null(SnapshotJson.Parse(longLine));
        Assert.Null(SnapshotJson.Parse(Encoding.UTF8.GetBytes(longLine)));
        Assert.NotNull(SnapshotJson.Parse(SnapshotLine(1).AsSpan()[..^1]));
    }

    [Fact]
    public async Task A_sample_over_the_line_limit_is_not_sent()
    {
        await using var h = new Harness(new SnapshotPipeServer.Limits { WriteTimeout = Soon });
        using var raw = await h.RawAsync();
        await UntilAsync(() => h.Server.ClientCount == 1, "it is connected");

        await h.Server.BroadcastAsync(SnapshotLine(1, padding: SnapshotJson.MaxLineBytes), CancellationToken.None);
        await h.Server.BroadcastAsync(SnapshotLine(2), CancellationToken.None);

        Assert.Equal(2, SnapshotJson.Parse((await raw.LineAsync())!)!.Cpu.TotalPercent);
    }

    // ---- who may open the pipe -----------------------------------------------------------------------------

    [Fact]
    public async Task The_pipe_is_owned_by_this_account_alone_and_labelled_against_lower_integrity()
    {
        await using var h = new Harness();
        using var raw = await h.RawAsync();
        using var me = WindowsIdentity.GetCurrent();
        // An elevated run (a build server) owns what it makes as the Administrators group and carries a high
        // label, so the strings below differ. PcTuner is made to run unelevated; that is what this checks.
        if (new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return;

        using var handle = Native.Open($@"\\.\pipe\{h.Pipe}", Native.ReadControl, out int error);
        Assert.True(!handle.IsInvalid, $"error {error}");
        string sddl = Native.Sddl(handle);

        // Owner: this account. Access: NETWORK denied, this account allowed, nobody else mentioned.
        Assert.StartsWith($"O:{me.User!.Value}", sddl);
        Assert.Contains($"D:P(D;;FA;;;NU)(A;;FA;;;{me.User.Value})S:", sddl);
        // Label: medium integrity, no write-up, no read-up.
        Assert.Contains("(ML;;NWNR;;;ME)", sddl);
    }

    [Fact]
    public async Task A_low_integrity_program_of_the_same_account_cannot_open_the_pipe_even_to_read()
    {
        await using var h = new Harness();
        string path = $@"\\.\pipe\{h.Pipe}";

        // What .NET makes for CurrentUserOnly, for comparison: a low-integrity token of this account can read it.
        string plainName = h.Pipe + ".plain";
        using var plain = new NamedPipeServerStream(plainName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Assert.Equal(0, Native.OpenAtLowIntegrity($@"\\.\pipe\{plainName}", Native.GenericRead));

        Assert.Equal(Native.AccessDenied, Native.OpenAtLowIntegrity(path, Native.GenericRead));
        Assert.Equal(Native.AccessDenied, Native.OpenAtLowIntegrity(path, Native.GenericRead | Native.GenericWrite));

        // And this process, at its own integrity, still can.
        using var raw = await h.RawAsync();
        await raw.SendAsync("""{"id":"x","kind":"linger"}""");
        Assert.True((await raw.ReplyAsync()).Ok);
    }

    [Fact]
    public async Task The_pipe_cannot_be_opened_through_the_network_path()
    {
        // The comparison first: a CurrentUserOnly pipe as .NET makes it can be opened through \\localhost by the
        // same account. If that does not work on this PC (no file-sharing client), there is nothing to compare.
        string plainName = "pctuner.test.plain." + Guid.NewGuid().ToString("N");
        using var plain = new NamedPipeServerStream(plainName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using (var viaNetwork = Native.Open($@"\\localhost\pipe\{plainName}", Native.GenericRead | Native.GenericWrite, out _))
        {
            if (viaNetwork.IsInvalid) return;
        }

        await using var h = new Harness();
        using var refused = Native.Open($@"\\localhost\pipe\{h.Pipe}", Native.GenericRead | Native.GenericWrite, out int error);

        Assert.True(refused.IsInvalid);
        Assert.Equal(Native.AccessDenied, error);
        using var local = await h.RawAsync(); // while the local name works
    }

    [Fact]
    public async Task The_collector_does_not_join_a_pipe_someone_else_created_first_and_takes_over_when_it_is_gone()
    {
        // A squatter: one end of a pipe under the collector's name, made first, with room for more ends, so
        // that a collector which did not insist on being first could add its own beside it.
        string name = "pctuner.test.squat." + Guid.NewGuid().ToString("N");
        var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, new SnapshotPipeServer.Limits().MaxClients,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var h = new Harness(pipe: name);

        // The first to connect reaches the squatter. A second finds no free end, because the collector has
        // not added one. (Had it joined, the second would be talking to the collector on a pipe it does not own.)
        var accepted = squatter.WaitForConnectionAsync();
        using (var one = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        using (var two = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await one.ConnectAsync(5000);
            await accepted.WaitAsync(Soon);
            await Assert.ThrowsAsync<TimeoutException>(() => two.ConnectAsync(1500)); // longer than the collector's retry
        }
        Assert.Equal(0, h.Server.Accepted);

        squatter.Dispose();
        using var raw = await h.RawAsync(); // the collector tries again every second
        await raw.SendAsync("""{"id":"x","kind":"linger"}""");
        Assert.True((await raw.ReplyAsync()).Ok);
        Assert.Equal(1, h.Server.Accepted);
    }

    /// <summary>The few Windows calls the tests need to look at a pipe the way another program would.</summary>
    private static class Native
    {
        public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ReadControl = 0x00020000;
        public const int AccessDenied = 5;

        public static SafeFileHandle Open(string path, uint access, out int error)
        {
            var handle = CreateFileW(path, access, 0, IntPtr.Zero, 3 /* open existing */, 0, IntPtr.Zero);
            error = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            return handle;
        }

        /// <summary>
        /// Tries to open a path as a low-integrity copy of this process's own identity would (which is how a
        /// browser's sandboxed process appears to Windows). Returns 0 when it opened, otherwise the error.
        /// Lowering the integrity of a copy of one's own token needs no privilege.
        /// </summary>
        public static int OpenAtLowIntegrity(string path, uint access)
        {
            const uint TokenDuplicate = 0x2, TokenQuery = 0x8, TokenAllAccess = 0xF01FF;
            const int SecurityImpersonation = 2, TokenImpersonation = 2, TokenIntegrityLevel = 25;
            const uint SeGroupIntegrity = 0x20;

            Assert.True(OpenProcessToken(GetCurrentProcess(), TokenDuplicate | TokenQuery, out var token));
            using (token)
            {
                Assert.True(DuplicateTokenEx(token, TokenAllAccess, IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var low));
                using (low)
                {
                    Assert.True(ConvertStringSidToSidW("S-1-16-4096", out IntPtr lowSid)); // low mandatory level
                    IntPtr label = Marshal.AllocHGlobal(Marshal.SizeOf<TokenMandatoryLabel>());
                    try
                    {
                        Marshal.StructureToPtr(new TokenMandatoryLabel { Sid = lowSid, Attributes = SeGroupIntegrity }, label, false);
                        Assert.True(SetTokenInformation(low, TokenIntegrityLevel, label, (uint)Marshal.SizeOf<TokenMandatoryLabel>() + GetLengthSid(lowSid)));

                        // Opened on a thread of its own, so the borrowed identity never leaks into another test.
                        int result = -1;
                        var thread = new Thread(() =>
                        {
                            if (!SetThreadToken(IntPtr.Zero, low))
                            {
                                result = -2;
                                return;
                            }
                            try
                            {
                                using var handle = Open(path, access, out result);
                            }
                            finally
                            {
                                RevertToSelf();
                            }
                        });
                        thread.Start();
                        thread.Join();
                        Assert.True(result >= 0, "the low-integrity identity could not be put on");
                        return result;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(label);
                        LocalFree(lowSid);
                    }
                }
            }
        }

        public static string Sddl(SafeHandle handle)
        {
            const int Owner = 1, Group = 2, Dacl = 4, Label = 0x10, KernelObject = 6;
            Assert.Equal(0u, GetSecurityInfo(handle, KernelObject, Owner | Group | Dacl | Label, out _, out _, out _, out _, out IntPtr descriptor));
            try
            {
                Assert.True(ConvertSecurityDescriptorToStringSecurityDescriptorW(descriptor, 1, Owner | Group | Dacl | Label, out IntPtr text, out _));
                try
                {
                    return Marshal.PtrToStringUni(text)!;
                }
                finally
                {
                    LocalFree(text);
                }
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenMandatoryLabel
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, int share, IntPtr security, int disposition, int flags, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int level, int type, out SafeAccessTokenHandle duplicate);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ConvertStringSidToSidW(string text, out IntPtr sid);

        [DllImport("advapi32.dll")]
        private static extern uint GetLengthSid(IntPtr sid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr information, uint length);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetThreadToken(IntPtr thread, SafeAccessTokenHandle token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool RevertToSelf();

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern uint GetSecurityInfo(SafeHandle handle, int type, int information, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(IntPtr descriptor, int revision, int information, out IntPtr text, out int length);
    }
}
