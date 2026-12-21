using System.Globalization;
using System.Text.Json.Serialization;

namespace PcTuner.Core.Fixes;

/// <summary>
/// The only door between the fix engine and the PC. It offers exactly what the catalog needs and nothing
/// general-purpose: one value at a time under the signed-in user's registry hive, a read of the machine
/// hive, and the active power plan. There is deliberately no way to write the machine hive, run a command,
/// touch a file, a service or a driver: this build has no elevated path, so anything that needs one is
/// advice the user carries out by hand.
///
/// Every method either works or throws <see cref="FixTargetException"/>; the engine turns that into a
/// plain-language result. Anything else thrown is a bug, not a refusal.
/// </summary>
public interface IFixTarget
{
    /// <summary>True when this process holds administrator rights. Only used to warn: nothing here needs them.</summary>
    bool IsElevated { get; }

    /// <summary>A value under HKEY_CURRENT_USER. <see cref="SettingValue.Missing"/> when the key or the value is not there.</summary>
    SettingValue ReadUserValue(string key, string name);

    /// <summary>
    /// Sets a value under HKEY_CURRENT_USER. The key must already exist: a key is never created, because
    /// undo could only delete the value and would leave the key behind.
    /// </summary>
    void WriteUserValue(string key, string name, SettingValue value);

    /// <summary>Removes a value under HKEY_CURRENT_USER; not an error when it is already gone.</summary>
    void DeleteUserValue(string key, string name);

    /// <summary>A value under HKEY_LOCAL_MACHINE, read only, to show the current state beside advice.</summary>
    SettingValue ReadMachineValue(string key, string name);

    Guid GetActivePowerScheme();

    /// <summary>Whether this PC has the plan at all: Modern Standby PCs often ship with Balanced alone.</summary>
    bool PowerSchemeExists(Guid scheme);

    void SetActivePowerScheme(Guid scheme);
}

/// <summary>A read or write the PC refused, with Windows' own reason where there is one.</summary>
public sealed class FixTargetException(string message, Exception? inner = null) : Exception(message, inner);

public enum SettingKind
{
    /// <summary>The value does not exist. Recorded explicitly so that undo deletes it again instead of writing a guess.</summary>
    Missing,
    Dword,
    Text,
    PowerScheme,
    /// <summary>A registry type the engine does not write (binary, multi-string...). It can be shown but not put back, so a fix never overwrites one.</summary>
    Other,
}

/// <summary>
/// One setting's value as plain typed data: a kind and its text form. Kept this simple on purpose, because
/// it is stored in the journal and compared again after a restart; an <c>object</c> would come back from
/// JSON as something that equals nothing.
/// </summary>
public sealed record SettingValue(SettingKind Kind, string? Data)
{
    public static readonly SettingValue Missing = new(SettingKind.Missing, null);

    public static SettingValue Dword(uint value) => new(SettingKind.Dword, value.ToString(CultureInfo.InvariantCulture));
    public static SettingValue Text(string value) => new(SettingKind.Text, value);
    public static SettingValue Scheme(Guid scheme) => new(SettingKind.PowerScheme, scheme.ToString("D"));
    public static SettingValue Other(string description) => new(SettingKind.Other, description);

    [JsonIgnore]
    public uint? AsDword => Kind == SettingKind.Dword && uint.TryParse(Data, NumberStyles.None, CultureInfo.InvariantCulture, out uint v) ? v : null;
    [JsonIgnore]
    public Guid? AsScheme => Kind == SettingKind.PowerScheme && Guid.TryParse(Data, out var g) ? g : null;

    /// <summary>How the value reads in a preview line: <c>0</c>, <c>"text"</c>, <c>(not set)</c>, <c>Balanced</c>.</summary>
    public string Display() => Kind switch
    {
        SettingKind.Missing => "(not set)",
        SettingKind.Dword => Data ?? "?",
        SettingKind.Text => $"\"{Data}\"",
        SettingKind.PowerScheme => AsScheme is { } g ? PowerSchemes.Name(g) : Data ?? "?",
        _ => $"({Data})",
    };
}

/// <summary>
/// The power plans every Windows edition defines. Identifiers from Microsoft's "Power Policy Settings"
/// reference (GUID_MAX_POWER_SAVINGS, GUID_TYPICAL_POWER_SAVINGS, GUID_MIN_POWER_SAVINGS):
/// https://learn.microsoft.com/windows/win32/power/power-policy-settings
/// The research notes list these only from recall, which is why the source is given here. The Ultimate
/// identifier is the one the notes quote from the usual <c>powercfg -duplicatescheme</c> guides; it is only
/// used to put a name on screen.
/// </summary>
public static class PowerSchemes
{
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    public static string Name(Guid scheme) =>
        scheme == PowerSaver ? "Power saver"
        : scheme == Balanced ? "Balanced"
        : scheme == HighPerformance ? "High performance"
        : scheme == Ultimate ? "Ultimate Performance"
        : $"a custom plan ({scheme:D})";
}

/// <summary>Rules both targets enforce, so a test on the fake proves what the real one will refuse.</summary>
public static class FixTargetRules
{
    /// <summary>
    /// Refuses the per-user policy keys. Windows treats anything there as set by an organisation, shows
    /// "managed by your organization", and a policy refresh can rewrite it (research note
    /// safe_changes_and_shipping.md, section 1), so no fix may ever write there.
    /// </summary>
    public static void CheckWritable(string key)
    {
        string k = key.Trim('\\');
        if (k.Length == 0) throw new FixTargetException("No registry key was given.");
        if (k.StartsWith(@"Software\Policies", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith(@"Software\Microsoft\Windows\CurrentVersion\Policies", StringComparison.OrdinalIgnoreCase))
            throw new FixTargetException($@"HKCU\{k} is a policy key; PcTuner never writes policy keys.");
    }
}
