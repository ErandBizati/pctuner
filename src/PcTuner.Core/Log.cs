namespace PcTuner.Core;

/// <summary>
/// A small file log in <c>%LOCALAPPDATA%\PcTuner\logs</c>, so that a crash or a failing sampler leaves
/// something behind to read. It never throws: a tool that watches the machine must not fall over because
/// its own log could not be written.
/// </summary>
public static class Log
{
    private const long MaxBytes = 1 << 20; // then the file is rotated to "<name>.old.log"

    private static readonly object Gate = new();
    private static string? _path;
    private static string? _lastMessage;
    private static int _repeats;

    public static string Directory { get; } = Store.DataFolder.PathOf("logs");

    /// <summary>Chooses the file to write to, e.g. "collector" or "dashboard". Until called, messages are dropped.</summary>
    public static void Start(string name)
    {
        lock (Gate) _path = Path.Combine(Directory, name + ".log");
        Info($"started, version {typeof(Log).Assembly.GetName().Version}, pid {Environment.ProcessId}");
        // Found before there was a log to write it to: a data folder override that was refused.
        if (Store.DataFolder.OverrideProblem is { } problem) Warn(problem);
    }

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (_path is null) return;
            try
            {
                // A fault that recurs every second would otherwise fill the log with one line.
                if (message == _lastMessage)
                {
                    _repeats++;
                    return;
                }

                System.IO.Directory.CreateDirectory(Directory);
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                    File.Move(_path, Path.ChangeExtension(_path, ".old.log"), overwrite: true);

                using var writer = File.AppendText(_path);
                if (_repeats > 0) writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} INFO  (previous message repeated {_repeats} more times)");
                writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}");
                _lastMessage = message;
                _repeats = 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
