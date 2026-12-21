using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcTuner.Core.Storage;

/// <summary>
/// The Windows calls behind the drive map, the live-writes reader and "who has it open". Every layout here
/// was checked against the Windows 10 SDK headers (10.0.22621: WinBase.h, minwinbase.h, winioctl.h,
/// RestartManager.h); the offsets are written next to each read. None of it needs administrator rights.
/// </summary>
internal static unsafe class StorageNative
{
    // Access rights and flags (winnt.h / WinBase.h).
    public const uint FileListDirectory = 0x0001, FileTraverse = 0x0020, FileReadAttributes = 0x0080, Synchronize = 0x00100000;
    public const uint ShareAll = 7, OpenExisting = 3;
    public const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    // FILE_INFO_BY_HANDLE_CLASS (minwinbase.h): FileBasicInfo = 0, so FileStandardInfo = 1 and FileFullDirectoryInfo = 14.
    public const int FileStandardInfo = 1, FileFullDirectoryInfo = 14;

    // FILE_FULL_DIR_INFO (WinBase.h): NextEntryOffset 0, FileIndex 4, CreationTime 8, LastAccessTime 16,
    // LastWriteTime 24, ChangeTime 32, EndOfFile 40, AllocationSize 48, FileAttributes 56, FileNameLength 60
    // (bytes), EaSize 64 (holds the reparse tag when the entry is a reparse point), FileName 68.
    public const int DirNext = 0, DirLastWrite = 24, DirEndOfFile = 40, DirAllocation = 48, DirAttributes = 56,
        DirNameLength = 60, DirEaSize = 64, DirName = 68;

    // FILE_STANDARD_INFO: AllocationSize 0, EndOfFile 8, NumberOfLinks 16, DeletePending 20, Directory 21.
    public const int StandardSize = 24;

    // winerror.h
    public const int ErrorInvalidFunction = 1, ErrorAccessDenied = 5, ErrorNoMoreFiles = 18, ErrorNotSupported = 50, ErrorInvalidParameter = 87,
        ErrorMoreData = 234, ErrorJournalDeleteInProgress = 1178, ErrorJournalNotActive = 1179, ErrorJournalEntryDeleted = 1181;

    // winioctl.h: CTL_CODE(FILE_DEVICE_FILE_SYSTEM, 61, METHOD_BUFFERED, FILE_ANY_ACCESS) and (…, 234, METHOD_NEITHER, …).
    public const uint FsctlQueryUsnJournal = 0x000900F4, FsctlReadUnprivilegedUsnJournal = 0x000903AB;

    public const uint DriveFixed = 3;
    public const uint IdlePriorityClass = 0x40, ProcessModeBackgroundBegin = 0x00100000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, void* buffer, uint size);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, void* fileId, uint access, uint share, IntPtr security, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern bool GetVolumeInformationW(string root, char* label, uint labelSize, out uint serial, out uint maxComponent, out uint flags, char* fileSystem, uint fileSystemSize);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern bool SetPriorityClass(IntPtr process, uint priority);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern IntPtr GetCurrentProcess();

    // WinBase.h: STD_OUTPUT_HANDLE = (DWORD)-11. The handle is not this code's to close.
    public const int StdOutputHandle = -11;

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern bool WriteFile(IntPtr file, byte* buffer, uint count, out uint written, IntPtr overlapped);

    // RestartManager.h. CCH_RM_SESSION_KEY = 32. RM_PROCESS_INFO is 668 bytes: RM_UNIQUE_PROCESS (pid 0,
    // start time 4) 0..12, strAppName[256] 12..524, strServiceShortName[64] 524..652, ApplicationType 652,
    // AppStatus 656, TSSessionId 660, bRestartable 664.
    public const int RmProcessInfoSize = 668, RmAppName = 12, RmAppNameChars = 256, RmServiceName = 524, RmServiceChars = 64;

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int RmStartSession(out uint session, int flags, char* key);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    public static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int RmRegisterResources(uint session, uint files, string[] names, uint processes, IntPtr uniqueProcesses, uint services, IntPtr serviceNames);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    public static extern int RmGetList(uint session, out uint needed, ref uint count, byte* info, out uint rebootReasons);

    /// <summary>Whether a drive letter is a fixed local drive (not removable, network, optical or a RAM disk).</summary>
    public static bool IsFixedDrive(char letter) => GetDriveTypeW($"{char.ToUpperInvariant(letter)}:\\") == DriveFixed;

    /// <summary>The volume's label, serial number and file system; empty values when Windows will not say.</summary>
    public static (string Label, uint Serial, string FileSystem) Volume(char letter)
    {
        char* label = stackalloc char[261];
        char* fs = stackalloc char[261];
        if (!GetVolumeInformationW($"{char.ToUpperInvariant(letter)}:\\", label, 261, out uint serial, out _, out _, fs, 261)) return ("", 0, "");
        return (new string(label), serial, new string(fs));
    }

    /// <summary>
    /// The full path of an open file, without the <c>\\?\</c> prefix. Null when Windows will not say.
    /// </summary>
    public static string? FinalPath(SafeFileHandle file)
    {
        uint size = 512;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            char[] buffer = new char[size];
            uint got;
            fixed (char* p = buffer) got = GetFinalPathNameByHandleW(file, p, size, 0);
            if (got == 0) return null;
            if (got < size) return StripPrefix(new string(buffer, 0, (int)got));
            size = got + 1; // too small: got is the size needed, with the terminating zero
        }
        return null;
    }

    public static string StripPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }
}
