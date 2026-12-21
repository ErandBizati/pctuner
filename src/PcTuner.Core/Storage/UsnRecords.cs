using System.Buffers.Binary;

namespace PcTuner.Core.Storage;

/// <summary>A file's id on its volume: 64 bits on NTFS (<see cref="High"/> is 0), 128 in version 3 records.</summary>
public readonly record struct FileRef(ulong Low, ulong High = 0);

/// <summary>One change journal record. The unprivileged read leaves the name empty, so none is kept.</summary>
/// <param name="TimeStamp">When, as a Windows file time (UTC).</param>
public readonly record struct UsnRecord(int MajorVersion, FileRef File, FileRef Parent, long Usn, long TimeStamp, uint Reason, uint Attributes)
{
    public bool IsFolder => (Attributes & (uint)FileAttributes.Directory) != 0;
}

/// <summary>What happened to a file, in the words the page shows.</summary>
[Flags]
public enum ChangeKinds
{
    None = 0,
    Created = 1,
    Written = 2,
    Renamed = 4,
    Deleted = 8,
    /// <summary>Attributes, times, permissions, links or streams changed, not the contents.</summary>
    Attributes = 16,
}

/// <summary>The journal's reason bits (winioctl.h, USN_REASON_*), as plain words.</summary>
public static class UsnReasons
{
    public const uint DataOverwrite = 0x1, DataExtend = 0x2, DataTruncation = 0x4,
        NamedDataOverwrite = 0x10, NamedDataExtend = 0x20, NamedDataTruncation = 0x40,
        FileCreate = 0x100, FileDelete = 0x200, EaChange = 0x400, SecurityChange = 0x800,
        RenameOldName = 0x1000, RenameNewName = 0x2000, IndexableChange = 0x4000, BasicInfoChange = 0x8000,
        HardLinkChange = 0x10000, CompressionChange = 0x20000, EncryptionChange = 0x40000, ObjectIdChange = 0x80000,
        ReparsePointChange = 0x100000, StreamChange = 0x200000, TransactedChange = 0x400000, IntegrityChange = 0x800000,
        DesiredStorageClassChange = 0x1000000, Close = 0x80000000;

    private const uint Writes = DataOverwrite | DataExtend | DataTruncation | NamedDataOverwrite | NamedDataExtend | NamedDataTruncation;
    private const uint Renames = RenameOldName | RenameNewName;
    private const uint Other = EaChange | SecurityChange | IndexableChange | BasicInfoChange | HardLinkChange | CompressionChange |
        EncryptionChange | ObjectIdChange | ReparsePointChange | StreamChange | TransactedChange | IntegrityChange | DesiredStorageClassChange;

    public static ChangeKinds Kinds(uint reason)
    {
        var kinds = ChangeKinds.None;
        if ((reason & FileCreate) != 0) kinds |= ChangeKinds.Created;
        if ((reason & Writes) != 0) kinds |= ChangeKinds.Written;
        if ((reason & Renames) != 0) kinds |= ChangeKinds.Renamed;
        if ((reason & FileDelete) != 0) kinds |= ChangeKinds.Deleted;
        if ((reason & Other) != 0) kinds |= ChangeKinds.Attributes;
        return kinds;
    }

    /// <summary>"created, written, deleted" and so on, in a fixed order; "closed" when only the close bit is set.</summary>
    public static string Words(ChangeKinds kinds)
    {
        if (kinds == ChangeKinds.None) return "closed";
        var words = new List<string>(5);
        if (kinds.HasFlag(ChangeKinds.Created)) words.Add("created");
        if (kinds.HasFlag(ChangeKinds.Written)) words.Add("written");
        if (kinds.HasFlag(ChangeKinds.Renamed)) words.Add("renamed");
        if (kinds.HasFlag(ChangeKinds.Deleted)) words.Add("deleted");
        if (kinds.HasFlag(ChangeKinds.Attributes)) words.Add("attributes");
        return string.Join(", ", words);
    }

    public static string Words(uint reason) => Words(Kinds(reason));
}

/// <summary>
/// Reads change journal records out of a buffer (winioctl.h). Both layouts are read:
///
///   USN_RECORD_V2: RecordLength 0, MajorVersion 4, MinorVersion 6, FileReferenceNumber 8 (8 bytes),
///                  ParentFileReferenceNumber 16, Usn 24, TimeStamp 32, Reason 40, SourceInfo 44,
///                  SecurityId 48, FileAttributes 52, FileNameLength 56, FileNameOffset 58, FileName 60.
///   USN_RECORD_V3: RecordLength 0, MajorVersion 4, MinorVersion 6, FileReferenceNumber 8 (16 bytes),
///                  ParentFileReferenceNumber 24 (16), Usn 40, TimeStamp 48, Reason 56, SourceInfo 60,
///                  SecurityId 64, FileAttributes 68, FileNameLength 72, FileNameOffset 74, FileName 76.
///
/// Other versions (4 is a range record) are stepped over by their length. A record whose length is too
/// small for its version, or runs past the buffer, ends the reading: nothing after it is trusted.
/// </summary>
public static class UsnRecords
{
    public const int V2Header = 60, V3Header = 76;

    /// <summary>
    /// Reads what a journal read returned: the USN to continue from (first 8 bytes), then records.
    /// False when there are not even 8 bytes.
    /// </summary>
    public static bool ParseReadOutput(ReadOnlySpan<byte> output, List<UsnRecord> into, out long nextUsn)
    {
        nextUsn = 0;
        if (output.Length < 8) return false;
        nextUsn = BinaryPrimitives.ReadInt64LittleEndian(output);
        Parse(output[8..], into);
        return true;
    }

    /// <summary>Adds the records in <paramref name="records"/> to <paramref name="into"/>; returns how many were added.</summary>
    public static int Parse(ReadOnlySpan<byte> records, List<UsnRecord> into)
    {
        int added = 0, at = 0;
        while (records.Length - at >= 8)
        {
            var r = records[at..];
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(r);
            int major = BinaryPrimitives.ReadUInt16LittleEndian(r[4..]);
            if (length < 8 || length > (uint)r.Length) break;
            if (major == 2)
            {
                if (length < V2Header) break;
                into.Add(new UsnRecord(2,
                    new FileRef(BinaryPrimitives.ReadUInt64LittleEndian(r[8..])),
                    new FileRef(BinaryPrimitives.ReadUInt64LittleEndian(r[16..])),
                    BinaryPrimitives.ReadInt64LittleEndian(r[24..]),
                    BinaryPrimitives.ReadInt64LittleEndian(r[32..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(r[40..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(r[52..])));
                added++;
            }
            else if (major == 3)
            {
                if (length < V3Header) break;
                into.Add(new UsnRecord(3,
                    new FileRef(BinaryPrimitives.ReadUInt64LittleEndian(r[8..]), BinaryPrimitives.ReadUInt64LittleEndian(r[16..])),
                    new FileRef(BinaryPrimitives.ReadUInt64LittleEndian(r[24..]), BinaryPrimitives.ReadUInt64LittleEndian(r[32..])),
                    BinaryPrimitives.ReadInt64LittleEndian(r[40..]),
                    BinaryPrimitives.ReadInt64LittleEndian(r[48..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(r[56..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(r[68..])));
                added++;
            }
            at += (int)length;
        }
        return added;
    }
}
