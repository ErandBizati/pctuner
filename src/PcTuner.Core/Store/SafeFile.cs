using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcTuner.Core.Store;

/// <summary>
/// One JSON document on disk that survives the ways a file gets damaged: a crash or power cut part-way
/// through a write, a full disk, a hand edit that breaks it, and a build that does not know its layout.
///
/// - A save writes a new file beside the old one, flushes it to the disk, then swaps it in. The file that
///   was there becomes <c>name.bak</c>. At every moment at least one whole copy exists.
/// - Every file carries a layout number and a checksum of its contents. A file that fails either is not
///   trusted: it is moved aside as <c>name.damaged-yyyyMMdd-HHmmss</c> (never deleted, at most
///   <see cref="KeepDamaged"/> are kept) and the backup is tried instead.
/// - A file written by a newer build is left exactly as it is, and saving is refused, so an old build can
///   never destroy what a newer one wrote.
/// - Nothing here throws for a bad file or a failed write; the caller carries on with what it has in memory.
/// - The file's contents are input, not instructions. It is never read past <c>maxBytes</c> (the size is
///   taken from the open file, and exactly that much is read). A file, backup or folder that is really a
///   link to somewhere else (a symbolic link or a junction) is neither read nor written, so a planted link
///   cannot make a save land on another file. The new copy is always a file this class has just created
///   itself, opened so that nothing else can have it open. See <see cref="LinkProblem"/> for the limits.
/// </summary>
public sealed class SafeFile<T> where T : class
{
    public const int KeepDamaged = 3;

    private sealed class Envelope
    {
        public int Schema { get; set; }
        public DateTimeOffset SavedAt { get; set; }
        public string Sha256 { get; set; } = "";
        public JsonElement Data { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _path;
    private readonly int _schema;
    private readonly Func<int, JsonElement, T?>? _migrate;
    private readonly long _maxBytes;
    private bool _looked; // whether the file on disk has been examined yet

    /// <summary>True when the file on disk was written by a newer build. Saving is refused while this holds.</summary>
    public bool Newer { get; private set; }

    /// <summary>What happened the last time the file was loaded, for the log and for tests.</summary>
    public LoadOutcome LastLoad { get; private set; } = LoadOutcome.Missing;

    /// <param name="schema">The layout this build writes. Raise it when the stored type changes shape.</param>
    /// <param name="migrate">
    /// Turns the data of an older layout into the current type; given the old layout number. Null, or a null
    /// result, means older files are set aside and the caller starts afresh.
    /// </param>
    /// <param name="maxBytes">A file larger than this is treated as damaged rather than read into memory.</param>
    public SafeFile(string path, int schema, Func<int, JsonElement, T?>? migrate = null, long maxBytes = 64L << 20)
    {
        _path = path;
        _schema = schema;
        _migrate = migrate;
        _maxBytes = maxBytes;
    }

    public string Path => _path;
    private string Backup => _path + ".bak";

    /// <summary>The stored document, or null when there is none that can be trusted.</summary>
    public T? Load()
    {
        Newer = false;
        _looked = true;
        var (value, outcome) = Read(_path);
        if (outcome == LoadOutcome.Newer)
        {
            Newer = true;
            LastLoad = outcome;
            Log.Warn($"{System.IO.Path.GetFileName(_path)} was written by a newer build; it is left alone and nothing will be saved over it");
            return null;
        }
        if (value is not null)
        {
            LastLoad = outcome;
            return value;
        }

        if (outcome == LoadOutcome.Damaged) SetAside(_path);

        var (older, backupOutcome) = Read(Backup);
        if (older is not null)
        {
            Log.Warn($"{System.IO.Path.GetFileName(_path)} could not be used ({outcome}); the previous copy was read instead");
            LastLoad = LoadOutcome.FromBackup;
            return older;
        }
        if (backupOutcome == LoadOutcome.Damaged) SetAside(Backup);

        LastLoad = outcome;
        return null;
    }

    /// <summary>Writes the document. Returns false, having logged why, when it could not be written.</summary>
    public bool Save(T value, DateTimeOffset now)
    {
        // A caller that saves without ever loading must still not write over a newer build's file.
        if (!_looked)
        {
            _looked = true;
            Newer = Read(_path).Outcome == LoadOutcome.Newer;
        }
        if (Newer) return false;
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Json);
            // The data goes into the envelope byte for byte. Written a second time through a parsed copy it
            // can come out spelled differently (the "+" of a time zone is escaped on one path and not on the
            // other), and then the checksum no longer matches what is in the file.
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schema", _schema);
                writer.WriteString("savedAt", now);
                writer.WriteString("sha256", Hash(data));
                writer.WritePropertyName("data");
                writer.WriteRawValue(data, skipInputValidation: true);
                writer.WriteEndObject();
            }
            byte[] bytes = buffer.ToArray();

            string fresh = _path + ".new";
            if ((LinkProblem(_path) ?? LinkProblem(fresh) ?? LinkProblem(Backup)) is { } link)
            {
                Log.Warn($"{System.IO.Path.GetFileName(_path)} was not saved: {link}");
                return false;
            }

            string? folder = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            // A copy left by a save that was cut short is removed, and the new one must be created here and
            // now: CreateNew fails if anything, a link included, has appeared under the name in between.
            File.Delete(fresh);
            using (var file = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true); // on the disk, not just in Windows' cache, before the swap
            }

            SwapIn(fresh);
            return true;
        }
        // ArgumentException covers a path Windows will not take and a number JSON cannot hold (NaN, infinity).
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            Log.Warn($"{System.IO.Path.GetFileName(_path)} could not be saved: {e.Message}");
            return false;
        }
    }

    /// <summary>How often the swap is tried before a save is given up, and how long the first wait is; each wait is twice the last.</summary>
    internal const int SwapAttempts = 6, FirstWaitMilliseconds = 10;

    /// <summary>Waits between two tries of the swap. Replaced in tests, so that they need no real time.</summary>
    internal Action<int> Wait { get; set; } = Thread.Sleep;

    /// <summary>
    /// Puts the new copy in the file's place. Another program that has the file, or the backup of a moment
    /// ago, open at this instant makes Windows refuse the swap, and a virus scanner or the search indexer
    /// opens every file just after it is written. They let go within milliseconds, so the swap is tried a few
    /// times (about a third of a second in all) before the save is reported as failed. A refused swap can
    /// leave the old file already moved to the backup's name, which is why each try looks again.
    /// Only a refusal that can pass is waited for (see <see cref="Passing"/>): a file marked read-only or a
    /// full disk fails at once, as before, so nothing that saves once a second is held up by it.
    /// </summary>
    private void SwapIn(string fresh)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(_path)) File.Replace(fresh, _path, Backup, ignoreMetadataErrors: true);
                else File.Move(fresh, _path);
                return;
            }
            catch (Exception e) when (attempt < SwapAttempts && Passing(e) && File.Exists(fresh))
            {
                Wait(FirstWaitMilliseconds << (attempt - 1));
            }
        }
    }

    /// <summary>
    /// Whether a refused swap is of the kind that passes by itself: the file or its backup is in use by another
    /// program (Windows' errors 32 and 33, and 1175 to 1177 from the replace itself), or access was denied to a
    /// file that is not marked read-only, which is what Windows answers while another program's delete of it is
    /// still pending.
    /// </summary>
    private bool Passing(Exception e) => e switch
    {
        IOException => (e.HResult & 0xFFFF) is 32 or 33 or 1175 or 1176 or 1177,
        UnauthorizedAccessException => !ReadOnly(_path) && !ReadOnly(Backup),
        _ => false,
    };

    private static bool ReadOnly(string path)
    {
        try { return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private (T? Value, LoadOutcome Outcome) Read(string path)
    {
        try
        {
            if (LinkProblem(path) is { } link)
            {
                // Not ours to read, and not ours to move aside either.
                Log.Warn($"{System.IO.Path.GetFileName(path)} was not read: {link}");
                return (null, LoadOutcome.Unreadable);
            }

            byte[] bytes;
            try
            {
                // The size is asked of the open file, so it is the size of what is then read.
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                long length = file.Length;
                if (length > _maxBytes || length == 0) return (null, LoadOutcome.Damaged);
                bytes = new byte[length];
                file.ReadExactly(bytes);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return (null, LoadOutcome.Missing);
            }

            var envelope = JsonSerializer.Deserialize<Envelope>(bytes, Json);
            if (envelope is null || envelope.Data.ValueKind == JsonValueKind.Undefined) return (null, LoadOutcome.Damaged);
            if (envelope.Schema > _schema) return (null, LoadOutcome.Newer);

            // The checksum is of the data as this class wrote it: compact, in the stored order.
            string raw = envelope.Data.GetRawText();
            if (!string.Equals(Hash(Encoding.UTF8.GetBytes(raw)), envelope.Sha256, StringComparison.OrdinalIgnoreCase))
                return (null, LoadOutcome.Damaged);

            if (envelope.Schema < _schema)
            {
                var migrated = _migrate?.Invoke(envelope.Schema, envelope.Data);
                return migrated is null ? (null, LoadOutcome.Damaged) : (migrated, LoadOutcome.Migrated);
            }

            var value = envelope.Data.Deserialize<T>(Json);
            return value is null ? (null, LoadOutcome.Damaged) : (value, LoadOutcome.Read);
        }
        // The last three are what a migrate function throws when the old data is not shaped as it expects.
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return (null, LoadOutcome.Damaged);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Locked or unreadable is not the same as damaged: leave it where it is.
            Log.Warn($"{System.IO.Path.GetFileName(path)} could not be read: {e.Message}");
            return (null, LoadOutcome.Unreadable);
        }
    }

    /// <summary>
    /// Why a path must not be read or written, or null when it may: the path itself, or the folder it is
    /// in, is a link to somewhere else (a symbolic link, a junction or any other reparse point), or the path
    /// is a folder where a file belongs. A path that does not exist yet is fine.
    ///
    /// This looks at the names once, just before they are used. A program running as the same user could
    /// swap a file for a link in the instant between the look and the use; such a program can write to the
    /// same places directly, so it gains nothing. Folders further up the path are not examined (the data
    /// folder itself is checked once, by <see cref="DataFolder.Resolve"/>), and a hard link, which is not a
    /// link in this sense, cannot be told apart from an ordinary file.
    /// </summary>
    internal static string? LinkProblem(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        if (Attributes(System.IO.Path.GetDirectoryName(path)) is { } folder && folder.HasFlag(FileAttributes.ReparsePoint))
            return $"the folder {name} is in is a link to another folder";
        if (Attributes(path) is not { } found) return null;
        if (found.HasFlag(FileAttributes.ReparsePoint)) return $"{name} is a link to somewhere else";
        return found.HasFlag(FileAttributes.Directory) ? $"{name} is a folder" : null;
    }

    /// <summary>The attributes of what is at a path, without following a link there; null when nothing is.</summary>
    private static FileAttributes? Attributes(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static void SetAside(string path)
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string aside = $"{path}.damaged-{stamp}";
            File.Move(path, aside, overwrite: true);
            Log.Warn($"{System.IO.Path.GetFileName(path)} is damaged and was set aside as {System.IO.Path.GetFileName(aside)}");

            string folder = System.IO.Path.GetDirectoryName(path)!;
            string pattern = System.IO.Path.GetFileName(path) + ".damaged-*";
            foreach (string old in Directory.GetFiles(folder, pattern).OrderDescending().Skip(KeepDamaged)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"a damaged file could not be set aside: {e.Message}");
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}

public enum LoadOutcome
{
    Missing,
    Read,
    /// <summary>An older layout, brought up to date.</summary>
    Migrated,
    /// <summary>The main file was missing or damaged and the previous copy was used.</summary>
    FromBackup,
    Damaged,
    /// <summary>Written by a newer build; left untouched.</summary>
    Newer,
    /// <summary>Present but could not be opened (locked, or no permission).</summary>
    Unreadable,
}
