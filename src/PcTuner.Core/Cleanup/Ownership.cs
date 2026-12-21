namespace PcTuner.Core.Cleanup;

/// <summary>A folder an uninstall entry names: its install location, its uninstaller's folder or its icon's folder.</summary>
public sealed record Anchor(string Folder, InstalledProgram Program);

/// <summary>Whose a folder is, by where uninstall entries point into it.</summary>
public enum FolderOwner
{
    /// <summary>No uninstall entry points at or into it.</summary>
    None,
    /// <summary>It is an installed program's folder, or inside one: never a leftover, nor anything in it.</summary>
    Program,
    /// <summary>It holds installed programs, each in a sub-folder named like it: its other sub-folders may be judged.</summary>
    Publisher,
}

/// <summary>
/// The rules the finder and the engine share for deciding that a folder belongs to something still installed or
/// still in use. The engine runs them again at the second press, so a folder the finder would not list now is
/// not removed.
/// </summary>
public static class Ownership
{
    /// <summary>The folders an uninstall entry names. A drive root names nothing in particular.</summary>
    public static IEnumerable<Anchor> AnchorsOf(InstalledProgram p, Func<string, (PathState, bool)>? probe = null)
    {
        if (CleanFolder(p.InstallLocation) is { } location) yield return new Anchor(location, p);
        if (CommandLine.ImageOf(p.UninstallString, null, probe) is { } uninstaller && Path.GetDirectoryName(uninstaller) is { Length: > 3 } u)
            yield return new Anchor(u, p);
        string icon = p.DisplayIcon.Split(',')[0].Trim().Trim('"');
        if (CommandLine.ImageOf(icon, null, probe) is { } image && Path.GetDirectoryName(image) is { Length: > 3 } i) yield return new Anchor(i, p);
    }

    /// <summary>
    /// Whose <paramref name="folder"/> is. It is a program's when it is at or under one of the program's
    /// folders, or when one lies under it (at any depth), unless it is a real publisher folder: one whose
    /// anchored sub-folders are each named like the program in them, the folder itself is not named like any of
    /// them, and no program has anchors in two of its sub-folders. Roblox (its entry points at
    /// <c>Roblox\Versions\version-…</c>) and Zoom (<c>Zoom\bin</c> and <c>Zoom\uninstall</c>) are programs' own
    /// folders; <c>Contoso\Studio</c> under <c>Contoso</c> makes Contoso a publisher folder.
    /// </summary>
    public static FolderOwner Judge(string folder, IEnumerable<Anchor> anchors, out InstalledProgram? program)
    {
        program = null;
        var under = new List<(string Child, InstalledProgram Program)>();
        foreach (var a in anchors)
        {
            if (PathGuard.SameOrUnder(folder, a.Folder))
            {
                program = a.Program;
                return FolderOwner.Program;
            }
            if (PathGuard.Under(a.Folder, folder))
                under.Add((a.Folder[(folder.TrimEnd('\\').Length + 1)..].Split('\\')[0], a.Program));
        }
        if (under.Count == 0) return FolderOwner.None;

        program = under[0].Program;
        string name = Path.GetFileName(folder.TrimEnd('\\'));
        foreach (var (child, p) in under)
        {
            if (p.DisplayName.Length == 0 || NameMatch.Same(name, p.DisplayName) || !NameMatch.Same(child, p.DisplayName) && !NameMatch.SharesWord(child, p.DisplayName))
            {
                program = p;
                return FolderOwner.Program;
            }
        }
        foreach (var group in under.GroupBy(u => u.Program))
        {
            if (group.Select(u => u.Child).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            {
                program = group.Key;
                return FolderOwner.Program;
            }
        }
        return FolderOwner.Publisher;
    }

    /// <summary>
    /// Whose a folder is by its name: a program's when named like any entry (shown or not) or sharing a
    /// distinctive word with a program's name or publisher; a publisher's when, at the top of an area, it is
    /// named like the publisher of a named entry.
    /// </summary>
    public static FolderOwner ByName(string folderName, bool top, IReadOnlyList<InstalledProgram> programs, out InstalledProgram? program)
    {
        program = programs.FirstOrDefault(p => NameMatch.Same(folderName, p.DisplayName) || (p.DisplayName.Length == 0 && NameMatch.Same(folderName, KeyName(p.Key))));
        if (program is not null) return FolderOwner.Program;
        if (top)
        {
            program = programs.FirstOrDefault(p => p.DisplayName.Length > 0 && p.Publisher.Length > 0 && NameMatch.Same(folderName, p.Publisher));
            if (program is not null) return FolderOwner.Publisher;
        }
        program = programs.FirstOrDefault(p => NameMatch.Ties(folderName, p));
        return program is null ? FolderOwner.None : FolderOwner.Program;
    }

    /// <summary>
    /// Why <paramref name="folder"/> must not be removed as a leftover, in a sentence, or null. Checks what the
    /// finder checks, in its order: the folder itself (a program's folder is it, inside it or under it; anything
    /// existing points into it; a program's name or publisher ties it), then each folder above it up to the top
    /// of its area (a program's folder; unless that is a publisher folder, something in use in it or a program's
    /// name). <paramref name="isRoot"/> says where an area starts (Program Files, AppData\Roaming...).
    /// </summary>
    public static string? Problem(string folder, IReadOnlyList<InstalledProgram> programs, IReadOnlyList<Anchor> anchors,
        IReadOnlyList<(string Path, string What)> references, Func<string, bool> isRoot)
    {
        string full = folder.TrimEnd('\\');
        switch (Judge(full, anchors, out var owner))
        {
            case FolderOwner.Program:
                return $"The installed program \"{Label(owner!)}\" now names this folder or one inside it, so it is not removed.";
            case FolderOwner.Publisher:
                return $"This folder holds installed programs (\"{Label(owner!)}\"), so it is not removed.";
        }
        var users = UsersOf(full, references);
        if (users.Count > 0) return $"Still used or started by {string.Join("; ", users)}. Remove those first.";
        string? up = Path.GetDirectoryName(full);
        if (ByName(Path.GetFileName(full), up is null || isRoot(up), programs, out var named) != FolderOwner.None)
            return $"Its name ties it to the installed program \"{Label(named!)}\", so it is not removed.";

        for (string? parent = up; parent is { Length: > 3 } && !isRoot(parent); parent = Path.GetDirectoryName(parent))
        {
            switch (Judge(parent, anchors, out owner))
            {
                case FolderOwner.Program:
                    return $"It is inside {parent}, the folder of the installed program \"{Label(owner!)}\", so it is not removed.";
                case FolderOwner.Publisher:
                    continue; // its sub-folders are separate programs: this one is judged on its own
            }
            var inUse = UsersOf(parent, references);
            if (inUse.Count > 0) return $"It is inside {parent}, which is still used or started by {string.Join("; ", inUse)}.";
            string? above = Path.GetDirectoryName(parent);
            if (ByName(Path.GetFileName(parent), above is null || isRoot(above), programs, out named) == FolderOwner.Program)
                return $"It is inside {parent}, which is named like the installed program \"{Label(named!)}\", so it is not removed.";
        }
        return null;
    }

    /// <summary>A test for where an area starts: any known folder (Program Files, ProgramData, AppData\Local...).</summary>
    public static Func<string, bool> RootsOf(IKnownFolders known)
    {
        var roots = Enum.GetValues<KnownFolder>().Select(known.Get).OfType<string>().Concat(known.ProfileFolders()).ToList();
        return path => roots.Any(r => PathGuard.Same(r, path));
    }

    private static string Label(InstalledProgram p) => p.DisplayName.Length > 0 ? p.DisplayName : p.Key;

    /// <summary>The last part of an uninstall key, for entries without a name.</summary>
    public static string KeyName(string key) => key.Replace(" (32-bit view)", "", StringComparison.Ordinal).TrimEnd('\\').Split('\\')[^1];

    /// <summary>
    /// Files that exist and that something points at: service, driver, task, start-up and shortcut targets,
    /// and running programs' files. A folder holding one is in use.
    /// </summary>
    public static List<(string Path, string What)> References(IFileFacts files, IEnumerable<ServiceEntry> services, IEnumerable<TaskEntry> tasks,
        IEnumerable<StartupEntry> startup, IEnumerable<ShortcutEntry> shortcuts, IEnumerable<RunningProcess> processes)
    {
        var found = new List<(string, string)>();
        var probe = CommandLine.ProbeWith(files);
        string? Image(string? command) => CommandLine.ImageOf(command, null, probe);
        void Refer(string? path, string what)
        {
            if (path is not null && files.Probe(path, out _) == PathState.Exists) found.Add((path, what));
        }
        foreach (var s in services) Refer(Image(s.CommandLine), s.IsDriver ? $"the driver \"{s.DisplayName}\"" : $"the service \"{s.DisplayName}\"");
        foreach (var t in tasks)
        foreach (string c in t.Commands)
            Refer(Image(c), $"the scheduled task {t.Path}");
        foreach (var e in startup) Refer(e.IsRunValue ? Image(e.Data) : string.IsNullOrWhiteSpace(e.Target) ? null : e.Target, $"the start-up entry \"{e.Name}\"");
        foreach (var s in shortcuts) Refer(string.IsNullOrWhiteSpace(s.Target) ? null : s.Target, $"the shortcut \"{Path.GetFileNameWithoutExtension(s.LinkPath)}\"");
        foreach (var p in processes) Refer(p.ImagePath, $"the running program {p.Name}");
        return found;
    }

    /// <summary>What points into <paramref name="folder"/>, at most three, in words.</summary>
    public static List<string> UsersOf(string folder, IEnumerable<(string Path, string What)> references) =>
        [.. references.Where(x => PathGuard.SameOrUnder(x.Path, folder)).Select(x => x.What).Distinct().Take(3)];

    /// <summary>A folder named in an uninstall entry, made comparable; null for a drive root or anything not on a drive letter.</summary>
    public static string? CleanFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string p = path.Trim().Trim('"');
        if (p.Length < 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\') return null;
        return p.Length > 3 ? p.TrimEnd('\\') : null;
    }
}
