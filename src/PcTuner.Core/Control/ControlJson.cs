using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcTuner.Core.Control;

/// <summary>
/// How commands and replies are written and read, and the checks a command must pass before anything acts
/// on it. Both ends use the same code, so a dashboard never sends what its collector would refuse.
/// </summary>
public static class ControlJson
{
    /// <summary>A command is one object holding plain values, a list of metric names and at most one alert rule.</summary>
    public const int CommandMaxDepth = 4;

    /// <summary>A reply holds at most: reply, series set, list, series, values.</summary>
    public const int ReplyMaxDepth = 12;

    /// <summary>
    /// For reading a command, which is untrusted input. Stricter than the snapshot options on purpose:
    /// numbers must be JSON numbers (not text, not "NaN"), nesting is shallow, a property may appear once,
    /// a null where text is expected is an error, and there are no comments or trailing commas. Properties
    /// this build does not know are skipped, so a newer dashboard can still talk to an older collector.
    /// Nothing here is polymorphic: the types read are sealed classes with no type discriminator.
    /// </summary>
    public static readonly JsonSerializerOptions CommandOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = CommandMaxDepth,
        NumberHandling = JsonNumberHandling.Strict,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
    };

    /// <summary>
    /// For a reply. A series has gaps, which both ends write as the text "NaN", exactly as in a snapshot.
    /// </summary>
    public static readonly JsonSerializerOptions ReplyOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = ReplyMaxDepth,
    };

    /// <summary>How every reply line starts. No snapshot starts this way, so one look tells them apart.</summary>
    public static ReadOnlySpan<byte> ReplyPrefix => "{\"reply\":"u8;

    private sealed class ReplyLine
    {
        public Reply? Reply { get; set; }
    }

    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        CommandKind.Query, CommandKind.WatchStart, CommandKind.WatchStop, CommandKind.WatchForget,
        CommandKind.AlertSet, CommandKind.AlertRemove, CommandKind.HoldCheck, CommandKind.HoldStart,
        CommandKind.HoldRelease, CommandKind.Linger,
    };

    public static bool IsKnownKind(string? kind) => kind is not null && Kinds.Contains(kind);

    /// <summary>A command as the bytes of one line, without the line end.</summary>
    public static byte[] Write(Command command) => JsonSerializer.SerializeToUtf8Bytes(command, CommandOptions);

    /// <summary>A reply as the bytes of one line, <c>{"reply":{...}}</c>, without the line end.</summary>
    public static byte[] Write(Reply reply) => JsonSerializer.SerializeToUtf8Bytes(new ReplyLine { Reply = reply }, ReplyOptions);

    /// <summary>
    /// Reads one line as a command and checks it. Null, with the reason in plain words, for anything that
    /// is too long, is not a command, or breaks a limit. Never throws for bad input.
    /// </summary>
    public static Command? ReadCommand(ReadOnlySpan<byte> line, out string problem)
    {
        if (line.Length > Command.MaxLineBytes)
        {
            problem = $"The line is longer than {Command.MaxLineBytes} bytes.";
            return null;
        }

        Command? command;
        try
        {
            command = JsonSerializer.Deserialize<Command>(line, CommandOptions);
        }
        catch (JsonException)
        {
            // The parser's own message can quote the input; the caller gets a fixed sentence instead.
            problem = "The line is not a command: it is not the JSON this collector reads.";
            return null;
        }

        if (command is null)
        {
            problem = "The line is not a command.";
            return null;
        }
        if (Problem(command) is { } found)
        {
            problem = found;
            return null;
        }
        problem = "";
        return command;
    }

    /// <summary>Reads a <c>{"reply":{...}}</c> line. Null when it is not one.</summary>
    public static Reply? ReadReply(ReadOnlySpan<byte> line)
    {
        try
        {
            return JsonSerializer.Deserialize<ReplyLine>(line, ReplyOptions)?.Reply;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// What is wrong with a command, or null when it is within every limit: a known kind, every text short
    /// and free of control characters, every number finite and in range. It says nothing about whether the
    /// command makes sense; that is the handler's business.
    /// </summary>
    public static string? Problem(Command command)
    {
        if (!IsKnownKind(command.Kind)) return "There is no command of that kind.";
        if (Text(command.Id, "Id") is { } id) return id;
        if (Text(command.Program, "Program") is { } program) return program;
        if (Text(command.Target, "Target") is { } target) return target;
        if (Text(command.Label, "Label") is { } label) return label;
        if (!double.IsFinite(command.Minutes) || command.Minutes < 0) return "Minutes must be a number, zero or more.";
        if (command.MaxPointsWanted is < 0 or > Command.MaxPoints) return $"At most {Command.MaxPoints} points can be asked for.";

        if (command.Metrics is null) return "Metrics is missing.";
        if (command.Metrics.Count > Command.MaxMetrics) return $"At most {Command.MaxMetrics} metrics can be asked for at once.";
        foreach (string metric in command.Metrics)
            if (Text(metric, "A metric name") is { } bad) return bad;

        if (command.Alert is { } alert)
        {
            if (Text(alert.Id, "The alert's id") is { } alertId) return alertId;
            if (Text(alert.Metric, "The alert's metric") is { } alertMetric) return alertMetric;
            if (!Enum.IsDefined(alert.Op)) return "The alert's comparison is not one this collector knows.";
            if (!double.IsFinite(alert.Value)) return "The alert's value must be a number.";
            if (!double.IsFinite(alert.ForSeconds) || alert.ForSeconds < 0) return "The alert's time must be a number, zero or more.";
            if (alert.Latest is { } latest && !double.IsFinite(latest)) return "The alert's latest value must be a number.";
        }
        return null;
    }

    private static string? Text(string? value, string what)
    {
        if (value is null) return $"{what} is missing.";
        if (value.Length > Command.MaxText) return $"{what} is longer than {Command.MaxText} characters.";
        foreach (char c in value)
            if (char.IsControl(c)) return $"{what} holds a character that is not text.";
        return null;
    }
}

/// <summary>Stands in until the real handlers exist: every command is refused, politely.</summary>
public sealed class NullCommandHandler : ICommandHandler
{
    public Reply Handle(Command command) => new() { Id = command.Id, Ok = false, Message = "That is not available yet." };
}
