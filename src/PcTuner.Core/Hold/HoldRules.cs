namespace PcTuner.Core.Hold;

/// <summary>
/// What may never be put on hold, and why. A hold stops every thread of a program; stopping the wrong one
/// can freeze the desktop, cut the sound, or look to an anti-cheat system like tampering. The lists here
/// are deliberately broad: refusing something harmless costs a little, holding something vital costs a lot.
/// </summary>
public static class HoldRules
{
    public const int MaxNameLength = 80;

    // Windows itself, the desktop, and what every other program leans on.
    private static readonly HashSet<string> System = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Idle", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe",
        "svchost.exe", "dwm.exe", "explorer.exe", "fontdrvhost.exe", "sihost.exe", "ctfmon.exe", "taskhostw.exe", "RuntimeBroker.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchIndexer.exe", "TextInputHost.exe",
        "ApplicationFrameHost.exe", "conhost.exe", "audiodg.exe", "spoolsv.exe", "dllhost.exe", "WmiPrvSE.exe", "WUDFHost.exe",
        "LogonUI.exe", "consent.exe", "Taskmgr.exe", "SystemSettings.exe", "SecurityHealthService.exe", "SecurityHealthSystray.exe",
        "MsMpEng.exe", "NisSrv.exe", "MpDefenderCoreService.exe", "smartscreen.exe", "WindowsTerminal.exe", "OpenConsole.exe",
        "msedgewebview2.exe", "ShellHost.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "OneDrive.exe", "Widgets.exe", "WidgetService.exe",
        "Narrator.exe", "Magnify.exe", "osk.exe",
        "MemCompression", "vmmem", "vmmemWSL", "LockApp.exe", "UserOOBEBroker.exe", "CompPkgSrv.exe", "backgroundTaskHost.exe",
    };

    // Anti-cheat and the launchers that carry it. Stopping these while a game runs can get the player
    // removed from it, so they are refused whether or not a game is running.
    private static readonly string[] AntiCheat =
    [
        "vgc", "vgtray", "vgk", "EasyAntiCheat", "BEService", "BEDaisy", "BattlEye", "FACEIT", "faceit", "ESEA", "PnkBstr", "GameGuard",
        "xigncode", "nProtect", "mhyprot", "ACE-", "EAAntiCheat", "RiotClient", "Riot", "anticheat", "AntiCheat", "steam.exe", "steamservice", "start_protected_game",
    ];

    /// <summary>True when the text is a bare file name that could be a program's: no path, no wildcards, not too long.</summary>
    public static bool IsProgramName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && name == name.Trim() && name is not "." and not ".."
        && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0 && !name.Any(char.IsControl);

    /// <summary>Why this program may not be held, in a sentence, or null when it may.</summary>
    public static string? Refusal(string program, string primaryProgram = "")
    {
        if (!IsProgramName(program)) return "That is not a program name.";
        if (program.StartsWith("PcTuner", StringComparison.OrdinalIgnoreCase)) return "PcTuner cannot hold itself.";
        if (System.Contains(program)) return $"{program} is part of Windows or the desktop. Holding it could freeze the PC, so it is never held.";
        if (AntiCheat.Any(a => program.Contains(a, StringComparison.OrdinalIgnoreCase)))
            return $"{program} looks like anti-cheat or a game service. Stopping it can get you removed from a game, so it is never held.";
        if (primaryProgram.Length > 0 && string.Equals(program, primaryProgram, StringComparison.OrdinalIgnoreCase))
            return $"{program} is the app the PC is busy with. Games and their anti-cheat can treat a stop as tampering, so the app in use is never held.";
        return null;
    }
}
