using System.Runtime.InteropServices;
using PcTuner.Core.Guided;
using PcTuner.Core.Native;

namespace PcTuner.Core.Devices;

/// <summary>
/// One live look at sound, for "check again" in a guided fix: the default devices, the audio services, a
/// silent test stream on the output and the level over about a second. It reads and it plays silence for a
/// fraction of a second; it changes nothing. Asked for by a person pressing a button, never on a timer.
/// </summary>
public static class SoundProbe
{
    /// <summary>
    /// Takes the look on a thread of its own and gives up after <paramref name="timeout"/>: a broken audio
    /// service may never answer, and that is then the answer (<see cref="SoundCheck.Answered"/> is false).
    /// </summary>
    public static SoundCheck Check(TimeSpan timeout) => Check(timeout, Read);

    private static int _looking;

    /// <summary>
    /// As above, with the look itself handed in (tests). A look that never returned is still out there on
    /// its thread; while it is, no further thread is started, so pressing "check again" against an audio
    /// service that hangs leaves one stuck thread behind and not one for every press.
    /// </summary>
    public static SoundCheck Check(TimeSpan timeout, Func<SoundCheck> read)
    {
        if (Interlocked.CompareExchange(ref _looking, 1, 0) != 0) return new SoundCheck { Answered = false };
        SoundCheck? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = read();
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException or UnauthorizedAccessException)
            {
                Log.Warn($"guided fix: sound could not be read ({e.GetType().Name} 0x{e.HResult:X8})");
                result = new SoundCheck { Answered = false };
            }
            finally
            {
                Volatile.Write(ref _looking, 0);
            }
        }) { IsBackground = true, Name = "sound check" };
        thread.Start();
        return thread.Join(timeout) && result is not null ? result : new SoundCheck { Answered = false };
    }

    private static SoundCheck Read()
    {
        using var reader = new SoundReader();
        var (audio, builder) = reader.Services();
        var output = reader.Default(CoreAudioNative.Render, out _);
        var input = reader.Default(CoreAudioNative.Capture, out _);
        var probe = reader.Probe(output?.Id, onlyIfInUse: false, () => DateTimeOffset.Now, waitMs: 1500);

        float? peak = null;
        if (output is not null)
            for (int i = 0; i < 5; i++)
            {
                if (reader.Peak(output.Id) is { } level) peak = Math.Max(peak ?? 0, level);
                if (i < 4) Thread.Sleep(200);
            }
        var volume = output is null ? null : reader.Volume(output.Id);
        return new SoundCheck
        {
            AudioService = audio, EndpointBuilder = builder, Output = output, Input = input, Probe = probe,
            Peak = peak, Muted = volume?.Muted, Volume = volume?.Volume,
        };
    }
}
