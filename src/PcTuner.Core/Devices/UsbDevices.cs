using PcTuner.Core.Native;
using static PcTuner.Core.Native.CoreAudioNative;

namespace PcTuner.Core.Devices;

/// <summary>What kind of thing a USB device is, read from Windows' device tree. Read only.</summary>
public static class UsbDevices
{
    private const int Phantom = 1, ClassProperty = 8, FriendlyName = 0xD, Description = 1;
    private const int ByEnumerator = 1, PresentOnly = 0x100;
    private static PropertyKey BusReportedName => new() { Format = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 4 };

    /// <summary>
    /// Turns the path Windows hands a notification (<c>\\?\USB#VID_1234&amp;PID_5678#serial#{class}</c>) into the
    /// device's instance path (<c>USB\VID_1234&amp;PID_5678\serial</c>); "" when it is not such a path.
    /// </summary>
    public static string InstancePath(string link)
    {
        string text = link.StartsWith(@"\\?\", StringComparison.Ordinal) ? link[4..] : link;
        string[] parts = text.Split('#');
        return parts.Length >= 3 ? $@"{parts[0]}\{parts[1]}\{parts[2]}".ToUpperInvariant() : "";
    }

    /// <summary>The instance paths of the USB devices connected now.</summary>
    public static List<string> Present()
    {
        if (CM_Get_Device_ID_List_Size(out int length, "USB", ByEnumerator | PresentOnly) != 0 || length <= 1) return [];
        var buffer = new char[length];
        if (CM_Get_Device_ID_List("USB", buffer, length, ByEnumerator | PresentOnly) != 0) return [];
        return [.. new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(id => id.ToUpperInvariant())];
    }

    /// <summary>The device's generic class and its name; ("USB device", "") when Windows no longer knows it.</summary>
    public static (string Class, string Name) Describe(string instancePath)
    {
        if (instancePath.Length == 0) return ("USB device", "");
        if (CM_Locate_DevNode(out int node, instancePath, 0) != 0 && CM_Locate_DevNode(out node, instancePath, Phantom) != 0) return ("USB device", "");

        string name = BusName(node) is { Length: > 0 } reported ? reported
            : Property(node, FriendlyName) is { Length: > 0 } friendly ? friendly : Property(node, Description) ?? "";
        var classes = new List<string> { Property(node, ClassProperty) ?? "" };
        // A device that is several things at once (sound and buttons, a camera and a microphone) lists them below itself.
        if (CM_Get_Child(out int child, node, 0) == 0)
        {
            int guard = 0;
            do classes.Add(Property(child, ClassProperty) ?? "");
            while (++guard < 32 && CM_Get_Sibling(out child, child, 0) == 0);
        }
        return (Classify(classes), name);
    }

    /// <summary>The most telling of a device's Windows classes, as a generic description. Public for tests.</summary>
    public static string Classify(IEnumerable<string> classes)
    {
        var set = new HashSet<string>(classes, StringComparer.OrdinalIgnoreCase);
        if (set.Contains("MEDIA") || set.Contains("AudioEndpoint")) return "USB audio device";
        if (set.Contains("Camera") || set.Contains("Image")) return "USB camera";
        if (set.Contains("DiskDrive") || set.Contains("WPD") || set.Contains("SCSIAdapter")) return "USB storage";
        if (set.Contains("Bluetooth")) return "Bluetooth adapter";
        if (set.Contains("Net")) return "USB network adapter";
        if (set.Contains("HIDClass") || set.Contains("Keyboard") || set.Contains("Mouse") || set.Contains("XnaComposite") || set.Contains("XboxComposite")) return "USB input device";
        if (set.Contains("Printer")) return "USB printer";
        return "USB device";
    }

    private static string? Property(int node, int property)
    {
        var text = new char[512];
        int size = text.Length * 2;
        return CM_Get_DevNode_Registry_Property(node, property, IntPtr.Zero, text, ref size, 0) == 0
            ? new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')))
            : null;
    }

    private static string? BusName(int node)
    {
        var text = new char[512];
        int size = text.Length * 2;
        var key = BusReportedName;
        return CM_Get_DevNode_Property(node, ref key, out int type, text, ref size, 0) == 0 && type == 0x12 // a string
            ? new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')))
            : null;
    }
}
