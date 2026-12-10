using System.Buffers.Binary;
using System.Text;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// The change-journal parser and the snapshot decision, on bytes built here. No journal is read:
/// that needs administrator rights, which the test run does not have and must not ask for.
/// </summary>
public sealed class UsnJournalTests
{
    /// <summary>A USN_RECORD_V2 laid out as Windows writes it, padded to eight bytes.</summary>
    internal static byte[] RecordV2(long fileRef, long parentRef, long usn, uint reason, string name)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var length = (60 + nameBytes.Length + 7) & ~7;
        var b = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), 2);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), fileRef);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16), parentRef);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), usn);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), reason);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(56), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(58), 60);
        nameBytes.CopyTo(b, 60);
        return b;
    }

    /// <summary>A USN_RECORD_V3: 128-bit references, name at 76.</summary>
    internal static byte[] RecordV3(long fileRef, long parentRef, long usn, uint reason, string name)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var length = (76 + nameBytes.Length + 7) & ~7;
        var b = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), 3);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), fileRef);     // low 64 bits; the high 64 stay zero on NTFS
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), parentRef);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(40), usn);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(56), reason);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(72), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(74), 76);
        nameBytes.CopyTo(b, 76);
        return b;
    }

    /// <summary>A USN_RECORD_V4 (range tracking): no name, one 16-byte extent.</summary>
    internal static byte[] RecordV4(long fileRef, long parentRef, long usn, uint reason)
    {
        var b = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 80);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), 4);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), fileRef);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), parentRef);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(40), usn);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(48), reason);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(60), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(62), 16);
        return b;
    }

    /// <summary>What FSCTL_READ_USN_JOURNAL returns: the continuation USN, then the records.</summary>
    private static byte[] Buffer(long next, params byte[][] records)
    {
        var all = new byte[8 + records.Sum(r => r.Length)];
        BinaryPrimitives.WriteInt64LittleEndian(all, next);
        var at = 8;
        foreach (var r in records) { r.CopyTo(all, at); at += r.Length; }
        return all;
    }

    private const uint DataExtend = 0x00000002, FileDelete = 0x00000200, Close = 0x80000000;

    [Fact]
    public void Version_2_records_give_the_record_number_without_the_reuse_counter()
    {
        // Record 1234 in its 7th reuse: the top 16 bits hold the sequence number and must be dropped.
        var fileRef = 1234L | (7L << 48);
        var (next, records) = UsnJournalParser.ParseBuffer(Buffer(5000, RecordV2(fileRef, 5, 4096, DataExtend | Close, "notes.txt")));

        Assert.Equal(5000, next);
        var r = Assert.Single(records);
        Assert.Equal((2, 1234L, 5L, 4096L, "notes.txt"), (r.Version, r.FileRecord, r.ParentRecord, r.Usn, r.Name));
        Assert.Equal(DataExtend | Close, r.Reason);
    }

    [Fact]
    public void Version_3_and_4_records_are_read_in_the_same_buffer()
    {
        var buffer = Buffer(9000,
            RecordV3(77 | (2L << 48), 16, 8000, DataExtend, "big.vhdx"),
            RecordV4(77 | (2L << 48), 16, 8080, DataExtend),
            RecordV2(78, 16, 8160, FileDelete | Close, "gone.tmp"));

        var (next, records) = UsnJournalParser.ParseBuffer(buffer);

        Assert.Equal(9000, next);
        Assert.Equal([3, 4, 2], records.Select(r => r.Version));
        Assert.Equal([77L, 77L, 78L], records.Select(r => r.FileRecord));
        Assert.Equal(["big.vhdx", "", "gone.tmp"], records.Select(r => r.Name));
    }

    [Fact]
    public void A_record_of_an_unknown_version_ends_the_parse_rather_than_guessing()
    {
        var odd = RecordV2(50, 5, 100, DataExtend, "x");
        BinaryPrimitives.WriteUInt16LittleEndian(odd.AsSpan(4), 9);
        var (_, records) = UsnJournalParser.ParseBuffer(Buffer(200, RecordV2(40, 5, 90, DataExtend, "ok"), odd, RecordV2(60, 5, 110, DataExtend, "after")));

        Assert.Equal([40L], records.Select(r => r.FileRecord));
    }

    [Fact]
    public void A_truncated_or_overlong_record_is_refused()
    {
        var good = RecordV2(40, 5, 90, DataExtend, "ok");
        Assert.True(UsnJournalParser.TryParseRecord(good, out _));
        Assert.False(UsnJournalParser.TryParseRecord(good.AsSpan(0, 30), out _));          // cut off before the name fields

        var liar = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(liar.AsSpan(56), 500);                     // name longer than the record
        Assert.False(UsnJournalParser.TryParseRecord(liar, out _));

        var (next, none) = UsnJournalParser.ParseBuffer(new byte[4]);                      // not even a continuation USN
        Assert.Equal((0L, 0), (next, none.Count));
    }

    [Fact]
    public void Journal_data_is_read_from_its_fixed_layout()
    {
        var data = new byte[80];
        BinaryPrimitives.WriteUInt64LittleEndian(data, 0x01DA2F31FF1F8E90);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), 0x10C4800000);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), 0x10C6F2A160);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(40), 32 << 20);

        var info = UsnJournalInfo.Parse(data)!;
        Assert.Equal(0x01DA2F31FF1F8E90UL, info.JournalId);
        Assert.Equal(0x10C4800000, info.FirstUsn);
        Assert.Equal(0x10C6F2A160, info.NextUsn);
        Assert.Equal(32 << 20, info.MaximumSize);
        Assert.Null(UsnJournalInfo.Parse(new byte[40]));
    }

    private static readonly UsnJournalInfo Journal = new(JournalId: 42, FirstUsn: 1000, NextUsn: 5000, LowestValidUsn: 0, MaxUsn: long.MaxValue, MaximumSize: 32 << 20);

    [Fact]
    public void A_snapshot_inside_the_journal_is_brought_up_to_date_incrementally()
    {
        Assert.Equal(SnapshotVerdict.Incremental, SnapshotFreshness.Decide(42, 3000, 7, 7, Journal));
        Assert.Equal(SnapshotVerdict.Incremental, SnapshotFreshness.Decide(42, 1000, 7, 7, Journal));   // exactly the oldest kept record
        Assert.Equal(SnapshotVerdict.Incremental, SnapshotFreshness.Decide(42, 5000, 7, 7, Journal));   // nothing changed since
    }

    [Fact]
    public void Every_way_the_journal_cannot_vouch_for_the_snapshot_means_a_full_scan()
    {
        Assert.Equal(SnapshotVerdict.NoSnapshot, SnapshotFreshness.Decide(null, 0, null, 7, Journal));
        Assert.Equal(SnapshotVerdict.DifferentVolume, SnapshotFreshness.Decide(42, 3000, 8, 7, Journal));    // another disk under this letter
        Assert.Equal(SnapshotVerdict.NoJournal, SnapshotFreshness.Decide(42, 3000, 7, 7, null));
        Assert.Equal(SnapshotVerdict.JournalReset, SnapshotFreshness.Decide(43, 3000, 7, 7, Journal));       // deleted and made again
        Assert.Equal(SnapshotVerdict.JournalWrapped, SnapshotFreshness.Decide(42, 999, 7, 7, Journal));      // older records overwritten
        Assert.Equal(SnapshotVerdict.SnapshotAhead, SnapshotFreshness.Decide(42, 5001, 7, 7, Journal));
        Assert.Equal(SnapshotVerdict.JournalWrapped, SnapshotFreshness.Decide(42, 3000, 7, 7, Journal with { LowestValidUsn = 4000 }));
    }

    [Fact]
    public void A_read_the_journal_refuses_is_named_by_its_error()
    {
        Assert.Equal(SnapshotVerdict.JournalWrapped, SnapshotFreshness.FromReadError(1181));   // ERROR_JOURNAL_ENTRY_DELETED
        Assert.Equal(SnapshotVerdict.JournalReset, SnapshotFreshness.FromReadError(87));        // ERROR_INVALID_PARAMETER: another journal ID
        Assert.Equal(SnapshotVerdict.NoJournal, SnapshotFreshness.FromReadError(1179));         // ERROR_JOURNAL_NOT_ACTIVE
        Assert.Equal(SnapshotVerdict.NoJournal, SnapshotFreshness.FromReadError(5));            // access denied: nothing to apply
    }
}
