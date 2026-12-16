using System.Buffers.Binary;
using System.Text;

namespace DevStorage.Core.Scanning;

/// <summary>
/// Maps a whole NTFS volume in seconds by reading its Master File Table once, the way WizTree
/// does, instead of listing every folder. Read-only: the volume is opened for reading and
/// nothing is ever written. Needs administrator rights to open the raw volume; callers fall
/// back to <see cref="FolderTreeBuilder"/> without them.
///
/// The table is a flat list of 1 KB file records. Each in-use record gives a name and a parent
/// (from $FILE_NAME), a size (from the unnamed $DATA stream) and attributes (from
/// $STANDARD_INFORMATION). Sizes are file lengths, as Explorer's Size column and the folder walk
/// report; cloud-only placeholders count as 0; links and junctions are not followed, but
/// compressed system files and OneDrive files (also reparse points) are counted; a file with
/// several hard links is counted once (a folder walk counts each link, overstating Windows);
/// alternate data streams (named $DATA) are not counted, as the walk's file length leaves them
/// out too; NTFS's own metadata files are left out, as a folder listing never shows them.
///
/// The flat table (<see cref="MftIndex"/>) can be kept as a snapshot with the change journal's
/// position. <see cref="MapFast"/> then brings it up to date by re-reading only the records the
/// journal says changed (docs/design/ntfs-fast-scan.md), and falls back to reading the whole
/// table whenever the journal cannot vouch for every change in between.
/// </summary>
public static class MftReader
{
    private const int RootRecord = 5;
    private const int ExtendRecord = 11;
    private const int FirstUserRecord = 16;

    private const uint AttrStandardInformation = 0x10;
    private const uint AttrAttributeList = 0x20;
    private const uint AttrFileName = 0x30;
    private const uint AttrData = 0x80;
    private const uint AttrReparsePoint = 0xC0;

    /// <summary>Reparse tags with this bit are links to somewhere else (junctions, symbolic links,
    /// mount points): not followed. Other tags (compressed system files, OneDrive files) hold real data here.</summary>
    private const uint NameSurrogateBit = 0x20000000;

    /// <summary>IO_REPARSE_TAG_CLOUD and its variants (0x9000x01A): files kept by OneDrive and other sync apps.</summary>
    private const uint CloudFilesTag = 0x9000001A;
    private const uint AttrEnd = 0xFFFFFFFF;

    /// <summary>
    /// Past this share of the table, re-reading changed records one by one costs more than reading the
    /// whole table in large sequential pieces, so the incremental path gives way to a full read.
    /// </summary>
    internal const double MaxIncrementalShare = 0.25;

    /// <summary>
    /// Maps the volume a path is on from its raw device, and returns the part under that path
    /// (the whole drive for "C:\", or one folder such as "C:\Program Files").
    /// </summary>
    public static FolderTree Map(string path, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        var letter = Path.GetPathRoot(full)!.TrimEnd('\\');
        using var volume = new FileStream(@"\\.\" + letter, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
        var tree = Map(volume, letter + @"\", ct);
        return Under(tree, full, letter);
    }

    private static FolderTree Under(FolderTree tree, string full, string letter)
    {
        var rest = full[(letter.Length)..].Trim('\\');
        return rest.Length == 0 ? tree : Subtree(tree, rest) ?? throw new DirectoryNotFoundException(full);
    }

    /// <summary>Where snapshots are kept unless a caller says otherwise: one file per drive letter.</summary>
    public static string DefaultSnapshotFolder => Path.Combine(AppPaths.DataDirectory, "mft-snapshots");

    /// <summary>
    /// The fast map with its snapshot: when the volume's snapshot is still covered by the change
    /// journal, only the changed records are re-read; otherwise the whole table is read. Either way
    /// the snapshot is written for next time (best effort: a snapshot that cannot be saved is reported,
    /// not fatal). Throws <see cref="UnauthorizedAccessException"/> when the volume cannot be opened
    /// for reading (no administrator rights), <see cref="InvalidDataException"/> when it is not NTFS.
    /// </summary>
    public static FastMapResult MapFast(string path, string? snapshotFolder = null, CancellationToken ct = default, int indexFilesUpTo = 0)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The file table can be read on Windows only.");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var full = Path.GetFullPath(path);
        var letter = Path.GetPathRoot(full)!.TrimEnd('\\');
        snapshotFolder ??= DefaultSnapshotFolder;
        var snapshotPath = Path.Combine(snapshotFolder, letter.TrimEnd(':') + ".mftsnap");

        using var handle = NtfsNative.OpenVolume(letter, read: true, out var openError);
        if (handle.IsInvalid)
            throw new UnauthorizedAccessException($"Opening the volume {letter} for reading needs administrator rights (error {openError}).");
        using var volume = new FileStream(handle, FileAccess.Read, 1, isAsync: false);

        // The journal's position is taken before anything is read, so a change made while reading
        // is re-applied next time rather than missed: re-reading a record is harmless.
        var journal = NtfsNative.QueryJournal(handle, out _);
        var geometry = ReadGeometry(volume);

        MftSnapshot? snapshot = null;
        var loading = System.Diagnostics.Stopwatch.StartNew();
        string? note = null;
        if (File.Exists(snapshotPath))
        {
            try { snapshot = MftSnapshot.Load(snapshotPath); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
            {
                note = "The last snapshot could not be read; the whole table was read instead.";
            }
        }
        loading.Stop();

        var verdict = SnapshotFreshness.Decide(snapshot?.JournalId, snapshot?.Usn ?? 0, snapshot?.VolumeSerial, geometry.VolumeSerial, journal);
        int journalRecords = 0, reread = 0;
        MftIndex index;
        var changes = System.Diagnostics.Stopwatch.StartNew();

        if (verdict == SnapshotVerdict.Incremental && snapshot is not null && journal is not null)
        {
            var applied = TryApplyJournal(handle, volume, geometry, snapshot.Index, snapshot.Usn, journal, ct);
            if (applied.Verdict == SnapshotVerdict.Incremental)
            {
                index = snapshot.Index;
                journalRecords = applied.JournalRecords;
                reread = applied.Reread;
            }
            else
            {
                verdict = applied.Verdict;
                index = ReadWholeTable(volume, geometry, ct);
            }
        }
        else
        {
            index = ReadWholeTable(volume, geometry, ct);
        }
        changes.Stop();

        var tree = Build(index, letter + @"\", started);
        var saved = false;
        if (journal is not null)
        {
            try
            {
                Directory.CreateDirectory(snapshotFolder);
                MftSnapshot.Save(new MftSnapshot(geometry.VolumeSerial, journal.JournalId, journal.NextUsn, index), snapshotPath);
                saved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                note = (note is null ? "" : note + " ") + $"The snapshot for next time could not be saved: {ex.Message}";
            }
        }
        else
        {
            note = (note is null ? "" : note + " ") + "This volume has no change journal, so every fast map reads the whole table.";
        }

        return new FastMapResult(Under(tree, full, letter), verdict == SnapshotVerdict.Incremental ? "mft-incremental" : "mft-full",
            verdict, journalRecords, reread, loading.Elapsed, changes.Elapsed, saved, note)
        {
            // The file index, when asked for: the same records, so it is as current as the map.
            Files = indexFilesUpTo > 0 ? FileIndexOf(index, letter + @"\", full, indexFilesUpTo, DateTime.UtcNow, ct) : null
        };
    }

    /// <summary>
    /// Reads every journal record since the snapshot and re-reads each named record from the table.
    /// A verdict other than Incremental says why it gave up (the caller then reads the whole table);
    /// the index is left as it was in that case.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (SnapshotVerdict Verdict, int JournalRecords, int Reread) TryApplyJournal(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle, Stream volume, Geometry geometry, MftIndex index, long fromUsn, UsnJournalInfo journal, CancellationToken ct)
    {
        var touched = new HashSet<int>();
        var buffer = new byte[1 << 20];
        var usn = fromUsn;
        var total = 0;
        var limit = (int)(index.Count * MaxIncrementalShare);
        while (usn < journal.NextUsn)
        {
            ct.ThrowIfCancellationRequested();
            var returned = NtfsNative.ReadJournal(handle, journal.JournalId, usn, buffer, out var error);
            if (returned is null) return (SnapshotFreshness.FromReadError(error), 0, 0);
            var (next, records) = UsnJournalParser.ParseBuffer(buffer.AsSpan(0, returned.Value));
            foreach (var record in records)
            {
                if (record.FileRecord is >= 0 and < int.MaxValue) touched.Add((int)record.FileRecord);
            }
            total += records.Count;
            if (touched.Count > limit) return (SnapshotVerdict.JournalWrapped, total, 0);   // too much changed: a full read is cheaper
            if (next <= usn) break;   // nothing more, or the journal did not move
            usn = next;
        }

        // The table may have grown since the snapshot; records past its end are new files.
        var count = (int)(geometry.MftBytes / geometry.RecordSize);
        if (count > index.Count) index.Resize(count);

        var reread = 0;
        foreach (var i in touched)
        {
            ct.ThrowIfCancellationRequested();
            if (i >= index.Count) continue;
            RereadRecord(volume, geometry, index, i);
            reread++;
        }
        return (SnapshotVerdict.Incremental, total, reread);
    }

    /// <summary>
    /// Replaces what the table says about one record: cleared, then parsed again from the volume together
    /// with any extension records its attribute list names (a fragmented file's size can live in one).
    /// A record no longer in use stays cleared, which is how a deleted file leaves the map.
    /// </summary>
    internal static void RereadRecord(Stream volume, Geometry geometry, MftIndex index, int i)
    {
        index.Clear(i);
        var record = ReadRecord(volume, geometry.Runs, i, geometry.ClusterSize, geometry.RecordSize);
        if (record is null) return;
        Parse(record, i, geometry.BytesPerSector, index);   // also undoes the torn-write protection in place
        if (!index.InUse[i]) return;

        foreach (var extension in ExtensionRecords(record, i))
        {
            if (extension < 0 || extension >= index.Count || extension == i) continue;
            var bytes = ReadRecord(volume, geometry.Runs, extension, geometry.ClusterSize, geometry.RecordSize);
            if (bytes is not null) Parse(bytes, extension, geometry.BytesPerSector, index);
        }
    }

    /// <summary>The record numbers a (fixed-up) base record's resident $ATTRIBUTE_LIST points at, other than itself.</summary>
    internal static IEnumerable<int> ExtensionRecords(byte[] record, int self)
    {
        var list = FindAttribute(record, AttrAttributeList);
        if (list.IsEmpty || list[8] != 0) yield break;   // a non-resident list (very rare) is left to the full read
        var entries = Resident(list).ToArray();
        var seen = new HashSet<int>();
        for (int at = 0; at + 0x1A <= entries.Length;)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(at + 4));
            if (length < 0x1A) break;
            var recordNo = BinaryPrimitives.ReadInt64LittleEndian(entries.AsSpan(at + 0x10)) & 0xFFFFFFFFFFFF;
            if (recordNo != self && recordNo < int.MaxValue && seen.Add((int)recordNo)) yield return (int)recordNo;
            at += length;
        }
    }

    /// <summary>The folder at a relative path, as its own tree (names compared as Windows does).</summary>
    internal static FolderTree? Subtree(FolderTree tree, string relative)
    {
        var node = tree.Root;
        foreach (var part in relative.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return null;
        }
        long folders = 0;
        var stack = new Stack<FolderNode>([node]);
        while (stack.Count > 0) { var n = stack.Pop(); folders++; foreach (var c in n.Children) stack.Push(c); }
        return new FolderTree(node, folders, 0, tree.Elapsed);
    }

    /// <summary>
    /// Maps from a stream positioned anywhere over the raw volume (a volume handle, or a test
    /// image). Reads are made in whole sectors, as a raw volume requires.
    /// </summary>
    public static FolderTree Map(Stream volume, string rootName, CancellationToken ct = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var geometry = ReadGeometry(volume);
        return Build(ReadWholeTable(volume, geometry, ct), rootName, started);
    }

    /// <summary>As <see cref="Map(Stream, string, CancellationToken)"/>, also returning the flat table (for snapshot tests).</summary>
    internal static (FolderTree Tree, MftIndex Index, Geometry Geometry) MapWithIndex(Stream volume, string rootName, CancellationToken ct = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var geometry = ReadGeometry(volume);
        var index = ReadWholeTable(volume, geometry, ct);
        return (Build(index, rootName, started), index, geometry);
    }

    /// <summary>Where the table lies on the volume, from the boot sector and record 0.</summary>
    internal sealed record Geometry(int BytesPerSector, long ClusterSize, int RecordSize, long MftBytes, List<(long Lcn, long Clusters)> Runs, long VolumeSerial);

    internal static Geometry ReadGeometry(Stream volume)
    {
        var boot = ReadAt(volume, 0, 512);
        if (Encoding.ASCII.GetString(boot, 3, 8) != "NTFS    ") throw new InvalidDataException("Not an NTFS volume.");
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(0x0B));
        int sectorsPerCluster = boot[0x0D] <= 0x80 ? boot[0x0D] : 1 << (256 - boot[0x0D]);
        long clusterSize = (long)bytesPerSector * sectorsPerCluster;
        long mftCluster = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x30));
        var perRecord = (sbyte)boot[0x40];
        int recordSize = perRecord > 0 ? (int)(perRecord * clusterSize) : 1 << -perRecord;
        long serial = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x48));

        // Record 0 is the MFT itself; its $DATA runs say where the rest of the table lies.
        var first = ReadAt(volume, mftCluster * clusterSize, recordSize);
        if (!Fixup(first, bytesPerSector)) throw new InvalidDataException("The first MFT record is damaged.");
        var runs = DataRuns(first) ?? throw new InvalidDataException("The MFT has no data runs.");
        long mftBytes = MftLength(first);

        // On a busy drive the table is in many pieces, and the list of pieces overflows from
        // record 0 into other records named by its $ATTRIBUTE_LIST. Without them, whole stretches
        // of the table (and the files they describe) would be missed.
        if (runs.Sum(r => r.Clusters) * clusterSize < mftBytes)
            runs = AllMftRuns(volume, first, runs, clusterSize, recordSize, bytesPerSector);
        if (runs.Sum(r => r.Clusters) * clusterSize < mftBytes)
            throw new InvalidDataException("Could not find every piece of the MFT.");

        return new Geometry(bytesPerSector, clusterSize, recordSize, mftBytes, runs, serial);
    }

    private static MftIndex ReadWholeTable(Stream volume, Geometry g, CancellationToken ct)
    {
        var records = new MftIndex((int)(g.MftBytes / g.RecordSize));
        // The table is cut into 4 MB pieces read several at a time: an SSD answers one read at a
        // time far below its speed, and each piece is parsed by whichever core read it.
        var pieces = new List<(long Offset, int Length, long FirstRecord)>();
        long recordIndex = 0;
        const int chunk = 4 << 20;
        foreach (var (lcn, clusters) in g.Runs)
        {
            long runBytes = clusters * g.ClusterSize;
            if (lcn < 0) { recordIndex += runBytes / g.RecordSize; continue; }   // a sparse piece: no records, but numbering goes on
            for (long offset = 0; offset < runBytes && recordIndex * g.RecordSize < g.MftBytes; offset += chunk)
            {
                int length = (int)Math.Min(chunk, runBytes - offset);
                pieces.Add((lcn * g.ClusterSize + offset, length, recordIndex));
                recordIndex += length / g.RecordSize;
            }
        }

        // Extension records add to their base record, which another core may be filling: they
        // are kept aside and added once every piece is done.
        var extensions = new System.Collections.Concurrent.ConcurrentQueue<(byte[] Record, int Index)>();
        var handle = (volume as FileStream)?.SafeFileHandle;
        var gate = new object();
        Parallel.ForEach(pieces, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct }, piece =>
        {
            byte[] buffer;
            if (handle is not null) buffer = ReadAt(handle, piece.Offset, piece.Length);
            else lock (gate) buffer = ReadAt(volume, piece.Offset, piece.Length);
            long index = piece.FirstRecord;
            for (int at = 0; at + g.RecordSize <= piece.Length && index * g.RecordSize < g.MftBytes; at += g.RecordSize, index++)
            {
                var record = buffer.AsSpan(at, g.RecordSize);
                if (record.Length > 0x28 && BinaryPrimitives.ReadInt64LittleEndian(record[0x20..]) != 0)
                    extensions.Enqueue((record.ToArray(), (int)index));
                else
                    Parse(record, (int)index, g.BytesPerSector, records);
            }
        });
        foreach (var (record, index) in extensions)
            Parse(record, index, g.BytesPerSector, records);
        return records;
    }

    /// <summary>Parses one raw record into the index. Internal for tests of single-record re-reads.</summary>
    internal static void Parse(Span<byte> record, int index, int bytesPerSector, MftIndex r)
    {
        if (index >= r.Count) return;
        if (record[0] != (byte)'F' || record[1] != (byte)'I' || record[2] != (byte)'L' || record[3] != (byte)'E') return;
        if (!Fixup(record, bytesPerSector)) return;

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(record[0x16..]);
        if ((flags & 0x01) == 0) return;   // not in use
        // An extension record holds overflow attributes of its base record: credit them there.
        var baseRef = (int)(BinaryPrimitives.ReadInt64LittleEndian(record[0x20..]) & 0xFFFFFFFFFFFF);
        var owner = baseRef != 0 ? baseRef : index;
        if (owner >= r.Count) return;
        if (baseRef == 0)
        {
            r.InUse[owner] = true;
            r.IsDirectory[owner] = (flags & 0x02) != 0;
        }

        int at = BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]);
        while (at + 16 <= record.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(record[at..]);
            if (type == AttrEnd) break;
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(record[(at + 4)..]);
            if (length <= 0 || at + length > record.Length) break;
            var attr = record.Slice(at, length);
            bool nonResident = attr[8] != 0;
            // A damaged record whose attribute is shorter than its own header is not read further.
            if (length < (nonResident ? 0x40 : 0x18)) break;
            int nameLength = attr[9];

            if (!nonResident && type == AttrStandardInformation)
            {
                var content = Resident(attr);
                if (content.Length >= 0x24)
                {
                    var fileAttributes = BinaryPrimitives.ReadUInt32LittleEndian(content[0x20..]);
                    if (CloudPlaceholder.IsCloudOnly((FileAttributes)fileAttributes)) r.CloudOnly[owner] = true;
                    r.Written[owner] = BinaryPrimitives.ReadInt64LittleEndian(content[0x08..]);    // FILETIME, as a folder listing gives it
                    r.Accessed[owner] = BinaryPrimitives.ReadInt64LittleEndian(content[0x18..]);
                }
            }
            else if (!nonResident && type == AttrFileName)
            {
                var content = Resident(attr);
                if (content.Length >= 0x42)
                {
                    var space = content[0x41];
                    // Prefer the long (Win32) name; a DOS 8.3 name only when nothing better exists.
                    // Hard links: the first good name wins, so the file is counted under one parent.
                    if (r.Name[owner] is null || (r.NameSpace[owner] == 2 && space != 2))
                    {
                        int chars = content[0x40];
                        if (0x42 + chars * 2 <= content.Length)
                        {
                            r.Name[owner] = Encoding.Unicode.GetString(content.Slice(0x42, chars * 2));
                            r.NameSpace[owner] = space;
                            r.Parent[owner] = (int)(BinaryPrimitives.ReadInt64LittleEndian(content) & 0xFFFFFFFFFFFF);
                        }
                    }
                }
            }
            else if (!nonResident && type == AttrReparsePoint)
            {
                var content = Resident(attr);
                if (content.Length >= 4)
                {
                    var tag = BinaryPrimitives.ReadUInt32LittleEndian(content);
                    if ((tag & NameSurrogateBit) != 0) r.Skip[owner] = true;
                    if ((tag & 0xFFFF0FFF) == CloudFilesTag) r.CloudTag[owner] = true;
                }
            }
            else if (type == AttrData && nameLength == 0)
            {
                // Only the unnamed stream: a named one is an alternate data stream, which the folder
                // walk's file length leaves out as well.
                if (!nonResident) r.Size[owner] = Resident(attr).Length;
                // The real size is stated only in the segment that starts at virtual cluster 0.
                else if (BinaryPrimitives.ReadInt64LittleEndian(attr[0x10..]) == 0)
                    r.Size[owner] = BinaryPrimitives.ReadInt64LittleEndian(attr[0x30..]);
            }

            at += length;
        }
    }

    private static Span<byte> Resident(Span<byte> attr)
    {
        var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(attr[0x10..]);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(attr[0x14..]);
        return size >= 0 && (long)offset + size <= attr.Length ? attr.Slice(offset, size) : Span<byte>.Empty;
    }

    /// <summary>
    /// Undoes NTFS's torn-write protection: the last two bytes of each sector were replaced by a
    /// sequence number and saved in the update-sequence array. False when they do not match,
    /// meaning the record was half-written and must not be trusted.
    /// </summary>
    private static bool Fixup(Span<byte> record, int bytesPerSector)
    {
        int usaOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[0x04..]);
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(record[0x06..]);
        if (usaCount < 2 || usaOffset + usaCount * 2 > record.Length) return false;
        var sequence = record.Slice(usaOffset, 2);
        for (int i = 1; i < usaCount; i++)
        {
            int end = i * bytesPerSector - 2;
            if (end + 2 > record.Length) break;
            if (record[end] != sequence[0] || record[end + 1] != sequence[1]) return false;
            record[end] = record[usaOffset + i * 2];
            record[end + 1] = record[usaOffset + i * 2 + 1];
        }
        return true;
    }

    private static Span<byte> FindAttribute(Span<byte> record, uint wanted)
    {
        int at = BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]);
        while (at + 16 <= record.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(record[at..]);
            if (type == AttrEnd) break;
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(record[(at + 4)..]);
            if (length <= 0 || at + length > record.Length) break;
            if (type == wanted && record[at + 9] == 0) return record.Slice(at, length);
            at += length;
        }
        return Span<byte>.Empty;
    }

    private static long MftLength(byte[] first)
    {
        var data = FindAttribute(first, AttrData);
        return data.IsEmpty || data[8] == 0 ? 0 : BinaryPrimitives.ReadInt64LittleEndian(data[0x30..]);
    }

    /// <summary>The (cluster, length) runs of a record's unnamed non-resident $DATA attribute.</summary>
    internal static List<(long Lcn, long Clusters)>? DataRuns(byte[] record)
    {
        var data = FindAttribute(record, AttrData);
        return data.IsEmpty || data[8] == 0 ? null : Runs(data);
    }

    /// <summary>
    /// Decodes a non-resident attribute's mapping pairs into (cluster, length) runs. A sparse
    /// run (no cluster offset) is kept, with cluster -1, so positions after it stay right.
    /// </summary>
    internal static List<(long Lcn, long Clusters)> Runs(Span<byte> attr)
    {
        int at = BinaryPrimitives.ReadUInt16LittleEndian(attr[0x20..]);
        var runs = new List<(long, long)>();
        long lcn = 0;
        while (at < attr.Length && attr[at] != 0)
        {
            int lengthBytes = attr[at] & 0x0F, offsetBytes = attr[at] >> 4;
            at++;
            if (lengthBytes == 0 || at + lengthBytes + offsetBytes > attr.Length) break;
            long clusters = ReadSigned(attr.Slice(at, lengthBytes), signed: false);
            at += lengthBytes;
            if (offsetBytes == 0) { runs.Add((-1, clusters)); continue; }
            lcn += ReadSigned(attr.Slice(at, offsetBytes), signed: true);
            at += offsetBytes;
            runs.Add((lcn, clusters));
        }
        return runs;
    }

    /// <summary>
    /// Every run of the MFT when its list of pieces overflowed into other records: the
    /// $ATTRIBUTE_LIST in record 0 names each record holding a later segment of $DATA (by its
    /// starting virtual cluster); each is read and its runs added in order.
    /// </summary>
    private static List<(long Lcn, long Clusters)> AllMftRuns(Stream volume, byte[] first, List<(long Lcn, long Clusters)> known,
        long clusterSize, int recordSize, int bytesPerSector)
    {
        var list = FindAttribute(first, AttrAttributeList);
        if (list.IsEmpty) return known;
        byte[] entries;
        if (list[8] == 0) entries = Resident(list).ToArray();
        else
        {
            // A long list is itself stored elsewhere on the volume.
            var listRuns = Runs(list);
            var size = BinaryPrimitives.ReadInt64LittleEndian(list[0x30..]);
            using var content = new MemoryStream();
            foreach (var (lcn, clusters) in listRuns.Where(r => r.Lcn >= 0))
                content.Write(ReadAt(volume, lcn * clusterSize, (int)(clusters * clusterSize)));
            entries = content.ToArray()[..(int)Math.Min(size, content.Length)];
        }

        var segments = new List<(long StartVcn, List<(long, long)> Runs)> { (0, known) };
        var all = new List<(long, long)>(known);
        for (int at = 0; at + 0x1A <= entries.Length;)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at));
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(at + 4));
            if (length == 0) break;
            int nameLength = entries[at + 6];
            long startVcn = BinaryPrimitives.ReadInt64LittleEndian(entries.AsSpan(at + 8));
            long recordNo = BinaryPrimitives.ReadInt64LittleEndian(entries.AsSpan(at + 0x10)) & 0xFFFFFFFFFFFF;
            if (type == AttrData && nameLength == 0 && recordNo != 0 && startVcn > 0)
            {
                // The extension record lies inside the part of the table already located.
                var record = ReadRecord(volume, all, recordNo, clusterSize, recordSize);
                if (record is not null && Fixup(record, bytesPerSector))
                {
                    var data = FindAttribute(record, AttrData);
                    if (!data.IsEmpty && data[8] != 0 && BinaryPrimitives.ReadInt64LittleEndian(data[0x10..]) == startVcn)
                    {
                        var more = Runs(data);
                        segments.Add((startVcn, more));
                        all.AddRange(more);
                    }
                }
            }
            at += length;
        }
        return segments.OrderBy(s => s.StartVcn).SelectMany(s => s.Runs).ToList();
    }

    /// <summary>One MFT record by number, found through the runs located so far; null if outside them.</summary>
    private static byte[]? ReadRecord(Stream volume, List<(long Lcn, long Clusters)> runs, long recordNo, long clusterSize, int recordSize)
    {
        long byteInMft = recordNo * recordSize, passed = 0;
        foreach (var (lcn, clusters) in runs)
        {
            long runBytes = clusters * clusterSize;
            if (byteInMft < passed + runBytes)
                return lcn < 0 ? null : ReadAt(volume, lcn * clusterSize + (byteInMft - passed), recordSize);
            passed += runBytes;
        }
        return null;
    }

    private static long ReadSigned(Span<byte> bytes, bool signed)
    {
        long value = 0;
        for (int i = bytes.Length - 1; i >= 0; i--) value = (value << 8) | bytes[i];
        if (signed && bytes.Length > 0 && (bytes[^1] & 0x80) != 0) value -= 1L << (bytes.Length * 8);
        return value;
    }

    /// <summary>A positioned read that other threads can make at the same time (whole aligned sectors).</summary>
    private static byte[] ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle handle, long offset, int length)
    {
        const int sector = 4096;
        long alignedStart = offset / sector * sector;
        int lead = (int)(offset - alignedStart);
        int alignedLength = (lead + length + sector - 1) / sector * sector;
        var buffer = new byte[alignedLength];
        int read = 0;
        while (read < alignedLength)
        {
            int n = RandomAccess.Read(handle, buffer.AsSpan(read), alignedStart + read);
            if (n <= 0) break;
            read += n;
        }
        if (lead == 0 && alignedLength == length) return buffer;
        var result = new byte[length];
        Array.Copy(buffer, lead, result, 0, Math.Min(length, Math.Max(0, read - lead)));
        return result;
    }

    /// <summary>Reads whole sectors: a raw volume refuses unaligned reads.</summary>
    private static byte[] ReadAt(Stream volume, long offset, int length)
    {
        const int sector = 4096;
        long alignedStart = offset / sector * sector;
        int lead = (int)(offset - alignedStart);
        int alignedLength = (lead + length + sector - 1) / sector * sector;
        var buffer = new byte[alignedLength];
        volume.Position = alignedStart;
        int read = 0;
        while (read < alignedLength)
        {
            int n = volume.Read(buffer, read, alignedLength - read);
            if (n <= 0) break;
            read += n;
        }
        if (lead == 0 && alignedLength == length) return buffer;
        var result = new byte[length];
        Array.Copy(buffer, lead, result, 0, Math.Min(length, Math.Max(0, read - lead)));
        return result;
    }

    /// <summary>
    /// The map's file index from the flat records: every file below <paramref name="under"/> with its name,
    /// size and dates, by the same rules as <see cref="Build"/> (links skipped, online-only files left out,
    /// a hard-linked file once). Null past <paramref name="maxFiles"/>. Pure: the records are not changed.
    /// </summary>
    internal static Analysis.FileIndex? FileIndexOf(MftIndex r, string rootName, string under, int maxFiles, DateTime builtUtc, CancellationToken ct = default)
    {
        var want = under.TrimEnd('\\');
        var paths = new string?[r.Count];
        var state = new byte[r.Count];   // 0 unknown, 1 has a path, 2 not reachable
        if (r.Count > RootRecord) { paths[RootRecord] = rootName; state[RootRecord] = 1; }

        string? PathOf(int i)
        {
            var chain = new List<int>();
            while (true)
            {
                if (i < 0 || i >= r.Count || state[i] == 2) break;
                if (state[i] == 1) break;
                if (!r.InUse[i] || r.Name[i] is null || i == ExtendRecord || i < FirstUserRecord || r.Skip[i] || !r.IsDirectory[i] || chain.Count > 4096)
                { state[i] = 2; break; }
                chain.Add(i);
                i = r.Parent[i];
            }
            var ok = i >= 0 && i < r.Count && state[i] == 1;
            for (var k = chain.Count - 1; k >= 0; k--)
            {
                var c = chain[k];
                if (ok) { paths[c] = Path.Join(paths[r.Parent[c]], r.Name[c]); state[c] = 1; }
                else state[c] = 2;
            }
            return chain.Count > 0 ? paths[chain[0]] : (ok ? paths[i] : null);
        }

        var builder = new Analysis.FileIndex.Builder(want.EndsWith(':') ? want + @"\" : want, "mft", maxFiles);
        var folderIds = new Dictionary<int, int>();
        for (int i = FirstUserRecord; i < r.Count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!r.InUse[i] || r.Name[i] is null || r.Skip[i] || r.IsDirectory[i]) continue;
            if (r.CloudOnly[i] && r.CloudTag[i]) continue;
            var parent = r.Parent[i];
            if (parent < 0 || parent >= r.Count) continue;
            var folder = PathOf(parent);
            if (folder is null) continue;
            var trimmed = folder.TrimEnd('\\');
            if (!(trimmed.Equals(want, StringComparison.OrdinalIgnoreCase)
                  || trimmed.Length > want.Length && trimmed.StartsWith(want, StringComparison.OrdinalIgnoreCase) && trimmed[want.Length] == '\\'))
                continue;
            if (!folderIds.TryGetValue(parent, out var id)) folderIds[parent] = id = builder.FolderId(folder);
            builder.AddFile(id, new Analysis.FileIndex.Builder.Entry(r.Name[i]!, r.Size[i], Ticks(r.Written[i]), Ticks(r.Accessed[i])));
            if (builder.Overflowed) return null;
        }
        return builder.Build(builtUtc);
    }

    private static long Ticks(long fileTime) =>
        fileTime is > 0 and < 2650467743999999999 ? DateTime.FromFileTimeUtc(fileTime).Ticks : DateTime.FromFileTimeUtc(0).Ticks;

    /// <summary>
    /// The file index of a folder from the drive's saved snapshot, without administrator rights: as current
    /// as the last fast map (<see cref="SnapshotTimeUtc"/>), since bringing it up to date needs the journal.
    /// Null when there is no readable snapshot for that drive, or the drive holds more than <paramref name="maxFiles"/> files.
    /// </summary>
    public static Analysis.FileIndex? FilesFromSnapshot(string folder, string? snapshotFolder = null, int maxFiles = Analysis.FileIndex.DefaultMaxFiles,
        CancellationToken ct = default)
    {
        var path = SnapshotPath(folder, snapshotFolder);
        if (!File.Exists(path)) return null;
        try
        {
            var snapshot = MftSnapshot.Load(path);
            var letter = Path.GetPathRoot(Path.GetFullPath(folder))!.TrimEnd('\\');
            return FileIndexOf(snapshot.Index, letter + @"\", Path.GetFullPath(folder), maxFiles, File.GetLastWriteTimeUtc(path), ct);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The whole drive's map from its saved snapshot, without administrator rights and without reading the drive:
    /// as of the last fast map (<see cref="SnapshotTimeUtc"/>). For a folder, only that folder's part. Null when there
    /// is no readable snapshot, or the folder is not in it (made since), so the caller maps the usual way.
    /// </summary>
    public static FolderTree? TreeFromSnapshot(string folder, string? snapshotFolder = null)
    {
        var path = SnapshotPath(folder, snapshotFolder);
        if (!File.Exists(path)) return null;
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = MftSnapshot.Load(path);
            var full = Path.GetFullPath(folder);
            var root = Path.GetPathRoot(full)!;
            var tree = Build(snapshot.Index, root, started);
            var rest = full[root.Length..].Trim('\\');
            return rest.Length == 0 ? tree : Subtree(tree, rest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>When the drive's snapshot was last written, or null when there is none.</summary>
    public static DateTime? SnapshotTimeUtc(string folder, string? snapshotFolder = null)
    {
        var path = SnapshotPath(folder, snapshotFolder);
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
    }

    private static string SnapshotPath(string folder, string? snapshotFolder) =>
        Path.Combine(snapshotFolder ?? DefaultSnapshotFolder, Path.GetPathRoot(Path.GetFullPath(folder))!.TrimEnd('\\').TrimEnd(':') + ".mftsnap");

    /// <summary>Turns the flat records into the same tree the folder walk builds. Pure: the index is not changed.</summary>
    internal static FolderTree Build(MftIndex r, string rootName, System.Diagnostics.Stopwatch started)
    {
        var nodes = new FolderNode?[r.Count];
        var root = new FolderNode(rootName, null);
        root.Top = root;
        if (r.Count > RootRecord) nodes[RootRecord] = root;

        // A record belongs on the map only if its parent chain reaches the root through folders
        // that are in use, not links, and not NTFS's own $Extend metadata.
        var state = new byte[r.Count];   // 0 unknown, 1 reachable, 2 not
        if (r.Count > RootRecord) state[RootRecord] = 1;
        bool Reachable(int i)
        {
            var path = new List<int>();
            while (true)
            {
                if (i < 0 || i >= r.Count) { foreach (var p in path) state[p] = 2; return false; }
                if (state[i] != 0) { var ok = state[i] == 1; foreach (var p in path) state[p] = (byte)(ok ? 1 : 2); return ok; }
                if (!r.InUse[i] || r.Name[i] is null || i == ExtendRecord || (i < FirstUserRecord && i != RootRecord) || r.Skip[i] || !r.IsDirectory[i])
                { state[i] = 2; foreach (var p in path) state[p] = 2; return false; }
                path.Add(i);
                if (path.Count > 4096) { foreach (var p in path) state[p] = 2; return false; }   // a loop: damaged table
                i = r.Parent[i];
            }
        }

        long folders = 1;
        // Folders first, in an order where each parent exists before its children.
        FolderNode? NodeFor(int i)
        {
            if (nodes[i] is { } existing) return existing;
            if (!Reachable(i)) return null;
            var parent = NodeFor(r.Parent[i]);
            if (parent is null) return null;
            var node = new FolderNode(r.Name[i]!, parent);
            node.Top = parent.Parent is null ? node : parent.Top;
            parent._children.Add(node);
            nodes[i] = node;
            folders++;
            return node;
        }

        for (int i = FirstUserRecord; i < r.Count; i++)
        {
            if (!r.InUse[i] || r.Name[i] is null || r.Skip[i]) continue;
            if (r.IsDirectory[i]) { NodeFor(i); continue; }
            var parent = r.Parent[i] >= 0 && r.Parent[i] < r.Count ? NodeFor(r.Parent[i]) : null;
            if (parent is null) continue;
            // Only a sync app's file with its recall flags is online-only: on disk NTFS also uses those
            // flag bits for other things, which made ordinary Office files count as nothing.
            parent.OwnFilesBytes += r.CloudOnly[i] && r.CloudTag[i] ? 0 : r.Size[i];
            parent.FileCount++;
        }

        FolderTreeBuilder.Total(root);
        return new FolderTree(root, folders, 0, started.Elapsed);   // includes building the tree
    }
}

/// <summary>What each MFT record contributes to the map; arrays indexed by record number.</summary>
internal sealed class MftIndex
{
    public int[] Parent;
    public string?[] Name;
    public byte[] NameSpace;
    public long[] Size;
    public bool[] InUse;
    public bool[] IsDirectory;
    public bool[] Skip;        // a link (junction, symbolic link, mount point)
    public bool[] CloudOnly;   // recall flags set in $STANDARD_INFORMATION
    public bool[] CloudTag;    // a OneDrive (cloud files) reparse point
    public long[] Written;     // last write, FILETIME (0 when not read)
    public long[] Accessed;    // last access, FILETIME

    public MftIndex(int count)
    {
        Written = new long[count];
        Accessed = new long[count];
        Parent = Fill(count, -1);
        Name = new string?[count];
        NameSpace = Fill<byte>(count, 255);
        Size = new long[count];
        InUse = new bool[count];
        IsDirectory = new bool[count];
        Skip = new bool[count];
        CloudOnly = new bool[count];
        CloudTag = new bool[count];
    }

    public int Count => Parent.Length;

    /// <summary>Forgets everything about one record, before it is read again (or because it is gone).</summary>
    public void Clear(int i)
    {
        Parent[i] = -1; Name[i] = null; NameSpace[i] = 255; Size[i] = 0;
        InUse[i] = false; IsDirectory[i] = false; Skip[i] = false; CloudOnly[i] = false; CloudTag[i] = false;
        Written[i] = 0; Accessed[i] = 0;
    }

    /// <summary>Makes room for records added since (the table only grows); existing entries stay.</summary>
    public void Resize(int count)
    {
        if (count <= Count) return;
        var old = Count;
        Array.Resize(ref Parent, count); Array.Fill(Parent, -1, old, count - old);
        Array.Resize(ref Name, count);
        Array.Resize(ref NameSpace, count); Array.Fill(NameSpace, (byte)255, old, count - old);
        Array.Resize(ref Size, count);
        Array.Resize(ref InUse, count);
        Array.Resize(ref IsDirectory, count);
        Array.Resize(ref Skip, count);
        Array.Resize(ref CloudOnly, count);
        Array.Resize(ref CloudTag, count);
        Array.Resize(ref Written, count);
        Array.Resize(ref Accessed, count);
    }

    private static T[] Fill<T>(int n, T value) { var a = new T[n]; Array.Fill(a, value); return a; }
}

/// <summary>
/// The flat table of a volume as last read, with the change journal's position at the time, so the
/// next map re-reads only what changed. Kept on disk (one file per drive letter) as a plain record
/// list; names are stored because a renamed or new folder must be placed by name.
/// </summary>
internal sealed record MftSnapshot(long VolumeSerial, ulong JournalId, long Usn, MftIndex Index)
{
    // 2 adds each record's last-write and last-access dates, so the map's file index can be built from it.
    // A version 1 snapshot is refused as unreadable, so the whole table is read once and saved anew.
    private const string Magic = "MFTSNAP2";

    public static void Save(MftSnapshot s, string path)
    {
        var temp = path + ".tmp";
        using (var stream = new BufferedStream(File.Create(temp), 1 << 20))
        using (var w = new BinaryWriter(stream, Encoding.UTF8))
        {
            w.Write(Magic);
            w.Write(s.VolumeSerial);
            w.Write(s.JournalId);
            w.Write(s.Usn);
            w.Write(s.Index.Count);
            var r = s.Index;
            for (int i = 0; i < r.Count; i++)
            {
                if (!r.InUse[i]) continue;
                w.Write(i);
                w.Write(r.Parent[i]);
                w.Write(r.NameSpace[i]);
                w.Write((byte)((r.IsDirectory[i] ? 1 : 0) | (r.Skip[i] ? 2 : 0) | (r.CloudOnly[i] ? 4 : 0) | (r.CloudTag[i] ? 8 : 0) | (r.Name[i] is null ? 16 : 0)));
                w.Write(r.Size[i]);
                w.Write(r.Written[i]);
                w.Write(r.Accessed[i]);
                w.Write(r.Name[i] ?? "");
            }
            w.Write(-1);
        }
        File.Move(temp, path, overwrite: true);   // never a half-written snapshot under the real name
    }

    public static MftSnapshot Load(string path)
    {
        using var stream = new BufferedStream(OwnDataFile.Open(path), 1 << 20);   // the tool's own file: no user access time to protect
        using var r = new BinaryReader(stream, Encoding.UTF8);
        if (r.ReadString() != Magic) throw new InvalidDataException("Not a file-table snapshot.");
        var serial = r.ReadInt64();
        var journalId = r.ReadUInt64();
        var usn = r.ReadInt64();
        var count = r.ReadInt32();
        if (count is < 0 or > 1 << 28) throw new InvalidDataException("The snapshot's record count is not believable.");
        var index = new MftIndex(count);
        while (true)
        {
            var i = r.ReadInt32();
            if (i == -1) break;
            if (i < 0 || i >= count) throw new InvalidDataException("A snapshot record is out of range.");
            index.Parent[i] = r.ReadInt32();
            index.NameSpace[i] = r.ReadByte();
            var flags = r.ReadByte();
            index.Size[i] = r.ReadInt64();
            index.Written[i] = r.ReadInt64();
            index.Accessed[i] = r.ReadInt64();
            var name = r.ReadString();            index.InUse[i] = true;
            index.IsDirectory[i] = (flags & 1) != 0;
            index.Skip[i] = (flags & 2) != 0;
            index.CloudOnly[i] = (flags & 4) != 0;
            index.CloudTag[i] = (flags & 8) != 0;
            index.Name[i] = (flags & 16) != 0 ? null : name;
        }
        return new MftSnapshot(serial, journalId, usn, index);
    }
}

/// <summary>What a fast map did, besides the map itself.</summary>
/// <param name="Method">"mft-incremental" (only changed records re-read) or "mft-full" (the whole table read).</param>
/// <param name="Verdict">Why the snapshot could or could not be used.</param>
/// <param name="JournalRecords">Change records read from the journal (incremental only).</param>
/// <param name="RecordsReread">Distinct file records read again from the table (incremental only).</param>
/// <param name="SnapshotLoad">Time spent loading the last snapshot.</param>
/// <param name="TableRead">Time spent reading the table: the changed records, or all of it.</param>
/// <param name="SnapshotSaved">Whether a snapshot for next time was written.</param>
/// <param name="Note">Anything the person should know (a snapshot that could not be saved, a volume without a journal).</param>
public sealed record FastMapResult(FolderTree Tree, string Method, SnapshotVerdict Verdict, int JournalRecords, int RecordsReread,
    TimeSpan SnapshotLoad, TimeSpan TableRead, bool SnapshotSaved, string? Note)
{
    /// <summary>Every file of the mapped folder, when asked for and not past the limit; null otherwise.</summary>
    public Analysis.FileIndex? Files { get; init; }
}
