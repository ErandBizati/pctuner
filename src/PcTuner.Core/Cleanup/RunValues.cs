using Microsoft.Win32;

namespace PcTuner.Core.Cleanup;

/// <summary>The only two registry keys PcTuner removes values from: the current user's Run and RunOnce.</summary>
public enum RunKey
{
    Run,
    RunOnce,
}

/// <summary>One start-up value: its name, its data exactly as stored, and whether it holds %VARIABLES% (REG_EXPAND_SZ).</summary>
public sealed record RunValue(RunKey Key, string Name, string Data, bool Expandable);

/// <summary>A registry read or write that failed, with Windows' reason.</summary>
public sealed class RunValueException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads, removes and puts back values under HKCU\...\Run and RunOnce, and nowhere else: the key is chosen by
/// <see cref="RunKey"/>, never by text from a file. Every method works or throws <see cref="RunValueException"/>.
/// </summary>
public interface IRunValues
{
    /// <summary>Where a key is, for messages: <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.</summary>
    string Location(RunKey key);
    /// <summary>The value, or null when it is not there (or is not text).</summary>
    RunValue? Read(RunKey key, string name);
    void Delete(RunKey key, string name);
    /// <summary>Writes a text value; the key must already exist.</summary>
    void Write(RunValue value);
}

/// <summary>
/// The real HKCU Run keys. <paramref name="parent"/> exists for tests, which aim it at
/// <c>Software\PcTunerTest</c>; the dashboard uses the default.
/// </summary>
public sealed class WindowsRunValues(string parent = @"Software\Microsoft\Windows\CurrentVersion") : IRunValues
{
    public string Location(RunKey key) => $@"HKCU\{parent}\{key}";

    public RunValue? Read(RunKey key, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var opened = root.OpenSubKey($@"{parent}\{key}", writable: false);
            if (opened?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string data) return null;
            var kind = opened.GetValueKind(name);
            return kind is RegistryValueKind.String or RegistryValueKind.ExpandString ? new RunValue(key, name, data, kind == RegistryValueKind.ExpandString) : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            throw new RunValueException($"{Location(key)}\\{name} could not be read: {e.Message}", e);
        }
    }

    public void Delete(RunKey key, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var opened = root.OpenSubKey($@"{parent}\{key}", writable: true);
            opened?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            throw new RunValueException($"{Location(key)}\\{name} could not be removed: {e.Message}", e);
        }
    }

    public void Write(RunValue value)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var opened = root.OpenSubKey($@"{parent}\{value.Key}", writable: true)
                ?? throw new RunValueException($"{Location(value.Key)} does not exist.");
            opened.SetValue(value.Name, value.Data, value.Expandable ? RegistryValueKind.ExpandString : RegistryValueKind.String);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            throw new RunValueException($"{Location(value.Key)}\\{value.Name} could not be written: {e.Message}", e);
        }
    }
}

/// <summary>Run values in memory, for tests.</summary>
public sealed class PretendRunValues : IRunValues
{
    public Dictionary<(RunKey, string), RunValue> Values { get; } = [];
    public bool FailWrites { get; set; }

    public string Location(RunKey key) => $@"HKCU\Software\Microsoft\Windows\CurrentVersion\{key}";

    public RunValue? Read(RunKey key, string name) =>
        Values.FirstOrDefault(kv => kv.Key.Item1 == key && kv.Key.Item2.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    public void Delete(RunKey key, string name)
    {
        if (FailWrites) throw new RunValueException("pretend refusal");
        foreach (var k in Values.Keys.Where(k => k.Item1 == key && k.Item2.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList()) Values.Remove(k);
    }

    public void Write(RunValue value)
    {
        if (FailWrites) throw new RunValueException("pretend refusal");
        Values[(value.Key, value.Name)] = value;
    }
}
