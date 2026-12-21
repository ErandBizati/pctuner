using System.Diagnostics;

namespace PcTuner.Core.Storage;

/// <summary>A program that has a file open.</summary>
/// <param name="Service">The service's short name when the program is a service; empty otherwise.</param>
public sealed record FileUser(int ProcessId, string Name, string Service);

/// <summary>
/// "Who has it open?" for one file, asked of Windows' Restart Manager, which needs no administrator rights.
/// It often has no answer: most programs open a file, write and close it again, and only a program holding
/// the file open at the moment of asking is named. 12 to 65 ms a file on the development PC, so it is asked
/// only for the one file the user clicks.
/// </summary>
public static unsafe class FileUsers
{
    /// <summary>The programs that have the file open now; empty when none, or when Windows cannot say. Never throws.</summary>
    public static IReadOnlyList<FileUser> WhoHasItOpen(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 32000 || path.Contains('\0')) return [];
            path = StorageNative.StripPrefix(path);
            if (!Path.IsPathFullyQualified(path)) return [];

            char* key = stackalloc char[33]; // CCH_RM_SESSION_KEY + 1
            if (StorageNative.RmStartSession(out uint session, 0, key) != 0) return [];
            try
            {
                if (StorageNative.RmRegisterResources(session, 1, [path], 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return [];
                uint count = 8;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    byte[] buffer = new byte[StorageNative.RmProcessInfoSize * (int)count];
                    int result;
                    uint needed;
                    uint have = count;
                    fixed (byte* info = buffer) result = StorageNative.RmGetList(session, out needed, ref have, info, out _);
                    if (result == StorageNative.ErrorMoreData)
                    {
                        count = Math.Min(Math.Max(needed, count * 2), 1024);
                        continue;
                    }
                    if (result != 0) return [];
                    return Read(buffer, (int)Math.Min(have, count));
                }
                return [];
            }
            finally
            {
                StorageNative.RmEndSession(session);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return [];
        }
    }

    private static List<FileUser> Read(byte[] buffer, int count)
    {
        var users = new List<FileUser>(count);
        for (int i = 0; i < count; i++)
        {
            int at = i * StorageNative.RmProcessInfoSize;
            int pid = BitConverter.ToInt32(buffer, at);
            string name = Text(buffer, at + StorageNative.RmAppName, StorageNative.RmAppNameChars);
            string service = Text(buffer, at + StorageNative.RmServiceName, StorageNative.RmServiceChars);
            if (name.Length == 0) name = ProcessName(pid);
            users.Add(new FileUser(pid, name, service));
        }
        return users;
    }

    private static string Text(byte[] buffer, int at, int chars)
    {
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(buffer.AsSpan(at, chars * 2));
        int end = span.IndexOf('\0');
        return new string(end < 0 ? span : span[..end]);
    }

    private static string ProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return $"process {pid}";
        }
    }
}
