using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PcTuner.Core.Store;

namespace PcTuner.Core.Storage;

/// <summary>The outcome of reading a stored map: the map, or null and why not, in words.</summary>
public sealed record DriveMapLoad(DriveMap? Map, string? Problem);

/// <summary>The outcome of storing a map.</summary>
/// <param name="DroppedFiles">Files moved into their folder's remainder to keep the file under its size cap.</param>
public sealed record DriveMapSave(bool Saved, string? Problem, long DroppedFiles, long Bytes);

/// <summary>
/// A drive map on disk, at <c>&lt;data folder&gt;\drives\&lt;LETTER&gt;.map</c>. Binary and compact: a
/// 56-byte header (magic, layout number, length and SHA-256 of what follows), then the drive's facts and
/// every folder followed by its kept files, sizes as variable-length numbers.
///
/// - A save writes a new file beside the old one, flushes it to the disk and swaps it in, as
///   <see cref="SafeFile{T}"/> does; a map is a copy of what is on the drive, so no backup is kept. A save
///   that fails removes the new file it made. Only one scan writes a map at a time (<see cref="ScanCommand.Hold"/>).
/// - A file, or the folder it is in, that is a link to somewhere else is neither read nor written.
/// - Never larger than <see cref="MaxBytes"/>: when a map would be, the smallest kept files are moved into
///   their folders' remainders until it fits, and the map says how many.
/// - Loading never throws. A damaged, cut-short, oversized or newer file gives null and the reason. Every
///   count and length is checked against what is left of the file before anything is made from it, and
///   every name must be one part of a path (no <c>\</c>, <c>/</c>, <c>:</c>, <c>..</c>), because the
///   dashboard joins names into paths.
/// </summary>
public static class DriveMapFile
{
    public const int Version = 1;
    public const long MaxBytes = 64L << 20;
    public const int HeaderBytes = 56;

    private static ReadOnlySpan<byte> Magic => "PcTnMap\u001A"u8;

    /// <summary>Where the map of a drive is kept: <c>&lt;data folder&gt;\drives\C.map</c>.</summary>
    public static string PathFor(char drive) => DataFolder.PathOf("drives", $"{char.ToUpperInvariant(drive)}.map");

    public static DriveMapSave Save(DriveMap map, string path, long maxBytes = MaxBytes)
    {
        string fresh = path + ".new";
        bool made = false;
        try
        {
            // Fit under the cap: the files to drop are the smallest kept ones, chosen by a size threshold
            // and, among files of exactly that size, the first ones met in folder order.
            // Each cut is worked out from the whole map, so what it must save adds up from one attempt to
            // the next: dropping a file can make its folder's remainder numbers a byte or two longer.
            byte[] payload = Payload(map, Cut.None, out long dropped);
            long need = 0;
            for (int attempt = 0; HeaderBytes + payload.LongLength > maxBytes; attempt++)
            {
                need += HeaderBytes + payload.LongLength - maxBytes + Math.Min(maxBytes / 100, 1L << 20) + (4096L << attempt);
                if (attempt == 8 || CutFor(map, need) is not { } cut)
                    return new DriveMapSave(false, "the drive has too many folders to store a map of it", 0, 0);
                payload = Payload(map, cut, out dropped);
            }

            byte[] bytes = new byte[HeaderBytes + payload.Length];
            Magic.CopyTo(bytes);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), Version);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), payload.Length);
            SHA256.HashData(payload, bytes.AsSpan(24, 32));
            payload.CopyTo(bytes, HeaderBytes);

            if ((SafeFile<object>.LinkProblem(path) ?? SafeFile<object>.LinkProblem(fresh)) is { } link)
                return new DriveMapSave(false, $"the map was not saved: {link}", 0, 0);

            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.Delete(fresh); // left by a scan that was ended while writing
            using (var file = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                made = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(fresh, path, null, ignoreMetadataErrors: true);
            else File.Move(fresh, path);
            return new DriveMapSave(true, null, dropped, bytes.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A new file this save made and could not swap in (a full disk, a refused replace) is not left behind.
            if (made)
            {
                try
                {
                    File.Delete(fresh);
                }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                {
                }
            }
            return new DriveMapSave(false, $"the map could not be saved: {e.Message}", 0, 0);
        }
    }

    /// <param name="expectedDrive">When given, a map of another drive is refused.</param>
    public static DriveMapLoad Load(string path, char? expectedDrive = null, long maxBytes = MaxBytes)
    {
        try
        {
            if (SafeFile<object>.LinkProblem(path) is { } link) return new DriveMapLoad(null, $"not read: {link}");
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long length = file.Length;
                if (length > maxBytes) return new DriveMapLoad(null, "the file is larger than a map can be");
                if (length < HeaderBytes) return new DriveMapLoad(null, "the file is cut short");
                bytes = new byte[length];
                file.ReadExactly(bytes);
            }
            return Parse(bytes, expectedDrive);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DriveMapLoad(null, "there is no map of this drive yet");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new DriveMapLoad(null, $"the file could not be read ({e.GetType().Name})");
        }
        catch (OutOfMemoryException)
        {
            return new DriveMapLoad(null, "the file could not be read (not enough memory)");
        }
    }

    /// <summary>Reads a whole map file already in memory. Never throws.</summary>
    public static DriveMapLoad Parse(ReadOnlySpan<byte> bytes, char? expectedDrive = null)
    {
        if (bytes.Length < HeaderBytes) return new DriveMapLoad(null, "the file is cut short");
        if (!bytes[..8].SequenceEqual(Magic)) return new DriveMapLoad(null, "the file is not a drive map");
        int version = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]);
        if (version > Version) return new DriveMapLoad(null, "the map was made by a newer PcTuner; scan again to replace it");
        if (version < 1) return new DriveMapLoad(null, "the file is damaged");
        long length = BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
        if (length != bytes.Length - HeaderBytes) return new DriveMapLoad(null, length > bytes.Length - HeaderBytes ? "the file is cut short" : "the file is damaged");
        var payload = bytes[HeaderBytes..];
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(payload, hash);
        if (!hash.SequenceEqual(bytes.Slice(24, 32))) return new DriveMapLoad(null, "the file is damaged (its checksum does not match)");

        try
        {
            var map = Read(new Reader(payload));
            if (map is null) return new DriveMapLoad(null, "the file is damaged");
            if (expectedDrive is { } d && map.Header.Drive != char.ToUpperInvariant(d)) return new DriveMapLoad(null, "the file is a map of another drive");
            return new DriveMapLoad(map, null);
        }
        catch (FormatException)
        {
            return new DriveMapLoad(null, "the file is damaged");
        }
    }

    // ---- writing ----

    private readonly record struct Cut(long Below, long TiesToDrop)
    {
        public static Cut None => new(long.MinValue, 0);
    }

    private static byte[] Payload(DriveMap map, Cut cut, out long dropped)
    {
        dropped = 0;
        var w = new Writer();
        var h = map.Header;
        w.U16(h.Drive);
        w.U32(h.VolumeSerial);
        w.Text(Clip(h.Label));
        w.Text(Clip(h.FileSystem));
        w.Var(h.TotalBytes);
        w.Var(h.FreeBytes);
        w.I64(h.ScanStarted.UtcTicks);
        w.I64((long)h.ScanStarted.Offset.TotalMinutes);
        w.Var(h.ScanDuration.Ticks);
        long droppedAt = w.Length;
        w.I64(0); // filled in below, once known
        w.Var(map.Folders.Count);

        long ties = cut.TiesToDrop;
        var keep = new List<MapFile>();
        for (int i = 0; i < map.Folders.Count; i++)
        {
            var f = map.Folders[i];
            keep.Clear();
            long restCount = f.RestCount, restBytes = f.RestBytes, restAllocated = f.RestAllocatedBytes;
            foreach (var file in f.Files)
            {
                bool drop = file.Bytes < cut.Below || (file.Bytes == cut.Below && ties-- > 0);
                if (!drop)
                {
                    keep.Add(file);
                    continue;
                }
                restCount++;
                restBytes += file.Bytes;
                restAllocated += file.AllocatedBytes;
                dropped++;
            }

            w.Text(f.Name);
            w.Var(i == 0 ? 0 : i - f.Parent);
            w.Byte((byte)f.Flags);
            w.Var(f.TotalBytes);
            w.Var(f.AllocatedBytes);
            w.Var(f.FileCount);
            w.Var(f.FolderCount);
            w.I64(f.NewestChange);
            w.Var(restCount);
            w.Var(restBytes);
            w.Var(restAllocated);
            w.Var(keep.Count);
            foreach (var file in keep)
            {
                w.Text(file.Name);
                w.Var(file.Bytes);
                w.Var(file.AllocatedBytes);
                w.I64(file.LastWrite);
                w.Byte(file.Link ? (byte)1 : (byte)0);
            }
        }
        byte[] payload = w.ToArray();
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan((int)droppedAt), map.DroppedFiles + dropped);
        return payload;
    }

    /// <summary>The cut that saves at least <paramref name="over"/> bytes by dropping the smallest kept files; null when even dropping them all would not.</summary>
    private static Cut? CutFor(DriveMap map, long over)
    {
        var sizes = new List<(long Bytes, int Cost)>();
        foreach (var f in map.Folders)
            foreach (var file in f.Files)
                sizes.Add((file.Bytes, Writer.TextCost(file.Name) + Writer.VarCost(file.Bytes) + Writer.VarCost(file.AllocatedBytes) + 9));
        sizes.Sort((a, b) => a.Bytes.CompareTo(b.Bytes));

        long saved = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            saved += sizes[i].Cost;
            if (saved < over) continue;
            long below = sizes[i].Bytes;
            int first = i;
            while (first > 0 && sizes[first - 1].Bytes == below) first--;
            return new Cut(below, i - first + 1);
        }
        return null;
    }

    private static string Clip(string text) => text.Length > MapNames.MaxLength ? text[..MapNames.MaxLength] : text;

    private sealed class Writer
    {
        private readonly MemoryStream _stream = new();
        private readonly byte[] _scratch = new byte[10];

        public long Length => _stream.Length;
        public byte[] ToArray() => _stream.ToArray();

        public void Byte(byte value) => _stream.WriteByte(value);

        public void U16(char value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 2);
        }

        public void U32(uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 4);
        }

        public void I64(long value)
        {
            BinaryPrimitives.WriteInt64LittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 8);
        }

        public void Var(long value)
        {
            ulong v = (ulong)Math.Max(0, value);
            int n = 0;
            while (v >= 0x80)
            {
                _scratch[n++] = (byte)(v | 0x80);
                v >>= 7;
            }
            _scratch[n++] = (byte)v;
            _stream.Write(_scratch, 0, n);
        }

        public void Text(string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            Var(utf8.Length);
            _stream.Write(utf8);
        }

        public static int VarCost(long value)
        {
            int n = 1;
            for (ulong v = (ulong)Math.Max(0, value); v >= 0x80; v >>= 7) n++;
            return n;
        }

        public static int TextCost(string text)
        {
            int length = Encoding.UTF8.GetByteCount(text);
            return VarCost(length) + length;
        }
    }

    // ---- reading ----

    private static DriveMap? Read(Reader r)
    {
        char drive = (char)r.U16();
        if (!char.IsAsciiLetterUpper(drive)) return null;
        uint serial = r.U32();
        string label = r.Text(MapNames.MaxLength * 3);
        string fileSystem = r.Text(MapNames.MaxLength * 3);
        long total = r.Var(), free = r.Var();
        long startedTicks = r.I64(), offsetMinutes = r.I64();
        long durationTicks = r.Var();
        long dropped = r.I64();
        if (startedTicks < DateTime.MinValue.Ticks || startedTicks > DateTime.MaxValue.Ticks || Math.Abs(offsetMinutes) > 14 * 60 || dropped < 0 || durationTicks > TimeSpan.MaxValue.Ticks)
            return null;
        DateTimeOffset started;
        try
        {
            started = new DateTimeOffset(startedTicks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(offsetMinutes));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        long count = r.Var();
        // Every folder takes at least 20 bytes, so a count the rest of the file cannot hold is refused
        // before anything is made for it.
        if (count < 1 || count > r.Left / 20 + 1) return null;
        var folders = new List<MapFolder>((int)count);
        var files = new List<MapFile>();
        for (int i = 0; i < count; i++)
        {
            string name = r.Text(MapNames.MaxLength * 3);
            long delta = r.Var();
            if (i == 0 ? (delta != 0 || name != $"{drive}:") : (delta < 1 || delta > i || !MapNames.IsValid(name))) return null;
            byte flags = r.Byte();
            if ((flags & ~7) != 0) return null;
            var folder = new MapFolder(name, i == 0 ? -1 : (int)(i - delta), (FolderFlags)flags, 0)
            {
                TotalBytes = r.Var(),
                AllocatedBytes = r.Var(),
                FileCount = r.Var(),
                FolderCount = r.Var(),
                NewestChange = r.I64(),
                RestCount = r.Var(),
                RestBytes = r.Var(),
                RestAllocatedBytes = r.Var(),
            };
            long kept = r.Var();
            if (kept > r.Left / 12) return null; // each file takes at least 12 bytes
            files.Clear();
            for (long k = 0; k < kept; k++)
            {
                string fileName = r.Text(MapNames.MaxLength * 3);
                if (!MapNames.IsValid(fileName)) return null;
                long bytes = r.Var(), allocated = r.Var(), lastWrite = r.I64();
                byte fileFlags = r.Byte();
                if (fileFlags > 1) return null;
                files.Add(new MapFile(fileName, bytes, allocated, lastWrite, fileFlags == 1));
            }
            folder.Files = files.ToArray();
            folders.Add(folder);
        }
        if (r.Left != 0) return null;
        return new DriveMap(new DriveHeader(drive, serial, label, fileSystem, total, free, started, TimeSpan.FromTicks(durationTicks)), folders, dropped);
    }

    /// <summary>Reads the payload; anything that runs past its end, or a number too large, is a <see cref="FormatException"/>.</summary>
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;

        public readonly long Left => _data.Length - _at;

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _data.Length - _at) throw new FormatException("past the end");
            var span = _data.Slice(_at, count);
            _at += count;
            return span;
        }

        public byte Byte() => Take(1)[0];
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public long I64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

        public long Var()
        {
            ulong value = 0;
            for (int shift = 0; shift < 63; shift += 7)
            {
                byte b = Byte();
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return value <= long.MaxValue ? (long)value : throw new FormatException("too large");
            }
            throw new FormatException("too long");
        }

        public string Text(int maxBytes)
        {
            long length = Var();
            if (length > maxBytes) throw new FormatException("name too long");
            try
            {
                return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Take((int)length));
            }
            catch (DecoderFallbackException)
            {
                throw new FormatException("not text");
            }
        }
    }
}
