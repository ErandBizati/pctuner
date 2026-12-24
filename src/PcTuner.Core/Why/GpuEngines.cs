namespace PcTuner.Core.Why;

/// <summary>
/// The kinds of work a graphics card does, as Windows counts them. Each is a separate queue on the card
/// (an "engine"), with its own percentage: a card can be drawing at 20% and decoding video at 60% at once.
/// The numbers are the positions in the arrays the collector sends, so kinds are only ever added at the end.
/// </summary>
public enum GpuEngineKind
{
    /// <summary>Drawing: games, the desktop, animated windows ("3D", "Graphics_1").</summary>
    ThreeD = 0,
    /// <summary>Calculations on the card that are not drawing ("Compute_0", "Cuda").</summary>
    Compute = 1,
    /// <summary>Moving image data ("Copy").</summary>
    Copy = 2,
    VideoDecode = 3,
    VideoEncode = 4,
    /// <summary>Every engine type not named above.</summary>
    Other = 5,
}

public static class GpuEngines
{
    public const int Kinds = 6;

    /// <summary>
    /// The kind for the end of a counter instance's name, the part after "engtype_": "3D", "VideoDecode",
    /// "Compute_0". Names differ between drivers, so anything not recognised is <see cref="GpuEngineKind.Other"/>.
    /// </summary>
    public static GpuEngineKind Parse(ReadOnlySpan<char> type)
    {
        const StringComparison Any = StringComparison.OrdinalIgnoreCase;
        if (type.Equals("3D", Any) || type.StartsWith("Graphics", Any)) return GpuEngineKind.ThreeD;
        if (type.Equals("VideoDecode", Any)) return GpuEngineKind.VideoDecode;
        if (type.Equals("VideoEncode", Any)) return GpuEngineKind.VideoEncode;
        if (type.Equals("Copy", Any)) return GpuEngineKind.Copy;
        if (type.StartsWith("Compute", Any) || type.Equals("Cuda", Any)) return GpuEngineKind.Compute;
        return GpuEngineKind.Other;
    }

    /// <summary>The kind in words, as it reads after "the": "3D engine", "video decode engine".</summary>
    public static string Words(GpuEngineKind kind) => kind switch
    {
        GpuEngineKind.ThreeD => "3D engine",
        GpuEngineKind.Compute => "compute engine",
        GpuEngineKind.Copy => "copy engine",
        GpuEngineKind.VideoDecode => "video decode engine",
        GpuEngineKind.VideoEncode => "video encode engine",
        _ => "other engines",
    };

    /// <summary>The short name used in lists: "3D", "video decode".</summary>
    public static string Short(GpuEngineKind kind) => kind switch
    {
        GpuEngineKind.ThreeD => "3D",
        GpuEngineKind.Compute => "compute",
        GpuEngineKind.Copy => "copy",
        GpuEngineKind.VideoDecode => "video decode",
        GpuEngineKind.VideoEncode => "video encode",
        _ => "other",
    };

    /// <summary>The name a catalog entry uses for the kind: "3d", "compute", "copy", "decode", "encode", "other".</summary>
    public static string Key(GpuEngineKind kind) => kind switch
    {
        GpuEngineKind.ThreeD => "3d",
        GpuEngineKind.Compute => "compute",
        GpuEngineKind.Copy => "copy",
        GpuEngineKind.VideoDecode => "decode",
        GpuEngineKind.VideoEncode => "encode",
        _ => "other",
    };

    public static readonly string[] Keys = ["3d", "compute", "copy", "decode", "encode", "other"];

    /// <summary>
    /// The busiest kind and its value: the figure Task Manager's GPU column shows for a process, which is its
    /// busiest engine and not the engines added together. (-1, 0) when nothing is in use or the array is missing.
    /// </summary>
    public static (int Kind, double Percent) Busiest(double[]? engines)
    {
        int kind = -1;
        double most = 0;
        if (engines is null) return (kind, most);
        for (int i = 0; i < engines.Length && i < Kinds; i++)
            if (engines[i] > most) (kind, most) = (i, engines[i]);
        return (kind, most);
    }

    public static double At(double[]? engines, int kind) => engines is not null && kind >= 0 && kind < engines.Length ? engines[kind] : 0;
}
