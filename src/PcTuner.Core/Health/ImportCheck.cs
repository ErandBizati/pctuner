using System.Text;

namespace PcTuner.Core.Health;

/// <summary>
/// Works out why a program cannot start by reading its files: which libraries it needs, which copy of each
/// Windows would pick, and whether that copy has the functions being asked for. Nothing is run or loaded.
/// It catches the case where an old copy of a shared library earlier in the PATH is used instead of the one
/// the program came with, which Windows reports only as a number.
/// </summary>
public sealed class ImportCheck
{
    private readonly Func<string, bool> _exists;
    private readonly string[] _system;
    private readonly string[] _path;
    private readonly Dictionary<string, HashSet<string>?> _exports = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="searchPath">The folders of the PATH, in order. By default the machine's, then the user's.</param>
    public ImportCheck(string[]? searchPath = null, string[]? systemFolders = null, Func<string, bool>? exists = null)
    {
        _exists = exists ?? File.Exists;
        _system = systemFolders ?? [Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows)];
        _path = searchPath ?? [.. new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User }
            .SelectMany(t => (Environment.GetEnvironmentVariable("Path", t) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
    }

    /// <summary>Plain-language reasons, worst first; empty when nothing is missing or the file cannot be read.</summary>
    public List<string> Explain(string exe)
    {
        var problems = new List<string>();
        try
        {
            string home = Path.GetDirectoryName(Path.GetFullPath(exe))!;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>([exe]);
            while (queue.Count > 0 && seen.Count < 400)
            {
                string file = queue.Dequeue();
                if (!seen.Add(file)) continue;

                foreach (var (dll, functions) in Pe.Imports(file))
                {
                    // API sets are names for parts of Windows rather than files.
                    if (dll.StartsWith("api-ms-", StringComparison.OrdinalIgnoreCase) || dll.StartsWith("ext-ms-", StringComparison.OrdinalIgnoreCase)) continue;

                    string needer = Path.GetFileName(file);
                    if (Find(dll, home) is not { } found)
                    {
                        problems.Insert(0, $"{needer} needs {dll}, which is not on this PC where Windows looks for it.");
                        continue;
                    }
                    var missing = functions.Where(f => Exports(found) is { } have && !have.Contains(f)).ToList();
                    if (missing.Count > 0) problems.Add(Missing(needer, dll, found, home, missing));
                    // Windows' own libraries are taken as whole; only what came with programs is followed further.
                    if (!_system.Contains(Path.GetDirectoryName(found), StringComparer.OrdinalIgnoreCase)) queue.Enqueue(found);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            return [];
        }
        return [.. problems.Distinct()];
    }

    private string Missing(string needer, string dll, string found, string home, List<string> missing)
    {
        string functions = missing.Count == 1 ? "a function" : $"{missing.Count} functions";
        string text = $"{needer} needs {functions} that the copy of {dll} in {Path.GetDirectoryName(found)} does not have.";
        // Another copy that does have them is the likely intended one, and the fix is the order of the PATH.
        var better = _path.Select(d => Path.Combine(d, dll)).Where(p => !p.Equals(found, StringComparison.OrdinalIgnoreCase) && _exists(p))
            .FirstOrDefault(p => Exports(p) is { } have && missing.All(have.Contains));
        if (better is not null)
            text += $" The copy in {Path.GetDirectoryName(better)} does, but the PATH lists {Path.GetDirectoryName(found)} first. Moving {Path.GetDirectoryName(better)} above it would fix this.";
        return text;
    }

    /// <summary>Where Windows would find a library: the program's folder, Windows' own, then the PATH in order.</summary>
    private string? Find(string dll, string home) =>
        new[] { home }.Concat(_system).Concat(_path).Select(d => SafeCombine(d, dll)).FirstOrDefault(p => p is not null && _exists(p));

    private static string? SafeCombine(string folder, string file)
    {
        try
        {
            return Path.Combine(Environment.ExpandEnvironmentVariables(folder), file);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private HashSet<string>? Exports(string file)
    {
        if (!_exports.TryGetValue(file, out var names))
        {
            try
            {
                names = Pe.Exports(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                names = null; // unreadable: say nothing about it rather than call everything missing
            }
            _exports[file] = names;
        }
        return names;
    }

    /// <summary>The little of the Windows program-file format that this needs.</summary>
    internal sealed class Pe
    {
        private readonly byte[] _b;
        private readonly int _directories;
        private readonly bool _wide;
        private readonly List<(uint Rva, uint Size, uint Raw)> _sections = [];

        private Pe(string path)
        {
            _b = File.ReadAllBytes(path);
            int pe = (int)U32(0x3C);
            if (U32(pe) != 0x4550) throw new InvalidDataException("not a program file");
            int sections = U16(pe + 6), optional = U16(pe + 20);
            _wide = U16(pe + 24) == 0x20B;
            _directories = pe + 24 + (_wide ? 112 : 96);
            for (int i = 0; i < sections; i++)
            {
                int s = pe + 24 + optional + 40 * i;
                _sections.Add((U32(s + 12), Math.Max(U32(s + 8), U32(s + 16)), U32(s + 20)));
            }
        }

        public static List<(string Dll, List<string> Functions)> Imports(string path)
        {
            var pe = new Pe(path);
            var result = new List<(string, List<string>)>();
            uint table = pe.U32(pe._directories + 8);
            if (table == 0) return result;

            for (int o = pe.Offset(table); ; o += 20)
            {
                uint names = pe.U32(o), nameRva = pe.U32(o + 12), thunks = pe.U32(o + 16);
                if (nameRva == 0) return result;
                var functions = new List<string>();
                int size = pe._wide ? 8 : 4;
                for (int t = pe.Offset(names != 0 ? names : thunks); ; t += size)
                {
                    ulong v = pe._wide ? pe.U64(t) : pe.U32(t);
                    if (v == 0) break;
                    bool byNumber = (v & (pe._wide ? 1UL << 63 : 1UL << 31)) != 0; // these cannot be checked by name
                    if (!byNumber) functions.Add(pe.Text(pe.Offset((uint)(v & 0x7FFFFFFF)) + 2));
                }
                result.Add((pe.Text(pe.Offset(nameRva)), functions));
            }
        }

        public static HashSet<string> Exports(string path)
        {
            var pe = new Pe(path);
            var names = new HashSet<string>(StringComparer.Ordinal);
            uint table = pe.U32(pe._directories);
            if (table == 0) return names;
            int o = pe.Offset(table);
            int count = (int)pe.U32(o + 24);
            int list = pe.Offset(pe.U32(o + 32));
            for (int i = 0; i < count; i++) names.Add(pe.Text(pe.Offset(pe.U32(list + 4 * i))));
            return names;
        }

        private int Offset(uint rva)
        {
            foreach (var (va, size, raw) in _sections)
                if (rva >= va && rva < va + size) return checked((int)(rva - va + raw));
            throw new InvalidDataException("a table points outside the file");
        }

        private string Text(int at)
        {
            int end = Array.IndexOf(_b, (byte)0, at);
            if (end < 0) throw new InvalidDataException("text runs past the end");
            return Encoding.Latin1.GetString(_b, at, end - at);
        }

        private void Check(int at, int length)
        {
            if (at < 0 || at + length > _b.Length) throw new InvalidDataException("read past the end");
        }

        private ushort U16(int at) { Check(at, 2); return BitConverter.ToUInt16(_b, at); }
        private uint U32(int at) { Check(at, 4); return BitConverter.ToUInt32(_b, at); }
        private ulong U64(int at) { Check(at, 8); return BitConverter.ToUInt64(_b, at); }
    }
}
