using System.Buffers.Binary;
using System.Text;

namespace DevStorage.Core.Scanning;

/// <summary>Where a volume's change journal stands (USN_JOURNAL_DATA).</summary>
/// <param name="JournalId">Changes when the journal is deleted and made again: records from an earlier journal cannot be applied.</param>
/// <param name="FirstUsn">The oldest record still kept. Anything earlier has been overwritten.</param>
/// <param name="NextUsn">Where the next record will be written: the position a snapshot taken now should remember.</param>
public sealed record UsnJournalInfo(ulong JournalId, long FirstUsn, long NextUsn, long LowestValidUsn, long MaxUsn, long MaximumSize)
{
    /// <summary>Reads USN_JOURNAL_DATA_V0 (56 bytes); later versions only add fields after it. Null when too short.</summary>
    public static UsnJournalInfo? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 56) return null;
        return new UsnJournalInfo(
            BinaryPrimitives.ReadUInt64LittleEndian(data),
            BinaryPrimitives.ReadInt64LittleEndian(data[8..]),
            BinaryPrimitives.ReadInt64LittleEndian(data[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(data[24..]),
            BinaryPrimitives.ReadInt64LittleEndian(data[32..]),
            BinaryPrimitives.ReadInt64LittleEndian(data[40..]));
    }
}

/// <summary>One change the journal recorded, reduced to what a rescan needs.</summary>
/// <param name="FileRecord">The MFT record number of the file or folder that changed (the low 48 bits of its reference).</param>
/// <param name="ParentRecord">Its parent folder's record number at the time; -1 when the record carries none (version 4).</param>
/// <param name="Usn">This record's own position.</param>
/// <param name="Reason">USN_REASON_* bits.</param>
/// <param name="Name">The file's name at the time; empty for version 4 records, which carry none.</param>
public readonly record struct UsnRecord(int Version, long FileRecord, long ParentRecord, long Usn, uint Reason, string Name);

/// <summary>
/// Turns the bytes FSCTL_READ_USN_JOURNAL returns into records. Pure: no handle, no disk.
///
/// The three record layouts in use are read; anything else (an unknown version, a length that
/// runs past the buffer, a name that does not fit) ends the parse at that record rather than
/// guessing, because a wrong record number would re-read the wrong file.
/// </summary>
public static class UsnJournalParser
{
    /// <summary>The 48-bit record number inside a 64-bit file reference (the top 16 bits are a reuse counter).</summary>
    private const long RecordMask = 0xFFFFFFFFFFFF;

    /// <summary>
    /// Parses a read buffer: the first eight bytes are the USN to continue from, then records
    /// back to back, each padded to eight bytes. Returns the continuation USN and every record
    /// understood.
    /// </summary>
    public static (long NextUsn, List<UsnRecord> Records) ParseBuffer(ReadOnlySpan<byte> buffer)
    {
        var records = new List<UsnRecord>();
        if (buffer.Length < 8) return (0, records);
        var next = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        var at = 8;
        while (at + 8 <= buffer.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer[at..]);
            if (length < 8 || at + length > buffer.Length) break;
            if (TryParseRecord(buffer.Slice(at, length), out var record)) records.Add(record);
            else if (!IsKnownVersion(buffer.Slice(at, length))) break;   // an unknown layout: nothing after it can be trusted
            at += (length + 7) & ~7;
        }
        return (next, records);
    }

    private static bool IsKnownVersion(ReadOnlySpan<byte> record) =>
        record.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) is 2 or 3 or 4;

    /// <summary>
    /// One record (USN_RECORD_V2, V3 or V4), whose first four bytes are its length. False when the
    /// bytes do not hold a complete record of a known version.
    /// </summary>
    public static bool TryParseRecord(ReadOnlySpan<byte> record, out UsnRecord parsed)
    {
        parsed = default;
        if (record.Length < 8) return false;
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(record);
        if (length < 8 || length > record.Length) return false;
        record = record[..length];
        int major = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);

        switch (major)
        {
            case 2:
            {
                // FileReferenceNumber 8, ParentFileReferenceNumber 16, Usn 24, TimeStamp 32, Reason 40,
                // SourceInfo 44, SecurityId 48, FileAttributes 52, FileNameLength 56, FileNameOffset 58.
                if (length < 60) return false;
                var file = BinaryPrimitives.ReadInt64LittleEndian(record[8..]) & RecordMask;
                var parent = BinaryPrimitives.ReadInt64LittleEndian(record[16..]) & RecordMask;
                var usn = BinaryPrimitives.ReadInt64LittleEndian(record[24..]);
                var reason = BinaryPrimitives.ReadUInt32LittleEndian(record[40..]);
                if (!TryName(record, 56, 58, out var name)) return false;
                parsed = new UsnRecord(2, file, parent, usn, reason, name);
                return true;
            }
            case 3:
            {
                // 128-bit references: FileReferenceNumber 8, ParentFileReferenceNumber 24, Usn 40, TimeStamp 48,
                // Reason 56, SourceInfo 60, SecurityId 64, FileAttributes 68, FileNameLength 72, FileNameOffset 74.
                // On NTFS the low 64 bits hold the ordinary reference; the high 64 are zero.
                if (length < 76) return false;
                var file = BinaryPrimitives.ReadInt64LittleEndian(record[8..]) & RecordMask;
                var parent = BinaryPrimitives.ReadInt64LittleEndian(record[24..]) & RecordMask;
                var usn = BinaryPrimitives.ReadInt64LittleEndian(record[40..]);
                var reason = BinaryPrimitives.ReadUInt32LittleEndian(record[56..]);
                if (!TryName(record, 72, 74, out var name)) return false;
                parsed = new UsnRecord(3, file, parent, usn, reason, name);
                return true;
            }
            case 4:
            {
                // Range tracking: FileReferenceNumber 8, ParentFileReferenceNumber 24, Usn 40, Reason 48,
                // SourceInfo 52, RemainingExtents 56, NumberOfExtents 60, ExtentSize 62, then extents. No name.
                if (length < 64) return false;
                var file = BinaryPrimitives.ReadInt64LittleEndian(record[8..]) & RecordMask;
                var parent = BinaryPrimitives.ReadInt64LittleEndian(record[24..]) & RecordMask;
                var usn = BinaryPrimitives.ReadInt64LittleEndian(record[40..]);
                var reason = BinaryPrimitives.ReadUInt32LittleEndian(record[48..]);
                parsed = new UsnRecord(4, file, parent, usn, reason, "");
                return true;
            }
            default:
                return false;
        }
    }

    private static bool TryName(ReadOnlySpan<byte> record, int lengthAt, int offsetAt, out string name)
    {
        name = "";
        int bytes = BinaryPrimitives.ReadUInt16LittleEndian(record[lengthAt..]);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(record[offsetAt..]);
        if ((bytes & 1) != 0 || offset + bytes > record.Length) return false;
        name = Encoding.Unicode.GetString(record.Slice(offset, bytes));
        return true;
    }
}

/// <summary>GetLastError values that mean "the journal cannot answer", each handled by a full scan.</summary>
internal static class JournalErrors
{
    public const int AccessDenied = 5;
    public const int InvalidFunction = 1;          // not NTFS, or the volume has no journal support
    public const int InvalidParameter = 87;        // a USN outside the journal, or a journal ID from an earlier journal
    public const int JournalDeleteInProgress = 1178;
    public const int JournalNotActive = 1179;
    public const int JournalEntryDeleted = 1181;   // the start USN has been overwritten: the journal wrapped
}

/// <summary>Why a snapshot could, or could not, be brought up to date from the journal.</summary>
public enum SnapshotVerdict
{
    /// <summary>The journal still holds every change since the snapshot: apply them.</summary>
    Incremental,
    /// <summary>There is no snapshot of this volume yet.</summary>
    NoSnapshot,
    /// <summary>The snapshot is of a different volume (the drive letter now holds another disk).</summary>
    DifferentVolume,
    /// <summary>The journal has no position to give (not NTFS, journal off, or it is being deleted).</summary>
    NoJournal,
    /// <summary>The journal was deleted and made again since the snapshot: its records do not continue ours.</summary>
    JournalReset,
    /// <summary>The journal has overwritten the records between the snapshot and now (it wrapped).</summary>
    JournalWrapped,
    /// <summary>The snapshot claims a position past the journal's end: it cannot be from this journal.</summary>
    SnapshotAhead
}

/// <summary>
/// Decides whether a saved snapshot can be brought up to date, from the journal's answer alone.
/// Pure, so the fallbacks are tested without a disk. Every verdict but <see cref="SnapshotVerdict.Incremental"/>
/// means a full scan.
/// </summary>
public static class SnapshotFreshness
{
    public static SnapshotVerdict Decide(ulong? snapshotJournalId, long snapshotUsn, long? snapshotVolumeSerial, long volumeSerial, UsnJournalInfo? journal)
    {
        if (snapshotJournalId is null) return SnapshotVerdict.NoSnapshot;
        if (snapshotVolumeSerial != volumeSerial) return SnapshotVerdict.DifferentVolume;
        if (journal is null) return SnapshotVerdict.NoJournal;
        if (journal.JournalId != snapshotJournalId) return SnapshotVerdict.JournalReset;
        if (snapshotUsn < journal.FirstUsn || snapshotUsn < journal.LowestValidUsn) return SnapshotVerdict.JournalWrapped;
        if (snapshotUsn > journal.NextUsn) return SnapshotVerdict.SnapshotAhead;
        return SnapshotVerdict.Incremental;
    }

    /// <summary>The verdict for a read that the journal itself refused, by its error code.</summary>
    public static SnapshotVerdict FromReadError(int error) => error switch
    {
        JournalErrors.JournalEntryDeleted => SnapshotVerdict.JournalWrapped,
        JournalErrors.InvalidParameter => SnapshotVerdict.JournalReset,
        _ => SnapshotVerdict.NoJournal   // not active, being deleted, not NTFS, or anything else the journal refuses
    };
}
