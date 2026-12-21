using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PcTuner.Core.Store;

namespace PcTuner.Core.Metrics;

/// <summary>
/// What the reader hands each stored minute to. The reader does not care what an id stands for: it keeps
/// whatever <see cref="Resolve"/> returns and hands it back with each value. <see cref="MetricStore"/> reads
/// every file twice, first to see which programs are the most recent, then to load.
/// </summary>
internal interface IMetricSink
{
    /// <summary>What an id stands for, or null to ignore it (not a valid id, or no room for it).</summary>
    object? Resolve(string id);
    /// <summary>False to skip the minute (too old, or from the future).</summary>
    bool BeginMinute(long minute, float seconds);
    void Value(object series, float value);
    void EndMinute();
}

internal enum MetricFileState
{
    Missing,
    Read,
    /// <summary>Not a metrics file at all: no header, or not ours.</summary>
    Damaged,
    /// <summary>Written by a newer build; not read.</summary>
    Newer,
    TooLarge,
    Unreadable,
}

/// <summary>
/// The minute-by-minute recording on disk: one file per local day, <c>yyyy-MM-dd.pcm</c>, only ever added to.
///
/// WHY NOT JSON, like the other files. A minute here is a few hundred numbers, most of them "not recorded".
/// As text that is about 10 MB a day; as below it is 6 bytes for each number that exists and nothing for
/// one that does not. And why not <see cref="SafeFile{T}"/>: it rewrites the whole file on every save, which
/// once a minute would make PcTuner one of the constant writers it reports on.
///
/// LAYOUT (little-endian):
///   header   "PCTM", then the layout number (int32)
///   record   A7 5C | type (1) | payload length (int32) | payload | first 8 bytes of SHA-256 over type, length and payload
///   'N'      names: reset (1), first index (uint16), count (uint16), then per name its length (uint16) and UTF-8 text.
///            Gives metric ids short numbers for the rest of the file. "reset" forgets every number given so
///            far; each run of the collector starts with one, so a run never relies on what an earlier one wrote.
///   'M'      a minute: minute number since 1970 (int64), seconds watched (float), count (uint16),
///            then per value its name number (uint16) and the minute's mean (float). Absent values are absent.
///
/// WHAT DAMAGE COSTS. Each record is checked on its own. The reader skips what fails and looks for the next
/// A7 5C that starts a record that passes, so a torn write or a bad sector costs the records it touched; a
/// crash mid-write costs the minute being written. If a names record is lost, the values that used its
/// numbers are dropped until the next reset. A file whose header is wrong is not ours: it is renamed
/// <c>.damaged</c> (one kept per day) and a fresh file is started. Nothing in one file can harm another day,
/// or the recording in memory.
///
/// A file from a newer build (a higher layout number) is never read, added to, renamed or deleted.
///
/// BOUNDS. A file that has reached <see cref="MaxDayBytes"/> gets nothing more that day. Files older than
/// <see cref="KeepDays"/> days are deleted, which leaves at most 8 day files (a week of minutes touches 8
/// calendar days): 8 x 4 MB = 32 MB at the very worst. A full day at every cap (400 series, PC on for 24
/// hours) is 1,440 x (29 + 400 x 6) bytes = 3.5 MB; an ordinary PC (about 160 values a minute, 10 hours a
/// day) writes about 0.6 MB a day, 5 MB in all. These are worked out, not measured, and leave out the names:
/// if programs came and went fast enough to fill a day's file early, the rest of that day would stay in
/// memory only.
///
/// One writer: the collector. Not thread-safe; the store calls it under its lock.
/// </summary>
internal sealed class MetricFile
{
    public const int Schema = 1;
    public const int KeepDays = 7;
    public const long MaxDayBytes = 4L << 20;
    /// <summary>No record is ever this long, so a length above it is damage, not something to allocate.</summary>
    public const int MaxRecordBytes = 64 << 10;
    /// <summary>Name numbers per file between resets. When they run out, the writer resets and starts again.</summary>
    public const int MaxNames = 4096;
    public const string Extension = ".pcm";
    public const string DamagedSuffix = ".damaged";
    /// <summary>Seconds a stored minute may claim. A minute is 60, plus the one sample that straddles its end.</summary>
    public const float MaxMinuteSeconds = 120;

    private const uint Magic = 0x4D544350; // the bytes "PCTM"
    private const int HeaderBytes = 8;
    private const byte Mark0 = 0xA7, Mark1 = 0x5C;
    private const int FrameBytes = 7, CheckBytes = 8;
    private const byte NamesRecord = (byte)'N', MinuteRecord = (byte)'M';
    private const int NamesPerRecord = 128; // 128 x (2 + 288 bytes of UTF-8 at most) stays under MaxRecordBytes
    private const int MinuteFixedBytes = 14, ValueBytes = 6;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _folder;
    private readonly TimeZoneInfo _zone;
    private readonly MemoryStream _buffer = new();
    private readonly List<MetricSeries> _unnamed = [];

    private string _day = "";       // the day being written
    private string _closedDay = ""; // a day whose file takes nothing more: full, or a newer build's
    private int _table;             // which set of name numbers is in force; a series remembers the one it was named in
    private int _nextIndex;
    private bool _reset = true;

    public MetricFile(string folder, TimeZoneInfo zone)
    {
        _folder = folder;
        _zone = zone;
    }

    public string PathOf(string day) => Path.Combine(_folder, day + Extension);

    // --- writing ---

    /// <summary>Adds one minute to its day's file. A failure is logged and costs this minute on disk, nothing else.</summary>
    public void Append(long minute, float seconds, List<MetricSeries> series, List<float> values)
    {
        if (series.Count == 0) return;
        string day = LocalDay.Key(DateTimeOffset.FromUnixTimeSeconds(minute * 60), _zone);
        if (day != _day)
        {
            _day = day;
            NewTable();
        }
        if (day == _closedDay) return;

        try
        {
            Directory.CreateDirectory(_folder);
            using var file = Open(day);
            if (file is null) return;

            _buffer.SetLength(0);
            if (file.Length == 0)
            {
                Span<byte> header = stackalloc byte[HeaderBytes];
                BinaryPrimitives.WriteUInt32LittleEndian(header, Magic);
                BinaryPrimitives.WriteInt32LittleEndian(header[4..], Schema);
                _buffer.Write(header);
            }
            WriteNames(series);
            WriteMinute(minute, seconds, series, values);

            file.Seek(0, SeekOrigin.End);
            _buffer.Position = 0;
            _buffer.CopyTo(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // The names may or may not have reached the disk. Naming everything afresh next time means the
            // next minute cannot depend on them.
            NewTable();
            Log.Warn($"metric history could not be written: {e.Message}");
        }
    }

    private void NewTable()
    {
        _table++;
        _nextIndex = 0;
        _reset = true;
    }

    /// <summary>The day's file, ready to add to; null when it must be left alone. A file that is not ours is set aside first.</summary>
    private FileStream? Open(string day)
    {
        string path = PathOf(day);
        Span<byte> header = stackalloc byte[HeaderBytes];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1);
            if (file.Length == 0) return file;

            int read = file.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false);
            bool ours = read == HeaderBytes && BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic;
            int schema = ours ? BinaryPrimitives.ReadInt32LittleEndian(header[4..]) : 0;
            if (ours && schema == Schema)
            {
                if (file.Length < MaxDayBytes) return file;
                // Nothing written here gets near this in a day. Something is wrong, and filling the disk would make it worse.
                file.Dispose();
                _closedDay = day;
                Log.Warn($"metric history {day}{Extension} has reached {MaxDayBytes >> 20} MB; nothing more is added to it today");
                return null;
            }

            file.Dispose();
            if (schema > Schema)
            {
                _closedDay = day;
                Log.Warn($"metric history {day}{Extension} was written by a newer build; it is left alone and today's minutes stay in memory only");
                return null;
            }
            SetAside(path);
        }
        return null;
    }

    private void WriteNames(List<MetricSeries> series)
    {
        int unnamed = 0;
        foreach (var s in series)
            if (s.FileTable != _table) unnamed++;
        if (_nextIndex + unnamed > MaxNames) NewTable(); // out of numbers: forget them all and name these again

        _unnamed.Clear();
        foreach (var s in series)
        {
            if (s.FileTable == _table) continue;
            s.FileTable = _table;
            s.FileIndex = _nextIndex++;
            _unnamed.Add(s);
        }

        Span<byte> number = stackalloc byte[2];
        for (int from = 0; from < _unnamed.Count || _reset; from += NamesPerRecord)
        {
            int count = Math.Min(NamesPerRecord, _unnamed.Count - from);
            long start = Begin(NamesRecord);
            _buffer.WriteByte(_reset ? (byte)1 : (byte)0);
            _reset = false;
            BinaryPrimitives.WriteUInt16LittleEndian(number, (ushort)(count > 0 ? _unnamed[from].FileIndex : 0));
            _buffer.Write(number);
            BinaryPrimitives.WriteUInt16LittleEndian(number, (ushort)count);
            _buffer.Write(number);
            for (int i = from; i < from + count; i++)
            {
                byte[] text = Utf8.GetBytes(_unnamed[i].Definition.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(number, (ushort)text.Length);
                _buffer.Write(number);
                _buffer.Write(text);
            }
            End(start);
        }
    }

    private void WriteMinute(long minute, float seconds, List<MetricSeries> series, List<float> values)
    {
        long start = Begin(MinuteRecord);
        Span<byte> bytes = stackalloc byte[MinuteFixedBytes];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, minute);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], seconds);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[12..], (ushort)series.Count);
        _buffer.Write(bytes);
        for (int i = 0; i < series.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)series[i].FileIndex);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[2..], values[i]);
            _buffer.Write(bytes[..ValueBytes]);
        }
        End(start);
    }

    private long Begin(byte type)
    {
        long start = _buffer.Position;
        _buffer.WriteByte(Mark0);
        _buffer.WriteByte(Mark1);
        _buffer.WriteByte(type);
        _buffer.Write(stackalloc byte[4]); // the length, filled in by End
        return start;
    }

    private void End(long start)
    {
        int length = (int)(_buffer.Position - start) - FrameBytes;
        var whole = _buffer.GetBuffer().AsSpan((int)start, FrameBytes + length);
        BinaryPrimitives.WriteInt32LittleEndian(whole[3..], length);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(whole[2..], hash);
        _buffer.Write(hash[..CheckBytes]);
    }

    // --- reading ---

    /// <summary>Reads one day's file into the sink. <paramref name="skipped"/> counts the stretches that failed their check.</summary>
    public static MetricFileState Read(string path, IMetricSink sink, out int skipped)
    {
        skipped = 0;
        byte[] data;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return MetricFileState.Missing;
            // A whole day's file plus one more record is the most this class writes.
            if (info.Length > 2 * MaxDayBytes)
            {
                Log.Warn($"metric history {info.Name} is far larger than anything written here and was not read");
                return MetricFileState.TooLarge;
            }
            data = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log.Warn($"metric history {Path.GetFileName(path)} could not be read: {e.Message}");
            return MetricFileState.Unreadable;
        }

        if (data.Length < HeaderBytes || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic) return MetricFileState.Damaged;
        int schema = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (schema > Schema)
        {
            Log.Warn($"metric history {Path.GetFileName(path)} was written by a newer build; it is left alone");
            return MetricFileState.Newer;
        }
        if (schema < Schema) return MetricFileState.Damaged; // there has never been an older layout

        var names = new object?[MaxNames];
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        int at = HeaderBytes;
        bool lost = false;
        while (at < data.Length)
        {
            if (Whole(data, at, hash, out byte type, out int length))
            {
                var payload = data.AsSpan(at + FrameBytes, length);
                // A record of a kind this build does not know passed its check, so it is a later addition: step over it.
                bool good = type switch
                {
                    NamesRecord => ReadNames(payload, names, sink),
                    MinuteRecord => ReadMinute(payload, names, sink),
                    _ => true,
                };
                if (!good) skipped++;
                at += FrameBytes + length + CheckBytes;
                lost = false;
                continue;
            }

            if (!lost) skipped++; // one count for a damaged stretch, however long
            lost = true;
            int next = data.AsSpan(at + 1).IndexOf(Mark0);
            if (next < 0) break;
            at += 1 + next;
        }
        return MetricFileState.Read;
    }

    private static bool Whole(byte[] data, int at, Span<byte> hash, out byte type, out int length)
    {
        type = 0;
        length = 0;
        if (data.Length - at < FrameBytes + CheckBytes || data[at] != Mark0 || data[at + 1] != Mark1) return false;
        type = data[at + 2];
        length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 3));
        if (length < 0 || length > MaxRecordBytes || data.Length - at - FrameBytes - CheckBytes < length) return false;
        SHA256.HashData(data.AsSpan(at + 2, FrameBytes - 2 + length), hash);
        return hash[..CheckBytes].SequenceEqual(data.AsSpan(at + FrameBytes + length, CheckBytes));
    }

    // A record that passed its check was written by this class, so the shape checks below should never fail.
    // They are there because "should" is not a reason to index an array with a number read from a file.
    private static bool ReadNames(ReadOnlySpan<byte> payload, object?[] names, IMetricSink sink)
    {
        if (payload.Length < 5) return false;
        if (payload[0] != 0) Array.Clear(names);
        int first = BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]), count = BinaryPrimitives.ReadUInt16LittleEndian(payload[3..]);
        if (first + count > MaxNames) return false;

        int at = 5;
        for (int i = 0; i < count; i++)
        {
            if (payload.Length - at < 2) return false;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(payload[at..]);
            at += 2;
            if (payload.Length - at < length) return false;
            string? id = null;
            try
            {
                id = Utf8.GetString(payload.Slice(at, length));
            }
            catch (ArgumentException)
            {
                // Not text. The number stays unnamed and its values are dropped.
            }
            at += length;
            names[first + i] = id is null ? null : sink.Resolve(id);
        }
        return true;
    }

    private static bool ReadMinute(ReadOnlySpan<byte> payload, object?[] names, IMetricSink sink)
    {
        if (payload.Length < MinuteFixedBytes) return false;
        long minute = BinaryPrimitives.ReadInt64LittleEndian(payload);
        float seconds = BinaryPrimitives.ReadSingleLittleEndian(payload[8..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(payload[12..]);
        if (payload.Length != MinuteFixedBytes + count * ValueBytes || !(seconds > 0) || seconds > MaxMinuteSeconds) return false;
        if (!sink.BeginMinute(minute, seconds)) return true;

        for (int i = 0; i < count; i++)
        {
            var pair = payload.Slice(MinuteFixedBytes + i * ValueBytes, ValueBytes);
            int index = BinaryPrimitives.ReadUInt16LittleEndian(pair);
            float value = BinaryPrimitives.ReadSingleLittleEndian(pair[2..]);
            if (index < MaxNames && names[index] is { } series && float.IsFinite(value)) sink.Value(series, value);
        }
        sink.EndMinute();
        return true;
    }

    // --- housekeeping ---

    /// <summary>Moves a file that is not ours out of the way. One is kept per day; an older one for the same day is replaced.</summary>
    public static void SetAside(string path)
    {
        try
        {
            File.Move(path, path + DamagedSuffix, overwrite: true);
            Log.Warn($"{Path.GetFileName(path)} is not a metric history file and was set aside as {Path.GetFileName(path)}{DamagedSuffix}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"a damaged metric history file could not be set aside: {e.Message}");
        }
    }

    /// <summary>
    /// Deletes day files, and files set aside, from before the keep time. Only names this class gives are
    /// touched, and never a file a newer build wrote: its keep time may be longer than ours.
    /// </summary>
    public void Sweep(DateTimeOffset now)
    {
        string oldest = LocalDay.Key(LocalDay.Of(now, _zone).AddDays(-KeepDays));
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (string path in Directory.GetFiles(_folder, "*" + Extension + "*"))
            {
                string name = Path.GetFileName(path);
                if (name.Length < 10 || !LocalDay.TryParse(name[..10], out _)) continue;
                string rest = name[10..];
                bool dayFile = rest == Extension;
                if (!dayFile && rest != Extension + DamagedSuffix) continue;
                if (string.CompareOrdinal(name[..10], oldest) >= 0) continue;
                if (dayFile && IsNewer(path)) continue;
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"old metric history could not be cleared: {e.Message}");
        }
    }

    private static bool IsNewer(string path)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1);
        return file.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false) == HeaderBytes
            && BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic
            && BinaryPrimitives.ReadInt32LittleEndian(header[4..]) > Schema;
    }
}
