using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace PcTuner.Core.Fixes;

/// <summary>
/// The real PC. Runs unelevated in the user's session, so HKEY_CURRENT_USER is the signed-in user's own
/// hive. Reads have been run on the development PC; the three write methods have not been run anywhere
/// (see the fix tests, which only ever use <see cref="FakeFixTarget"/>), and the engine reads every write
/// back before it believes it.
/// </summary>
public sealed class WindowsFixTarget : IFixTarget
{
    public bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public SettingValue ReadUserValue(string key, string name) => Read(RegistryHive.CurrentUser, "HKCU", key, name);

    public SettingValue ReadMachineValue(string key, string name) => Read(RegistryHive.LocalMachine, "HKLM", key, name);

    public void WriteUserValue(string key, string name, SettingValue value)
    {
        FixTargetRules.CheckWritable(key);
        Guarded($@"HKCU\{key}\{name} could not be written", () =>
        {
            // OpenSubKey, never CreateSubKey: a missing key means the feature is not on this PC.
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64); // the view Read uses
            using var opened = root.OpenSubKey(key, writable: true)
                ?? throw new FixTargetException($@"HKCU\{key} does not exist on this PC.");
            switch (value.Kind)
            {
                case SettingKind.Dword when value.AsDword is { } number:
                    opened.SetValue(name, unchecked((int)number), RegistryValueKind.DWord);
                    break;
                case SettingKind.Text when value.Data is { } text:
                    opened.SetValue(name, text, RegistryValueKind.String);
                    break;
                default:
                    throw new FixTargetException($"A value of kind {value.Kind} cannot be written to the registry.");
            }
        });
    }

    public void DeleteUserValue(string key, string name)
    {
        FixTargetRules.CheckWritable(key);
        Guarded($@"HKCU\{key}\{name} could not be removed", () =>
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var opened = root.OpenSubKey(key, writable: true);
            opened?.DeleteValue(name, throwOnMissingValue: false);
        });
    }

    public Guid GetActivePowerScheme()
    {
        uint error = PowerGetActiveScheme(IntPtr.Zero, out IntPtr pointer);
        if (error != 0) throw new FixTargetException($"Windows would not say which power plan is active (error {error}).");
        try
        {
            return Marshal.PtrToStructure<Guid>(pointer);
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    public bool PowerSchemeExists(Guid scheme)
    {
        const uint AccessScheme = 16, NoMoreItems = 259;
        byte[] buffer = new byte[16];
        for (uint index = 0; index < 256; index++)
        {
            uint size = (uint)buffer.Length;
            uint error = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
            if (error == NoMoreItems) return false;
            if (error != 0) throw new FixTargetException($"Windows would not list the power plans (error {error}).");
            if (new Guid(buffer) == scheme) return true;
        }
        return false;
    }

    public void SetActivePowerScheme(Guid scheme)
    {
        // The same call Control Panel's Power Options makes. Whether every standard account may make it is
        // not settled by the research; a refusal comes back as an error code and nothing has changed.
        uint error = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (error != 0)
            throw new FixTargetException($"Windows refused to switch the power plan to {PowerSchemes.Name(scheme)} (error {error}).");
    }

    private static SettingValue Read(RegistryHive hive, string hiveName, string key, string name)
    {
        SettingValue result = SettingValue.Missing;
        Guarded($@"{hiveName}\{key}\{name} could not be read", () =>
        {
            // The 64-bit view, so the answer is the same whichever way the dashboard was built.
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var opened = root.OpenSubKey(key, writable: false);
            object? raw = opened?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (opened is null || raw is null) return;

            RegistryValueKind kind = opened.GetValueKind(name);
            result = kind switch
            {
                RegistryValueKind.DWord when raw is int number => SettingValue.Dword(unchecked((uint)number)),
                RegistryValueKind.String when raw is string text => SettingValue.Text(text),
                _ => SettingValue.Other(kind.ToString()),
            };
        });
        return result;
    }

    /// <summary>Everything the registry can throw becomes the one exception the engine expects.</summary>
    private static void Guarded(string what, Action action)
    {
        try
        {
            action();
        }
        catch (FixTargetException)
        {
            throw;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException
                                      or ObjectDisposedException or ArgumentException)
        {
            throw new FixTargetException($"{what}: {e.Message}", e);
        }
    }

    // https://learn.microsoft.com/windows/win32/api/powersetting/nf-powersetting-powergetactivescheme
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr scheme);

    // https://learn.microsoft.com/windows/win32/api/powersetting/nf-powersetting-powersetactivescheme
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr rootKey, ref Guid scheme);

    // https://learn.microsoft.com/windows/win32/api/powrprof/nf-powrprof-powerenumerate
    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootKey, IntPtr scheme, IntPtr subGroup, uint accessFlags, uint index, byte[] buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
