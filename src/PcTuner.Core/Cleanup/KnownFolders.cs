using System.Runtime.InteropServices;

namespace PcTuner.Core.Cleanup;

/// <summary>The Windows folders the guard and the leftover finder need to know about.</summary>
public enum KnownFolder
{
    Windows,
    ProgramFiles,
    ProgramFilesX86,
    ProgramFilesCommon,
    ProgramData,
    /// <summary>The folder that holds every account's profile, normally <c>C:\Users</c>.</summary>
    UserProfiles,
    Public,
    Profile,
    RoamingAppData,
    LocalAppData,
    LocalAppDataLow,
    /// <summary><c>AppData\Local\Programs</c>: where per-user installs put their program.</summary>
    UserProgramFiles,
    Desktop,
    Documents,
    Downloads,
    Pictures,
    Music,
    Videos,
    OneDrive,
    SavedGames,
    StartMenu,
    Programs,
    Startup,
    CommonStartMenu,
    CommonPrograms,
    CommonStartup,
    PublicDesktop,
}

/// <summary>
/// Where the known folders are on this PC, for this account. Behind an interface so the guard's tests run
/// on made-up folders (a redirected Documents, a OneDrive on another drive) without touching the real ones.
/// </summary>
public interface IKnownFolders
{
    /// <summary>The folder's full path, or null when this PC has none (no OneDrive, for example).</summary>
    string? Get(KnownFolder folder);

    /// <summary>Every folder directly inside <see cref="KnownFolder.UserProfiles"/>: each account, Public, Default.</summary>
    IReadOnlyList<string> ProfileFolders();
}

/// <summary>The real folders, asked of Windows with SHGetKnownFolderPath, so a redirected folder is found where it really is.</summary>
public sealed class WindowsKnownFolders : IKnownFolders
{
    // FOLDERID_* values from KnownFolders.h (Windows SDK 10.0.22621), each compared with the header and
    // checked on the development PC against the folder it names.
    private static readonly Dictionary<KnownFolder, Guid> Ids = new()
    {
        [KnownFolder.Windows] = new("F38BF404-1D43-42F2-9305-67DE0B28FC23"),
        [KnownFolder.ProgramFiles] = new("905E63B6-C1BF-494E-B29C-65B732D3D21A"),
        [KnownFolder.ProgramFilesX86] = new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"),
        [KnownFolder.ProgramFilesCommon] = new("F7F1ED05-9F6D-47A2-AAAE-29D317C6F066"),
        [KnownFolder.ProgramData] = new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97"),
        [KnownFolder.UserProfiles] = new("0762D272-C50A-4BB0-A382-697DCD729B80"),
        [KnownFolder.Public] = new("DFDF76A2-C82A-4D63-906A-5644AC457385"),
        [KnownFolder.Profile] = new("5E6C858F-0E22-4760-9AFE-EA3317B67173"),
        [KnownFolder.RoamingAppData] = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"),
        [KnownFolder.LocalAppData] = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"),
        [KnownFolder.LocalAppDataLow] = new("A520A1A4-1780-4FF6-BD18-167343C5AF16"),
        [KnownFolder.UserProgramFiles] = new("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB"),
        [KnownFolder.Desktop] = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        [KnownFolder.Documents] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        [KnownFolder.Downloads] = new("374DE290-123F-4565-9164-39C4925E467B"),
        [KnownFolder.Pictures] = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        [KnownFolder.Music] = new("4BD8D571-6D19-48D3-BE97-422220080E43"),
        [KnownFolder.Videos] = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),
        [KnownFolder.OneDrive] = new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"),
        [KnownFolder.SavedGames] = new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4"),
        [KnownFolder.StartMenu] = new("625B53C3-AB48-4EC1-BA1F-A1EF4146FC19"),
        [KnownFolder.Programs] = new("A77F5D77-2E2B-44C3-A6A2-ABA601054A51"),
        [KnownFolder.Startup] = new("B97D20BB-F46A-4C97-BA10-5E3608430854"),
        [KnownFolder.CommonStartMenu] = new("A4115719-D62E-491D-AA7C-E74B8BE3B067"),
        [KnownFolder.CommonPrograms] = new("0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8"),
        [KnownFolder.CommonStartup] = new("82A5EA35-D9CD-47C5-9629-E15D2F714E6E"),
        [KnownFolder.PublicDesktop] = new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25"),
    };

    private readonly Dictionary<KnownFolder, string?> _cache = [];
    private readonly object _gate = new();

    public string? Get(KnownFolder folder)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(folder, out var known)) return known;
            string? path = null;
            if (Ids.TryGetValue(folder, out Guid id))
            {
                // KF_FLAG_DONT_VERIFY: report where the folder is meant to be without creating it.
                const uint DontVerify = 0x4000;
                if (SHGetKnownFolderPath(id, DontVerify, IntPtr.Zero, out IntPtr text) == 0)
                {
                    try
                    {
                        path = Marshal.PtrToStringUni(text);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(text);
                    }
                }
                else if (text != IntPtr.Zero) Marshal.FreeCoTaskMem(text);
            }
            _cache[folder] = string.IsNullOrWhiteSpace(path) ? null : path;
            return _cache[folder];
        }
    }

    public IReadOnlyList<string> ProfileFolders()
    {
        if (Get(KnownFolder.UserProfiles) is not { } users) return [];
        try
        {
            return Directory.GetDirectories(users);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // https://learn.microsoft.com/windows/win32/api/shlobj_core/nf-shlobj_core-shgetknownfolderpath
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>Made-up folders for tests.</summary>
public sealed class PretendKnownFolders : IKnownFolders
{
    public Dictionary<KnownFolder, string> Folders { get; } = [];
    public List<string> Profiles { get; } = [];

    public string? Get(KnownFolder folder) => Folders.TryGetValue(folder, out var path) ? path : null;
    public IReadOnlyList<string> ProfileFolders() => Profiles;

    /// <summary>The usual layout of a PC with one account, <c>C:\Users\pat</c>.</summary>
    public static PretendKnownFolders Typical(string user = "pat")
    {
        string profile = $@"C:\Users\{user}";
        var f = new PretendKnownFolders();
        f.Folders[KnownFolder.Windows] = @"C:\Windows";
        f.Folders[KnownFolder.ProgramFiles] = @"C:\Program Files";
        f.Folders[KnownFolder.ProgramFilesX86] = @"C:\Program Files (x86)";
        f.Folders[KnownFolder.ProgramFilesCommon] = @"C:\Program Files\Common Files";
        f.Folders[KnownFolder.ProgramData] = @"C:\ProgramData";
        f.Folders[KnownFolder.UserProfiles] = @"C:\Users";
        f.Folders[KnownFolder.Public] = @"C:\Users\Public";
        f.Folders[KnownFolder.Profile] = profile;
        f.Folders[KnownFolder.RoamingAppData] = profile + @"\AppData\Roaming";
        f.Folders[KnownFolder.LocalAppData] = profile + @"\AppData\Local";
        f.Folders[KnownFolder.LocalAppDataLow] = profile + @"\AppData\LocalLow";
        f.Folders[KnownFolder.UserProgramFiles] = profile + @"\AppData\Local\Programs";
        f.Folders[KnownFolder.Desktop] = profile + @"\Desktop";
        f.Folders[KnownFolder.Documents] = profile + @"\Documents";
        f.Folders[KnownFolder.Downloads] = profile + @"\Downloads";
        f.Folders[KnownFolder.Pictures] = profile + @"\Pictures";
        f.Folders[KnownFolder.Music] = profile + @"\Music";
        f.Folders[KnownFolder.Videos] = profile + @"\Videos";
        f.Folders[KnownFolder.OneDrive] = profile + @"\OneDrive";
        f.Folders[KnownFolder.SavedGames] = profile + @"\Saved Games";
        f.Folders[KnownFolder.StartMenu] = profile + @"\AppData\Roaming\Microsoft\Windows\Start Menu";
        f.Folders[KnownFolder.Programs] = profile + @"\AppData\Roaming\Microsoft\Windows\Start Menu\Programs";
        f.Folders[KnownFolder.Startup] = profile + @"\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup";
        f.Folders[KnownFolder.CommonStartMenu] = @"C:\ProgramData\Microsoft\Windows\Start Menu";
        f.Folders[KnownFolder.CommonPrograms] = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs";
        f.Folders[KnownFolder.CommonStartup] = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup";
        f.Folders[KnownFolder.PublicDesktop] = @"C:\Users\Public\Desktop";
        f.Profiles.AddRange([profile, @"C:\Users\Public", @"C:\Users\Default"]);
        return f;
    }
}
