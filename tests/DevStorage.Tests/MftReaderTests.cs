using System.Buffers.Binary;
using System.Text;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// The MFT reader against a generated NTFS volume image built in memory: a boot sector and a
/// table of file records with exactly the cases found on a real drive. No real disk is read.
/// </summary>
public sealed partial class MftReaderTests
{
    private const int Sector = 512, Cluster = 4096, RecordSize = 1024, Records = 40;
    private const long MftOffset = Cluster;   // the table starts at cluster 1

    private sealed class Rec
    {
        public bool InUse = true, Directory, TornWrite;
        public long BaseRecord;
        public uint SiAttributes;
        public long Written, Accessed;   // FILETIME
        public readonly List<(long Parent, string Name, byte Space)> Names = [];
        public long? ResidentData, NonResidentSize;
        public uint? ReparseTag;
        public byte[]? RawData;   // record 0's mapping pairs
    }

    private static byte[] Attr(uint type, byte[] content)
    {
        var a = new byte[(0x18 + content.Length + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a, type);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x10), (uint)content.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x14), 0x18);
        content.CopyTo(a, 0x18);
        return a;
    }

    private static byte[] NonResidentData(long size, byte[] runs)
    {
        var a = new byte[(0x40 + runs.Length + 1 + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a, 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        a[8] = 1;   // non-resident
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x20), 0x40);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x28), size);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x30), size);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x38), size);
        runs.CopyTo(a, 0x40);
        return a;
    }

    private static byte[] Record(Rec r)
    {
        var b = new byte[RecordSize];
        Encoding.ASCII.GetBytes("FILE").CopyTo(b, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x04), 0x30);   // update sequence array
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x06), 3);      // 1 + one per sector
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x14), 0x38);   // first attribute
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x16), (ushort)((r.InUse ? 1 : 0) | (r.Directory ? 2 : 0)));
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x20), r.BaseRecord);

        var attrs = new List<byte[]>();
        var si = new byte[0x48];
        BinaryPrimitives.WriteUInt32LittleEndian(si.AsSpan(0x20), r.SiAttributes);
        BinaryPrimitives.WriteInt64LittleEndian(si.AsSpan(0x08), r.Written);
        BinaryPrimitives.WriteInt64LittleEndian(si.AsSpan(0x18), r.Accessed);
        attrs.Add(Attr(0x10, si));
        foreach (var (parent, name, space) in r.Names)
        {
            var fn = new byte[0x42 + name.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(fn, parent);
            fn[0x40] = (byte)name.Length;
            fn[0x41] = space;
            Encoding.Unicode.GetBytes(name).CopyTo(fn, 0x42);
            attrs.Add(Attr(0x30, fn));
        }
        if (r.ReparseTag is { } tag) { var c = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(c, tag); attrs.Add(Attr(0xC0, c)); }
        if (r.ResidentData is { } small) attrs.Add(Attr(0x80, new byte[small]));
        if (r.NonResidentSize is { } big) attrs.Add(NonResidentData(big, r.RawData ?? [0x11, 0x01, 0x30, 0x00]));

        int at = 0x38;
        foreach (var a in attrs) { a.CopyTo(b, at); at += a.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), 0xFFFFFFFF);

        // Torn-write protection: each sector's last two bytes move into the array.
        const ushort usn = 0x0007;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x30), usn);
        for (int s = 1; s <= 2; s++)
        {
            int end = s * Sector - 2;
            b[0x30 + s * 2] = b[end];
            b[0x30 + s * 2 + 1] = b[end + 1];
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(end), (ushort)(r.TornWrite && s == 2 ? 0x0009 : usn));
        }
        return b;
    }

    private static byte[] VolumeImage(Dictionary<int, Rec> records)
    {
        var image = new byte[Cluster * 16];
        Encoding.ASCII.GetBytes("NTFS    ").CopyTo(image, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x0B), Sector);
        image[0x0D] = Cluster / Sector;
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(0x30), MftOffset / Cluster);
        image[0x40] = 0xF6;   // -10: records of 2^10 bytes
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(0x48), 0x5EA1);   // volume serial

        // Record 0, the table itself: one run, 10 clusters from cluster 1.
        records[0] = new Rec { NonResidentSize = Records * RecordSize, RawData = [0x11, 10, 1, 0x00] };
        foreach (var (i, r) in records) Record(r).CopyTo(image, MftOffset + i * RecordSize);
        return image;
    }

    private static MemoryStream Volume(Dictionary<int, Rec> records) => new(VolumeImage(records));

    /// <summary>Overwrites one record in the image, as NTFS does when a file changes; an absent record is wiped.</summary>
    private static void Rewrite(byte[] image, int index, Rec? record)
    {
        var bytes = record is null ? new byte[RecordSize] : Record(record);
        bytes.CopyTo(image, MftOffset + index * RecordSize);
    }

    private static Dictionary<int, Rec> Sample() => new()
    {
        [5] = new Rec { Directory = true, Names = { (5, ".", 3) } },
        [16] = new Rec { Directory = true, Names = { (5, "Projects", 1) } },
        [17] = new Rec { Names = { (16, "a.bin", 1) }, NonResidentSize = 5000, Written = 133_000_000_000_000_000, Accessed = 134_000_000_000_000_000 },
        [18] = new Rec { Names = { (16, "small.txt", 1) }, ResidentData = 100 },
        // A hard link: two names in two folders, counted once, under its first name.
        [19] = new Rec { Names = { (16, "hard.bin", 1), (20, "hard2.bin", 1) }, ResidentData = 10 },
        [20] = new Rec { Directory = true, Names = { (5, "Other", 1) } },
        // Online-only OneDrive file: recall flag and cloud tag, so 0 bytes here.
        [21] = new Rec { Names = { (20, "cloud.docx", 1) }, NonResidentSize = 9000, SiAttributes = 0x400000, ReparseTag = 0x9000101A },
        // The same flag bit without a cloud tag (seen on Office files): counted in full.
        [22] = new Rec { Names = { (20, "office.dll", 1) }, NonResidentSize = 7000, SiAttributes = 0x400000 },
        // A junction (name-surrogate tag): not followed, nothing beneath it counted.
        [23] = new Rec { Directory = true, Names = { (5, "Link", 1) }, ReparseTag = 0xA0000003 },
        [24] = new Rec { Names = { (23, "behind-link.bin", 1) }, NonResidentSize = 1000 },
        // A compressed system file (WOF tag, not a link): counted.
        [25] = new Rec { Names = { (16, "LONGNA~1.TXT", 2), (16, "long name.txt", 1) }, ResidentData = 10, ReparseTag = 0x80000017 },
        // A big fragmented file: its size lives in an extension record.
        [26] = new Rec { BaseRecord = 27, NonResidentSize = 123456 },
        [27] = new Rec { Names = { (16, "big.vhdx", 1) } },
        // Deleted, and half-written: neither counted.
        [28] = new Rec { InUse = false, Names = { (16, "deleted.bin", 1) }, ResidentData = 99 },
        [29] = new Rec { TornWrite = true, Names = { (16, "torn.bin", 1) }, ResidentData = 55 },
    };

    [Fact]
    public void Maps_a_volume_from_its_file_table_with_every_real_world_case()
    {
        var tree = MftReader.Map(Volume(Sample()), @"X:\");

        var root = tree.Root;
        Assert.Equal(["Projects", "Other"], root.Children.Select(c => c.Name));   // largest first; the junction left out
        var projects = root.Children[0];
        Assert.Equal(5000 + 100 + 10 + 10 + 123456, projects.Bytes);
        Assert.Equal(5, projects.FileCount);   // a, small, hard (once), long name, big
        var other = root.Children[1];
        Assert.Equal(7000, other.Bytes);       // office.dll counted, cloud.docx online-only
        Assert.Equal(2, other.FileCount);
        Assert.Equal(projects.Bytes + other.Bytes, root.Bytes);
        Assert.Equal(3, tree.FolderCount);
    }

    [Fact]
    public void A_folder_inside_the_volume_can_be_returned_on_its_own()
    {
        var tree = MftReader.Map(Volume(Sample()), @"X:\");
        var sub = MftReader.Subtree(tree, "Other");
        Assert.NotNull(sub);
        Assert.Equal(7000, sub!.Root.Bytes);
        Assert.Null(MftReader.Subtree(tree, @"Projects\nope"));
    }

    [Fact]
    public void Mapping_pairs_decode_with_negative_offsets_and_sparse_runs()
    {
        // 0x21: 1-byte length, 2-byte offset. Runs: 16 clusters at 0x1000; sparse 4; 8 clusters at 0x1000 - 0x10.
        byte[] runs = [0x21, 0x10, 0x00, 0x10, 0x01, 0x04, 0x11, 0x08, 0xF0, 0x00];
        var attr = new byte[0x40 + runs.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(attr.AsSpan(0x20), 0x40);
        runs.CopyTo(attr, 0x40);
        Assert.Equal([(0x1000L, 16L), (-1L, 4L), (0x1000L - 0x10, 8L)], MftReader.Runs(attr));
    }

    [Fact]
    public void A_volume_that_is_not_NTFS_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => MftReader.Map(new MemoryStream(new byte[Cluster * 2]), @"X:\"));
    }

    [Fact]
    public void Two_names_for_one_record_count_the_file_once_under_its_first_name()
    {
        var records = Sample();
        // A 4000-byte file linked into both folders: one record, two $FILE_NAME attributes.
        records[30] = new Rec { Names = { (16, "shared.bin", 1), (20, "shared-too.bin", 1) }, NonResidentSize = 4000 };
        var tree = MftReader.Map(Volume(records), @"X:\");

        var projects = tree.Root.Children.Single(c => c.Name == "Projects");
        var other = tree.Root.Children.Single(c => c.Name == "Other");
        Assert.Equal(5000 + 100 + 10 + 10 + 123456 + 4000, projects.Bytes);
        Assert.Equal(7000, other.Bytes);
        Assert.Equal(projects.Bytes + other.Bytes, tree.Root.Bytes);   // 4000 once, not twice
    }

    [Fact]
    public void A_named_data_stream_is_not_counted_as_the_folder_walk_leaves_it_out_too()
    {
        var records = Sample();
        var withStream = new Rec { Names = { (20, "photo.jpg", 1) }, NonResidentSize = 2000 };
        records[31] = withStream;
        var image = VolumeImage(records);
        // Add a named $DATA attribute (Zone.Identifier) of 300 bytes to that record, after the unnamed one.
        var record = Record(withStream);
        int end = Array.IndexOf(record, (byte)0xFF, 0x38);
        while (BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(end)) != 0xFFFFFFFF) end = Array.IndexOf(record, (byte)0xFF, end + 1);
        var ads = NamedStream("Zone.Identifier", 300);
        ads.CopyTo(record, end);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(end + ads.Length), 0xFFFFFFFF);
        Refix(record);
        record.CopyTo(image, MftOffset + 31 * RecordSize);

        var tree = MftReader.Map(new MemoryStream(image), @"X:\");
        Assert.Equal(7000 + 2000, tree.Root.Children.Single(c => c.Name == "Other").Bytes);
    }

    /// <summary>A resident named $DATA attribute: name right after the 0x18 header, content after it.</summary>
    private static byte[] NamedStream(string name, int bytes)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        int contentAt = (0x18 + nameBytes.Length + 7) / 8 * 8;
        var a = new byte[(contentAt + bytes + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a, 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        a[9] = (byte)name.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x0A), 0x18);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x10), (uint)bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x14), (ushort)contentAt);
        nameBytes.CopyTo(a, 0x18);
        return a;
    }

    /// <summary>Redoes the torn-write protection after a record's body was edited.</summary>
    private static void Refix(byte[] b)
    {
        const ushort usn = 0x0007;
        for (int s = 1; s <= 2; s++)
        {
            int end = s * Sector - 2;
            b[0x30 + s * 2] = b[end];
            b[0x30 + s * 2 + 1] = b[end + 1];
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(end), usn);
        }
    }

    [Fact]
    public void A_snapshot_saved_and_loaded_builds_the_same_tree()
    {
        var (tree, index, geometry) = MftReader.MapWithIndex(Volume(Sample()), @"X:\");
        var file = Path.Combine(Path.GetTempPath(), "DevStorage.Tests", Guid.NewGuid().ToString("N") + ".mftsnap");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            MftSnapshot.Save(new MftSnapshot(geometry.VolumeSerial, 42, 777, index), file);
            var back = MftSnapshot.Load(file);

            Assert.Equal((0x5EA1L, 42UL, 777L), (back.VolumeSerial, back.JournalId, back.Usn));
            var rebuilt = MftReader.Build(back.Index, @"X:\", System.Diagnostics.Stopwatch.StartNew());
            Assert.Equal(Flatten(tree.Root), Flatten(rebuilt.Root));
            Assert.Equal(tree.FolderCount, rebuilt.FolderCount);
            Assert.False(File.Exists(file + ".tmp"));
        }
        finally { File.Delete(file); }
    }

    private static List<(string Path, long Bytes, long Files)> Flatten(FolderNode root)
    {
        var list = new List<(string, long, long)>();
        var stack = new Stack<FolderNode>([root]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            list.Add((n.FullPath, n.Bytes, n.FileCount));
            foreach (var c in n.Children) stack.Push(c);
        }
        list.Sort();
        return list;
    }

    [Fact]
    public void Rereading_only_the_changed_records_gives_the_tree_a_full_read_would()
    {
        var records = Sample();
        var image = VolumeImage(records);
        var (_, index, geometry) = MftReader.MapWithIndex(new MemoryStream(image), @"X:\");

        // What the change journal would report between two maps:
        Rewrite(image, 17, new Rec { Names = { (16, "a.bin", 1) }, NonResidentSize = 9999 });               // a.bin grew
        Rewrite(image, 22, new Rec { InUse = false, Names = { (20, "office.dll", 1) } });                     // office.dll deleted
        Rewrite(image, 32, new Rec { Directory = true, Names = { (20, "New folder", 1) } });                  // a new folder in Other
        Rewrite(image, 33, new Rec { Names = { (32, "fresh.bin", 1) }, ResidentData = 600 });                // with a file in it
        Rewrite(image, 18, new Rec { Names = { (20, "small.txt", 1) }, ResidentData = 100 });                 // small.txt moved to Other
        Rewrite(image, 19, new Rec { Names = { (16, "hard.bin", 1), (20, "hard2.bin", 1), (32, "hard3.bin", 1) }, ResidentData = 10 });   // a third link
        Rewrite(image, 24, null);                                                                           // the record behind the junction wiped

        var volume = new MemoryStream(image);
        foreach (var changed in new[] { 17, 22, 32, 33, 18, 19, 24 })
            MftReader.RereadRecord(volume, geometry, index, changed);
        var incremental = MftReader.Build(index, @"X:\", System.Diagnostics.Stopwatch.StartNew());

        var full = MftReader.Map(new MemoryStream(image), @"X:\");
        Assert.Equal(Flatten(full.Root), Flatten(incremental.Root));
        Assert.Equal(full.FolderCount, incremental.FolderCount);

        var projects = incremental.Root.Children.Single(c => c.Name == "Projects");
        var other = incremental.Root.Children.Single(c => c.Name == "Other");
        Assert.Equal(9999 + 10 + 10 + 123456, projects.Bytes);          // a.bin grew, small.txt left, hard.bin still once
        Assert.Equal(100 + 600, other.Bytes);                           // office.dll gone, small.txt arrived, New folder\fresh.bin
        Assert.Equal(600, other.Children.Single().Bytes);
    }

    [Fact]
    public void A_table_that_grew_since_the_snapshot_makes_room_for_the_new_records()
    {
        var index = new MftIndex(10);
        index.InUse[5] = true; index.Name[5] = "."; index.IsDirectory[5] = true; index.Parent[5] = 5;
        index.Resize(20);
        Assert.Equal(20, index.Count);
        Assert.True(index.InUse[5]);
        Assert.Equal(-1, index.Parent[15]);
        Assert.Equal(255, index.NameSpace[15]);
        index.Resize(5);   // never shrinks
        Assert.Equal(20, index.Count);
    }

    [Fact]
    public void An_extension_record_named_by_the_attribute_list_is_reread_with_its_base()
    {
        // big.vhdx (27) keeps its size in extension record 26. After the file grows, the base record's
        // attribute list still names 26, so re-reading 27 alone must pick up the new size.
        var records = Sample();
        var image = VolumeImage(records);
        var (_, index, geometry) = MftReader.MapWithIndex(new MemoryStream(image), @"X:\");

        Rewrite(image, 26, new Rec { BaseRecord = 27, NonResidentSize = 654321 });
        var baseRecord = Record(records[27]);
        // Append a resident $ATTRIBUTE_LIST with one entry pointing at record 26.
        int end = 0x38;
        while (BinaryPrimitives.ReadUInt32LittleEndian(baseRecord.AsSpan(end)) != 0xFFFFFFFF) end += (int)BinaryPrimitives.ReadUInt32LittleEndian(baseRecord.AsSpan(end + 4));
        var entry = new byte[0x20];
        BinaryPrimitives.WriteUInt32LittleEndian(entry, 0x80);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 0x20);
        BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(0x10), 26);
        var list = Attr(0x20, entry);
        list.CopyTo(baseRecord, end);
        BinaryPrimitives.WriteUInt32LittleEndian(baseRecord.AsSpan(end + list.Length), 0xFFFFFFFF);
        Refix(baseRecord);
        baseRecord.CopyTo(image, MftOffset + 27 * RecordSize);

        Assert.Equal([26], MftReader.ExtensionRecords(baseRecord, 27).ToList());

        MftReader.RereadRecord(new MemoryStream(image), geometry, index, 27);
        var tree = MftReader.Build(index, @"X:\", System.Diagnostics.Stopwatch.StartNew());
        Assert.Equal(5000 + 100 + 10 + 10 + 654321, tree.Root.Children.Single(c => c.Name == "Projects").Bytes);
    }
}

/// <summary>
/// The file-table map against the folder walk on a real folder: the two must agree folder by
/// folder. Reading the table needs administrator rights, so this runs only when the test process
/// has them and is reported as skipped otherwise, never as failed.
/// </summary>
public sealed class MftExactnessTests
{
    private sealed class ElevatedFactAttribute : FactAttribute
    {
        public ElevatedFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "NTFS only.";
            else if (!IsElevated()) Skip = "Needs an elevated test process to read the file table; run the tests as administrator to cover it.";
        }

        private static bool IsElevated()
        {
            try
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch (Exception) { return false; }
        }
    }

    private static List<(string, long, long)> Flatten(FolderNode root, string strip)
    {
        var list = new List<(string, long, long)>();
        var stack = new Stack<FolderNode>([root]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            list.Add((n.FullPath[strip.Length..].TrimStart('\\'), n.Bytes, n.FileCount));
            foreach (var c in n.Children) stack.Push(c);
        }
        list.Sort();
        return list;
    }

    [ElevatedFact]
    public void The_file_table_and_the_folder_walk_give_the_same_totals_for_every_folder()
    {
        using var box = new SandboxDirectory();
        box.CreateFile(@"src\main.cs", 12_345);
        box.CreateFile(@"src\deep\a\b\c\leaf.bin", 70_001);
        box.CreateFile(@"bin\app.dll", 2_000_000);
        box.CreateFile(@"bin\empty.bin", 0);
        box.CreateFile("readme.md", 777);
        box.CreateDirectory("nothing-here");
        var target = box.CreateDirectory("elsewhere");
        LinkMaker.TryLink(Path.Combine(box.Root, "src", "link-to-elsewhere"), target);   // a junction: skipped by both
        File.WriteAllBytes(Path.Combine(target, "behind.bin"), new byte[5_000]);

        var snapshots = Path.Combine(Path.GetTempPath(), "DevStorage.Tests", "snapshots-" + Guid.NewGuid().ToString("N"));
        try
        {
            var walked = FolderTreeBuilder.Build(box.Root);
            var fast = MftReader.MapFast(box.Root, snapshots);

            Assert.Equal("mft-full", fast.Method);
            Assert.Equal(Flatten(walked.Root, walked.Root.FullPath), Flatten(fast.Tree.Root, fast.Tree.Root.FullPath));
            Assert.Equal(walked.Root.Bytes, fast.Tree.Root.Bytes);
            Assert.Equal(walked.Root.FileCount, fast.Tree.Root.FileCount);

            // A second map goes through the journal, and the walk's view still holds after changes.
            box.CreateFile(@"src\added.txt", 4_321);
            File.Delete(Path.Combine(box.Root, "bin", "app.dll"));
            var again = MftReader.MapFast(box.Root, snapshots);
            var walkedAgain = FolderTreeBuilder.Build(box.Root);
            Assert.Equal(Flatten(walkedAgain.Root, walkedAgain.Root.FullPath), Flatten(again.Tree.Root, again.Tree.Root.FullPath));
            // Only when the journal could vouch for the gap (a very busy drive may have wrapped) was it incremental.
            if (again.Method == "mft-incremental") Assert.True(again.RecordsReread >= 2);
        }
        finally
        {
            try { Directory.Delete(snapshots, true); } catch (IOException) { }
        }
    }
}

/// <summary>The map's file index from the table records (same generated volume as MftReaderTests).</summary>
public sealed partial class MftReaderTests
{
    [Fact]
    public void The_file_index_from_the_table_has_every_file_by_the_maps_rules_with_dates()
    {
        var (_, index, geometry) = MftReader.MapWithIndex(Volume(Sample()), @"X:\");
        var built = new DateTime(2026, 10, 12, 9, 30, 0, DateTimeKind.Utc);
        var files = MftReader.FileIndexOf(index, @"X:\", @"X:\", 100, built)!;

        Assert.Equal("mft", files.Source);
        Assert.Equal(built, files.BuiltUtc);
        var all = files.Under(@"X:\").OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        // Hard link once (first name), online-only file left out, nothing behind the junction, deleted and torn records gone.
        Assert.Equal([@"X:\Other\office.dll", @"X:\Projects\a.bin", @"X:\Projects\big.vhdx", @"X:\Projects\hard.bin",
                      @"X:\Projects\long name.txt", @"X:\Projects\small.txt"], all.Select(f => f.Path));
        var a = all.Single(f => f.Path.EndsWith("a.bin"));
        Assert.Equal(5000, a.Bytes);
        Assert.Equal(DateTime.FromFileTimeUtc(133_000_000_000_000_000), a.LastWriteUtc);
        Assert.Equal(DateTime.FromFileTimeUtc(134_000_000_000_000_000), a.LastAccessUtc);
        Assert.Equal(123456, all.Single(f => f.Path.EndsWith("big.vhdx")).Bytes);

        // Below one folder only; and an index made for one folder covers nothing else.
        Assert.Equal([@"X:\Other\office.dll"], files.Under(@"X:\Other").Select(f => f.Path));
        var projectsOnly = MftReader.FileIndexOf(index, @"X:\", @"X:\Projects", 100, built)!;
        Assert.Equal(5, projectsOnly.Count);
        Assert.False(projectsOnly.Covers(@"X:\Other"));
        Assert.True(projectsOnly.Covers(@"X:\Projects"));

        // Past the limit there is no index (the search lists the folder instead).
        Assert.Null(MftReader.FileIndexOf(index, @"X:\", @"X:\", 3, built));

        // The snapshot keeps the dates, so an index made from it later is the same.
        var file = Path.Combine(Path.GetTempPath(), "DevStorage.Tests", Guid.NewGuid().ToString("N") + ".mftsnap");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            MftSnapshot.Save(new MftSnapshot(geometry.VolumeSerial, 1, 2, index), file);
            var back = MftReader.FileIndexOf(MftSnapshot.Load(file).Index, @"X:\", @"X:\", 100, built)!;
            Assert.Equal(all, back.Under(@"X:\").OrderBy(f => f.Path, StringComparer.Ordinal));

            // A folder's map from the snapshot is that folder, not the whole drive; one it does not know gives none.
            var snapshots = Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(snapshots);
            try
            {
                File.Copy(file, Path.Combine(snapshots, "X.mftsnap"));
                Assert.Equal(@"X:\", MftReader.TreeFromSnapshot(@"X:\", snapshots)!.Root.FullPath);
                Assert.Equal(@"X:\Projects", MftReader.TreeFromSnapshot(@"X:\Projects\", snapshots)!.Root.FullPath);
                Assert.Null(MftReader.TreeFromSnapshot(@"X:\Made since", snapshots));
            }
            finally { Directory.Delete(snapshots, true); }
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void An_older_snapshot_without_dates_is_refused_so_the_whole_table_is_read_once()
    {
        var file = Path.Combine(Path.GetTempPath(), "DevStorage.Tests", Guid.NewGuid().ToString("N") + ".mftsnap");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            using (var w = new BinaryWriter(File.Create(file), Encoding.UTF8)) { w.Write("MFTSNAP1"); w.Write(0L); w.Write(0UL); w.Write(0L); w.Write(0); w.Write(-1); }
            Assert.Throws<InvalidDataException>(() => MftSnapshot.Load(file));
        }
        finally { File.Delete(file); }
    }
}

public sealed class FolderTreeFileTests
{
    [Fact]
    public void A_saved_map_loads_back_with_the_same_folders_sizes_and_counts()
    {
        using var box = new SandboxDirectory();
        box.CreateFile(@"a\one.bin", 3000);
        box.CreateFile(@"a\b\two.bin", 5000);
        box.CreateFile(@"c\three.bin", 700);
        box.CreateFile("top.bin", 11);
        var tree = FolderTreeBuilder.Build(box.Root);
        var file = Path.Combine(box.Root, "..", Guid.NewGuid().ToString("N") + ".dstree");

        try
        {
            FolderTreeFile.Save(tree, file);
            var back = FolderTreeFile.Load(file);

            Assert.Equal(tree.Root.FullPath, back.Root.FullPath);
            Assert.Equal(tree.Root.Bytes, back.Root.Bytes);
            Assert.Equal(tree.Root.FileCount, back.Root.FileCount);
            Assert.Equal(tree.FolderCount, back.FolderCount);
            Assert.Equal(tree.Root.Children.Select(c => (c.Name, c.Bytes, c.FileCount)), back.Root.Children.Select(c => (c.Name, c.Bytes, c.FileCount)));
            var b = back.Root.Children.Single(c => c.Name == "a").Children.Single();
            Assert.Equal(("b", 5000L, 1L), (b.Name, b.Bytes, b.FileCount));
            Assert.Equal(Path.Combine(box.Root, "a", "b"), b.FullPath);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
