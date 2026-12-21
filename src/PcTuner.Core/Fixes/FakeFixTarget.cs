namespace PcTuner.Core.Fixes;

/// <summary>
/// A PC held in memory, for tests and for showing the fixes screen with demo data. It records every call,
/// and can be told to refuse a write, to accept one without it taking effect, to stop dead in the middle
/// (a crash), or to have a value changed "behind our back" between two reads.
/// </summary>
public sealed class FakeFixTarget : IFixTarget
{
    private readonly Dictionary<string, SettingValue> _user = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SettingValue> _machine = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _userKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(int AtRead, Action Change)> _scheduled = [];

    public bool IsElevated { get; set; }
    public Guid ActiveScheme { get; set; } = PowerSchemes.Balanced;
    public HashSet<Guid> Schemes { get; } = [PowerSchemes.PowerSaver, PowerSchemes.Balanced, PowerSchemes.HighPerformance];

    /// <summary>Every call in order, e.g. <c>read HKCU\Key\Name</c>, <c>write HKCU\Key\Name = 1</c>, <c>set plan Balanced</c>.</summary>
    public List<string> Calls { get; } = [];
    public int Reads { get; private set; }
    /// <summary>Write attempts of any kind (set, delete, switch plan), including refused ones.</summary>
    public int Writes { get; private set; }

    /// <summary>The write attempts with these numbers (counting from 1) are refused and change nothing.</summary>
    public HashSet<int> FailWrites { get; } = [];
    /// <summary>The write attempt with this number takes effect and then reports failure, as a timeout might.</summary>
    public int LandThenFailWriteNumber { get; set; }
    /// <summary>The write attempt with this number throws something the engine does not catch: the process dying mid-fix.</summary>
    public int CrashOnWriteNumber { get; set; }
    /// <summary>Writes report success but nothing changes, as when another program puts the value straight back.</summary>
    public bool IgnoreWrites { get; set; }
    /// <summary>Every read is refused.</summary>
    public bool FailReads { get; set; }

    public void SetUser(string key, string name, SettingValue value)
    {
        _userKeys.Add(Trim(key));
        if (value.Kind == SettingKind.Missing) _user.Remove(Path(key, name));
        else _user[Path(key, name)] = value;
    }

    /// <summary>A key that exists with nothing in it, for "the value did not exist before".</summary>
    public void AddUserKey(string key) => _userKeys.Add(Trim(key));

    public void SetMachine(string key, string name, SettingValue value) => _machine[Path(key, name)] = value;

    public SettingValue User(string key, string name) => _user.GetValueOrDefault(Path(key, name), SettingValue.Missing);

    /// <summary>Changes something just before the read that is <paramref name="readsFromNow"/> reads away (1 = the very next one).</summary>
    public void BeforeRead(int readsFromNow, Action change) => _scheduled.Add((Reads + readsFromNow, change));

    /// <summary>The whole state as text, so a test can assert that undo returned it exactly.</summary>
    public string Snapshot() => string.Join("\n",
        _user.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}={p.Value.Kind}:{p.Value.Data}")
            .Append($"plan={ActiveScheme:D}"));

    public SettingValue ReadUserValue(string key, string name)
    {
        OnRead($@"read HKCU\{Path(key, name)}");
        return User(key, name);
    }

    public SettingValue ReadMachineValue(string key, string name)
    {
        OnRead($@"read HKLM\{Path(key, name)}");
        return _machine.GetValueOrDefault(Path(key, name), SettingValue.Missing);
    }

    public void WriteUserValue(string key, string name, SettingValue value)
    {
        FixTargetRules.CheckWritable(key);
        OnWrite($@"write HKCU\{Path(key, name)} = {value.Display()}", () =>
        {
            if (!_userKeys.Contains(Trim(key))) throw new FixTargetException($@"HKCU\{Trim(key)} does not exist on this PC.");
            if (value.Kind is not (SettingKind.Dword or SettingKind.Text))
                throw new FixTargetException($"A value of kind {value.Kind} cannot be written to the registry.");
            _user[Path(key, name)] = value;
        });
    }

    public void DeleteUserValue(string key, string name)
    {
        FixTargetRules.CheckWritable(key);
        OnWrite($@"delete HKCU\{Path(key, name)}", () => _user.Remove(Path(key, name)));
    }

    public Guid GetActivePowerScheme()
    {
        OnRead("read plan");
        return ActiveScheme;
    }

    public bool PowerSchemeExists(Guid scheme)
    {
        Calls.Add($"has plan {PowerSchemes.Name(scheme)}");
        if (FailReads) throw new FixTargetException("The fake PC refuses every read.");
        return Schemes.Contains(scheme);
    }

    public void SetActivePowerScheme(Guid scheme) => OnWrite($"set plan {PowerSchemes.Name(scheme)}", () =>
    {
        if (!Schemes.Contains(scheme)) throw new FixTargetException($"This PC has no plan {PowerSchemes.Name(scheme)}.");
        ActiveScheme = scheme;
    });

    private void OnRead(string call)
    {
        Reads++;
        foreach (var due in _scheduled.Where(s => s.AtRead == Reads).ToList())
        {
            _scheduled.Remove(due);
            due.Change();
        }
        Calls.Add(call);
        if (FailReads) throw new FixTargetException("The fake PC refuses every read.");
    }

    private void OnWrite(string call, Action apply)
    {
        Writes++;
        Calls.Add(call);
        if (Writes == CrashOnWriteNumber) throw new InvalidOperationException("simulated crash in the middle of a fix");
        if (FailWrites.Contains(Writes)) throw new FixTargetException("The fake PC refused this write.");
        if (!IgnoreWrites) apply();
        if (Writes == LandThenFailWriteNumber) throw new FixTargetException("The fake PC reported a failure after writing.");
    }

    private static string Trim(string key) => key.Trim('\\');
    private static string Path(string key, string name) => $@"{Trim(key)}\{name}";
}
