using System.IO;

namespace PcTuner.App.Scene;

/// <summary>
/// Counts what the dashboard draws, so its cost can be measured from outside without changing it: how many
/// pictures of the exploded drawing were made, and how many of the display's frames the app was woken for.
/// Counting is two additions; nothing here asks for a frame. A development run writes the counts once a
/// second with <c>--cost-log</c> (see MainWindow.Diagnostics.cs).
/// </summary>
public static class FrameMeter
{
    private static long _drawn, _woken;
    private static Timer? _writer;

    /// <summary>Pictures of a 3D scene drawn since the app started.</summary>
    public static long Drawn => Interlocked.Read(ref _drawn);

    /// <summary>Times the app asked to be called for a frame of the display and was, drawn or not.</summary>
    public static long Woken => Interlocked.Read(ref _woken);

    public static void CountDrawn() => Interlocked.Increment(ref _drawn);

    public static void CountWoken() => Interlocked.Increment(ref _woken);

    /// <summary>Writes "seconds, drawn in that second, woken in that second" to a file once a second, from a timer of its own.</summary>
    public static void WriteTo(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder) Directory.CreateDirectory(folder);
        File.WriteAllText(path, "second,drawn,woken\n");
        long drawn = Drawn, woken = Woken;
        int second = 0;
        _writer = new Timer(_ =>
        {
            long d = Drawn, w = Woken;
            try
            {
                File.AppendAllText(path, $"{++second},{d - drawn},{w - woken}\n");
            }
            catch (IOException)
            {
            }
            (drawn, woken) = (d, w);
        }, null, 1000, 1000);
    }
}
